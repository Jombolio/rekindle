using Microsoft.Extensions.Logging;
using Rekindle.Core.Models;
using Rekindle.Core.Repositories;

namespace Rekindle.Core.Services;

/// <summary>
/// Links users' AniList accounts and keeps their AniList lists up to date
/// with their reading in Rekindle.
/// </summary>
/// <remarks>
/// A series is the nearest folder, at or above an item, that has manga
/// metadata with an AniList or MyAnimeList id. Progress only ever goes up:
/// Rekindle raises AniList's chapter and volume counts to what the user has
/// finished, and never lowers them.
/// </remarks>
public class AniListSyncService(
    LinkedAccountRepository accounts,
    MediaRepository mediaRepository,
    MetadataRepository metadataRepository,
    LibraryRepository libraryRepository,
    ProgressRepository progressRepository,
    ReadMarkRepository readMarkRepository,
    TrackingIgnoreRepository trackingIgnoreRepository,
    AniListClient client,
    ISecretProtector protector,
    TimeProvider time,
    ILogger<AniListSyncService> logger)
{
    private const string Provider = LinkedAccount.AniList;

    /// Rekindle's own AniList API client, used unless the administrator set
    /// one. Null until one is registered: then an administrator has to set
    /// it in the Admin Panel before anyone can link an account.
    public static readonly string? DefaultClientId = null;

    public const string ClientIdConfigKey = "anilist_client_id";

    /// How long a MyAnimeList id with no AniList match is remembered before
    /// it's looked up again.
    private static readonly TimeSpan NoMatchRetry = TimeSpan.FromDays(7);

    /// AniList tokens last a year. Used when one's expiry can't be read.
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(365);

    private static readonly HashSet<string> Statuses =
        ["CURRENT", "PLANNING", "COMPLETED", "DROPPED", "PAUSED", "REPEATING"];

    // ── Account ──────────────────────────────────────────────────────────────

    public async Task<string?> GetClientIdAsync()
    {
        var configured = await metadataRepository.GetConfigAsync(ClientIdConfigKey);
        return string.IsNullOrWhiteSpace(configured) ? DefaultClientId : configured.Trim();
    }

    /// The page where a user approves Rekindle on AniList and is shown a
    /// token to paste back. Null when no client id is set.
    public async Task<string?> GetAuthorizeUrlAsync()
    {
        var clientId = await GetClientIdAsync();
        return clientId is null
            ? null
            : $"https://anilist.co/api/v2/oauth/authorize?client_id={Uri.EscapeDataString(clientId)}&response_type=token";
    }

    public async Task<LinkedAccount?> GetAccountAsync(string userId) =>
        await accounts.GetAsync(userId, Provider);

    /// <summary>
    /// Asks AniList about the linked account again, to pick up a changed name
    /// or score format and to find out whether the token still works. Returns
    /// the account as stored afterwards. AniList being unreachable leaves it
    /// as it was.
    /// </summary>
    public async Task<LinkedAccount?> RefreshAccountAsync(string userId, CancellationToken ct = default)
    {
        var account = await accounts.GetAsync(userId, Provider);
        if (account is null || account.IsExpired(time.GetUtcNow().UtcDateTime))
            return account;

        var token = protector.Unprotect(account.AccessToken);
        if (token is null)
        {
            await accounts.ExpireAsync(userId, Provider, time.GetUtcNow().UtcDateTime);
            return await accounts.GetAsync(userId, Provider);
        }

        try
        {
            var viewer = await client.GetViewerAsync(token, ct);
            await accounts.UpdateProfileAsync(userId, Provider, viewer.Name, viewer.AvatarUrl, viewer.ScoreFormat);
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            await accounts.ExpireAsync(userId, Provider, time.GetUtcNow().UtcDateTime);
        }
        catch (AniListException e)
        {
            logger.LogInformation("Couldn't refresh AniList account for {User}: {Reason}", userId, e.Message);
        }
        return await accounts.GetAsync(userId, Provider);
    }

    /// <summary>
    /// Links the AniList account whose token the user pasted (the token, or
    /// the address AniList showed it at). Throws <see cref="AniListException"/>
    /// with <see cref="AniListError.Unauthorized"/> if AniList doesn't accept it.
    /// </summary>
    public async Task<LinkedAccount> LinkAsync(string userId, string? pasted, CancellationToken ct = default)
    {
        var token = AniListClient.ExtractToken(pasted)
            ?? throw new AniListException(AniListError.Unauthorized, "That doesn't look like an AniList token.");

        var viewer = await client.GetViewerAsync(token, ct);
        var now = time.GetUtcNow().UtcDateTime;
        await accounts.UpsertAsync(new LinkedAccount
        {
            UserId = userId,
            Provider = Provider,
            ExternalUserId = viewer.Id,
            ExternalName = viewer.Name,
            AvatarUrl = viewer.AvatarUrl,
            ScoreFormat = viewer.ScoreFormat,
            AccessToken = protector.Protect(token),
            ExpiresAt = AniListClient.ReadExpiry(token) ?? now + TokenLifetime,
            LinkedAt = now,
        });
        return (await accounts.GetAsync(userId, Provider))!;
    }

    public Task UnlinkAsync(string userId) => accounts.DeleteAsync(userId, Provider);

    public Task SetAutoSyncAsync(string userId, bool autoSync) =>
        accounts.SetAutoSyncAsync(userId, Provider, autoSync);

    // ── One series ───────────────────────────────────────────────────────────

    /// <summary>
    /// What the series screen shows: the AniList series Rekindle matched, the
    /// user's entry for it, what they've read here, and their choices.
    /// </summary>
    public async Task<SeriesResult> GetSeriesAsync(string userId, string mediaId, CancellationToken ct = default)
    {
        var (state, account, token) = await GetUsableAccountAsync(userId);
        if (state != SeriesState.Ok) return new SeriesResult(state);

        var match = await FindSeriesAsync(mediaId);
        if (match is null) return new SeriesResult(SeriesState.NotManga);

        var anilistId = await ResolveAnilistIdAsync(match.Metadata, background: false, ct);
        if (anilistId is null) return new SeriesResult(SeriesState.NoMatch, Series: match.Series);

        var remote = await CallAsync(account!, () => client.GetMediaAsync(token!, anilistId.Value, background: false, ct));
        if (remote is null) return new SeriesResult(SeriesState.NoMatch, Series: match.Series);

        var sync = await accounts.GetSeriesAsync(userId, Provider, match.Series.Id);
        var local = await ComputeLocalAsync(userId, match.Series, sync?.NumberKind);
        return new SeriesResult(SeriesState.Ok, match.Series, remote, local, sync, account);
    }

    /// <summary>Changes the user's AniList entry for the series by hand.</summary>
    public async Task<SeriesResult> SaveEntryAsync(
        string userId, string mediaId, AniListEntryChange change, CancellationToken ct = default)
    {
        Validate(change);

        var (state, account, token) = await GetUsableAccountAsync(userId);
        if (state != SeriesState.Ok) return new SeriesResult(state);

        var match = await FindSeriesAsync(mediaId);
        if (match is null) return new SeriesResult(SeriesState.NotManga);
        var anilistId = await ResolveAnilistIdAsync(match.Metadata, background: false, ct);
        if (anilistId is null) return new SeriesResult(SeriesState.NoMatch, Series: match.Series);

        await CallAsync(account!, () => client.SaveEntryAsync(token!, anilistId.Value, change, background: false, ct));
        return await GetSeriesAsync(userId, match.Series.Id, ct);
    }

    /// <summary>
    /// Saves the user's choices for the series: whether reading it updates
    /// AniList, and what bare numbers in its file names count as. Null leaves
    /// a choice as it was.
    /// </summary>
    public async Task<SeriesState> SetSeriesChoicesAsync(
        string userId, string mediaId, bool? autoSync, string? numberKind, bool clearNumberKind = false)
    {
        if (!AniListProgress.NumberKind.IsValid(numberKind))
            throw new ArgumentException("numberKind must be \"volume\" or \"chapter\".", nameof(numberKind));

        var match = await FindSeriesAsync(mediaId);
        if (match is null) return SeriesState.NotManga;

        var sync = await accounts.GetSeriesAsync(userId, Provider, match.Series.Id)
            ?? new SeriesSync { UserId = userId, Provider = Provider, MediaId = match.Series.Id };
        if (autoSync is not null) sync.AutoSync = autoSync;
        if (numberKind is not null) sync.NumberKind = numberKind;
        else if (clearNumberKind) sync.NumberKind = null;
        await accounts.UpsertSeriesAsync(sync);
        return SeriesState.Ok;
    }

    // ── Automatic sync ───────────────────────────────────────────────────────

    /// The series an item belongs to, by id, or null if it's not in a manga
    /// series with metadata. Database only.
    public async Task<string?> FindSeriesIdAsync(string mediaId) =>
        (await FindSeriesAsync(mediaId))?.Series.Id;

    /// <summary>
    /// Sends the user's progress in the series to AniList, if they have auto
    /// sync on, the series is theirs to sync, and they've read further than
    /// AniList knows. For background work: waits for the rate limit, and
    /// logs failures rather than throwing them.
    /// </summary>
    /// <returns>The change sent, or null if nothing was.</returns>
    public async Task<AniListEntryChange?> SyncSeriesAsync(string userId, string seriesId, CancellationToken ct = default)
    {
        var (state, account, token) = await GetUsableAccountAsync(userId);
        if (state != SeriesState.Ok || !account!.AutoSync) return null;

        var match = await FindSeriesAsync(seriesId);
        if (match is null) return null;

        var sync = await accounts.GetSeriesAsync(userId, Provider, match.Series.Id);
        if (sync?.AutoSync == false) return null;

        var local = await ComputeLocalAsync(userId, match.Series, sync?.NumberKind);
        if (local.Chapters is null && local.Volumes is null) return null;

        try
        {
            var anilistId = await ResolveAnilistIdAsync(match.Metadata, background: true, ct);
            if (anilistId is null) return null;

            var remote = await CallAsync(account, () => client.GetMediaAsync(token!, anilistId.Value, background: true, ct));
            if (remote is null) return null;

            // A series the user never chose to sync is only synced if it's
            // already on their list: a wrong metadata match then can't add
            // a series they never read to it.
            if (sync?.AutoSync != true && remote.Entry is null) return null;

            var change = PlanUpdate(remote, local);
            if (change is null) return null;

            await CallAsync(account, () => client.SaveEntryAsync(token!, anilistId.Value, change, background: true, ct));

            sync ??= new SeriesSync { UserId = userId, Provider = Provider, MediaId = match.Series.Id };
            sync.LastSyncedAt = time.GetUtcNow().UtcDateTime;
            await accounts.UpsertSeriesAsync(sync);

            logger.LogInformation(
                "Updated AniList for {User}, {Series}: chapters {Chapters}, volumes {Volumes}, status {Status}",
                userId, match.Series.Title, change.Progress, change.ProgressVolumes, change.Status);
            return change;
        }
        catch (AniListException e)
        {
            logger.LogWarning("Couldn't update AniList for {User}, {Series}: {Reason}",
                userId, match.Series.Title, e.Message);
            return null;
        }
    }

    /// <summary>
    /// What to send AniList so it shows what the user has read, or null if it
    /// already does. Counts only go up, and stop at the series' length.
    /// </summary>
    public static AniListEntryChange? PlanUpdate(AniListMedia remote, AniListProgress.Result local)
    {
        var entry = remote.Entry;
        var chapters = Raise(entry?.Progress ?? 0, local.Chapters, remote.Chapters);
        var volumes = Raise(entry?.ProgressVolumes ?? 0, local.Volumes, remote.Volumes);
        if (chapters is null && volumes is null) return null;

        string? status = null;
        if (entry?.Status is not ("COMPLETED" or "REPEATING"))
        {
            var finished = remote.Status == "FINISHED" && (
                (remote.Chapters is > 0 && (chapters ?? entry?.Progress ?? 0) >= remote.Chapters) ||
                (remote.Volumes is > 0 && (volumes ?? entry?.ProgressVolumes ?? 0) >= remote.Volumes));
            if (finished)
                status = "COMPLETED";
            else if (entry?.Status != "CURRENT")
                status = "CURRENT"; // new, planned, paused or dropped: they're reading it now
        }

        return new AniListEntryChange(status, Progress: chapters, ProgressVolumes: volumes);
    }

    private static int? Raise(int current, int? read, int? total)
    {
        if (read is not { } value) return null;
        if (total is > 0 && value > total) value = total.Value;
        return value > current ? value : null;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private record SeriesMatch(Media Series, MangaMetadata Metadata);

    private async Task<SeriesMatch?> FindSeriesAsync(string mediaId)
    {
        var item = await mediaRepository.GetByIdAsync(mediaId);
        if (item is null) return null;

        var library = await libraryRepository.GetByIdAsync(item.LibraryId);
        if (!string.Equals(library?.Type, "manga", StringComparison.OrdinalIgnoreCase))
            return null;

        // Walk up to the nearest folder with metadata. Depth is a few levels;
        // the visited set guards against a broken parent loop.
        var visited = new HashSet<string>();
        for (var node = item; node is not null && visited.Add(node.Id);
             node = node.ParentId is { } parent ? await mediaRepository.GetByIdAsync(parent) : null)
        {
            if (node.MediaType != "folder") continue;
            var meta = await metadataRepository.GetAsync(node.Id);
            if (meta is { AnilistId: not null } or { MalId: not null })
                return new SeriesMatch(node, meta);
        }
        return null;
    }

    /// The series' AniList id: its own, or the one AniList has for its
    /// MyAnimeList id, looked up once and remembered.
    private async Task<int?> ResolveAnilistIdAsync(MangaMetadata meta, bool background, CancellationToken ct)
    {
        if (meta.AnilistId is { } id) return id;
        if (meta.MalId is not { } malId) return null;

        var now = time.GetUtcNow().UtcDateTime;
        var cached = await accounts.GetAnilistIdForMalAsync(malId);
        if (cached.Found && (cached.AnilistId is not null || now - cached.ResolvedAt < NoMatchRetry))
            return cached.AnilistId;

        var found = await client.FindByMalIdAsync(malId, background, ct);
        await accounts.SetAnilistIdForMalAsync(malId, found, now);
        return found;
    }

    /// What the user has finished of the series, leaving out archives they
    /// chose not to track.
    private async Task<AniListProgress.Result> ComputeLocalAsync(string userId, Media series, string? numberKind)
    {
        var archives = await mediaRepository.GetArchivesUnderAsync(series.Id);
        var progress = (await progressRepository.GetAllForUserAsync(userId))
            .Where(p => p.IsCompleted)
            .Select(p => p.MediaId)
            .ToHashSet();
        var marks = await readMarkRepository.GetAllForUserAsync(userId);
        var ignored = await trackingIgnoreRepository.GetAllForUserAsync(userId);

        var prefix = Normalize(series.RelativePath);
        var items = archives
            .Where(a => !ignored.Contains(a.Id))
            .Select(a =>
            {
                var path = Normalize(a.RelativePath);
                if (prefix.Length > 0 && path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                    path = path[(prefix.Length + 1)..];
                return new AniListProgress.Archive(path, progress.Contains(a.Id) || marks.Contains(a.Id));
            });

        return AniListProgress.Compute(items, series.Title, numberKind);

        static string Normalize(string path) => path.Replace('\\', '/').Trim('/');
    }

    private async Task<(SeriesState, LinkedAccount?, string?)> GetUsableAccountAsync(string userId)
    {
        var account = await accounts.GetAsync(userId, Provider);
        if (account is null) return (SeriesState.NotLinked, null, null);
        if (account.IsExpired(time.GetUtcNow().UtcDateTime)) return (SeriesState.Expired, account, null);

        var token = protector.Unprotect(account.AccessToken);
        if (token is null)
        {
            // The server's encryption keys changed: the token is unreadable.
            await accounts.ExpireAsync(userId, Provider, time.GetUtcNow().UtcDateTime);
            return (SeriesState.Expired, account, null);
        }
        return (SeriesState.Ok, account, token);
    }

    /// Runs an AniList call, marking the account expired if AniList refuses
    /// its token.
    private async Task<T> CallAsync<T>(LinkedAccount account, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (AniListException e) when (e.Error == AniListError.Unauthorized)
        {
            await accounts.ExpireAsync(account.UserId, Provider, time.GetUtcNow().UtcDateTime);
            throw;
        }
    }

    private static void Validate(AniListEntryChange change)
    {
        if (change.Status is { } s && !Statuses.Contains(s))
            throw new ArgumentException($"Unknown status \"{s}\".");
        if (change.Score is < 0 or > 100)
            throw new ArgumentException("Score must be 0 to 100.");
        if (change.Progress is < 0 or > 100_000 || change.ProgressVolumes is < 0 or > 100_000)
            throw new ArgumentException("Progress must be 0 or more.");
    }
}

public enum SeriesState
{
    Ok,
    /// The user hasn't linked an AniList account.
    NotLinked,
    /// The linked account's sign-in no longer works; link it again.
    Expired,
    /// Not a manga series with metadata.
    NotManga,
    /// The series' metadata has no AniList match.
    NoMatch,
}

public record SeriesResult(
    SeriesState State,
    Media? Series = null,
    AniListMedia? Remote = null,
    AniListProgress.Result? Local = null,
    SeriesSync? Sync = null,
    LinkedAccount? Account = null);
