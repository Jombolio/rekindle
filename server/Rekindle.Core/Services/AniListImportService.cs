using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Rekindle.Core.Models;
using Rekindle.Core.Repositories;

namespace Rekindle.Core.Services;

/// <summary>
/// Brings a user's AniList list into Rekindle: finds which of its series are
/// in the libraries, suggests title matches for ones with no metadata, and,
/// once the user has reviewed it, marks what AniList says they've read as
/// read here.
/// </summary>
/// <remarks>
/// Only AniList's MANGA type is fetched: manga, manhwa, manhua, one-shots and
/// light novels. Light novels are only matched to book libraries, the rest
/// only to manga libraries. Importing only ever adds read marks; it never
/// removes one, and it never changes anything on AniList.
/// </remarks>
public partial class AniListImportService(
    AniListSyncService sync,
    AniListClient client,
    LinkedAccountRepository accounts,
    LibraryRepository libraryRepository,
    MediaRepository mediaRepository,
    MetadataRepository metadataRepository,
    ReadMarkRepository readMarkRepository,
    TimeProvider time)
{
    private const string Provider = LinkedAccount.AniList;

    /// <summary>
    /// What importing the user's list would do. Asks AniList for the whole
    /// list (one request per 500 entries); everything else is local.
    /// </summary>
    public async Task<ImportResult> BuildAsync(string userId, CancellationToken ct = default)
    {
        var (state, account, token) = await sync.GetUsableAccountAsync(userId);
        if (state != SeriesState.Ok) return new ImportResult(state);

        var list = await sync.CallAsync(account!, () => client.GetListAsync(token!, account!.ExternalUserId, ct));
        return await PlanAsync(userId, account!, list);
    }

    /// <summary>
    /// Marks as read what AniList says the user has read, in the matched
    /// series <paramref name="seriesIds"/>. Suggested matches have to be
    /// confirmed first. Asks AniList for the list again, so what's marked is
    /// what AniList says now.
    /// </summary>
    public async Task<ImportApplied> ApplyAsync(string userId, IReadOnlyCollection<string> seriesIds, CancellationToken ct = default)
    {
        var plan = await BuildAsync(userId, ct);
        if (plan.State != SeriesState.Ok) return new ImportApplied(plan.State, 0, 0);

        var wanted = seriesIds.ToHashSet();
        var series = 0;
        var marked = 0;
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var row in plan.Matched.Where(r => wanted.Contains(r.SeriesId)))
        {
            series++;
            if (row.ToMark.Count == 0) continue;
            // Deliberately not queued for sync: these came from AniList.
            await readMarkRepository.MarkAsync(userId, row.ToMark, now);
            marked += row.ToMark.Count;
        }
        return new ImportApplied(SeriesState.Ok, series, marked);
    }

    /// Stops suggesting that the folder is the AniList series.
    public Task RejectAsync(string userId, string seriesId, int anilistId) =>
        accounts.RejectAsync(userId, Provider, seriesId, anilistId);

    // ── Planning ─────────────────────────────────────────────────────────────

    internal async Task<ImportResult> PlanAsync(string userId, LinkedAccount account, IReadOnlyList<AniListMedia> list)
    {
        var libraries = (await libraryRepository.GetAllAsync())
            .Where(AniListSyncService.IsSupported)
            .ToDictionary(l => l.Id);
        var folders = (await mediaRepository.GetFoldersInLibrariesAsync(libraries.Keys.ToList()))
            .ToDictionary(f => f.Id);
        var trackerIds = await metadataRepository.GetTrackerIdsAsync();
        var choices = await accounts.GetAllSeriesAsync(userId, Provider);
        var rejected = await accounts.GetRejectionsAsync(userId, Provider);
        var reading = await sync.LoadReadingAsync(userId);

        var byId = list.ToDictionary(m => m.Id);
        var byMal = list.Where(m => m.IdMal is not null)
            .GroupBy(m => m.IdMal!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        // What each folder already is: the user's match, or its metadata's.
        // A folder whose metadata names a series that isn't on the list is
        // still known (just not on the list): it's never offered as a match.
        var known = new Dictionary<string, (int? AnilistId, string MatchedBy)>();
        foreach (var folder in folders.Values)
        {
            if (choices.TryGetValue(folder.Id, out var choice) && choice.ExternalId is { } confirmed)
                known[folder.Id] = (confirmed, "confirmed");
            else if (AniListSyncService.IsManga(libraries[folder.LibraryId])
                     && trackerIds.TryGetValue(folder.Id, out var ids))
                known[folder.Id] = (ids.AnilistId ?? (ids.MalId is { } mal && byMal.TryGetValue(mal, out var m) ? m.Id : null), "metadata");
        }

        var matched = new List<ImportSeries>();
        var matchedEntries = new HashSet<int>();
        foreach (var (folderId, (anilistId, matchedBy)) in known)
        {
            if (anilistId is not { } id || !byId.TryGetValue(id, out var remote)) continue;
            // A folder inside a series matched to the same entry is part of it.
            if (Ancestors(folders, folderId).Any(a => known.TryGetValue(a, out var k) && k.AnilistId == id)) continue;

            var folder = folders[folderId];
            matched.Add(await RowAsync(folder, libraries[folder.LibraryId], matchedBy, remote, choices, reading));
            matchedEntries.Add(id);
        }

        // Title matches for entries no folder is known to be. Candidates are
        // folders that aren't anything yet and aren't inside a known series.
        var candidates = folders.Values
            .Where(f => !known.ContainsKey(f.Id) && !Ancestors(folders, f.Id).Any(known.ContainsKey))
            .GroupBy(f => NormalizeTitle(f.Title))
            .Where(g => g.Key.Length > 0)
            .ToDictionary(g => g.Key, g => g.ToList());

        var suggested = new List<ImportSeries>();
        var notInLibrary = new List<AniListMedia>();
        foreach (var remote in list.Where(m => !matchedEntries.Contains(m.Id)))
        {
            var names = remote.Names.Select(NormalizeTitle).Where(n => n.Length > 0).ToHashSet();
            var hits = names
                .SelectMany(n => candidates.TryGetValue(n, out var c) ? c : [])
                .Where(f => remote.IsNovel == AniListSyncService.IsBooks(libraries[f.LibraryId]))
                .Where(f => !rejected.Contains((f.Id, remote.Id)))
                .DistinctBy(f => f.Id)
                .ToList();
            // Of a folder and one inside it that both match, the outer one is the series.
            var hitIds = hits.Select(h => h.Id).ToHashSet();
            hits.RemoveAll(h => Ancestors(folders, h.Id).Any(hitIds.Contains));

            if (hits.Count == 0)
            {
                notInLibrary.Add(remote);
                continue;
            }
            foreach (var folder in hits)
                suggested.Add(await RowAsync(folder, libraries[folder.LibraryId], "suggested", remote, choices, reading));
        }

        var nc = Utilities.NaturalStringComparer.Instance;
        return new ImportResult(
            SeriesState.Ok,
            matched.OrderBy(r => r.Folder.Title, nc).ToList(),
            suggested.OrderBy(r => r.Folder.Title, nc).ToList(),
            notInLibrary.OrderBy(m => m.Title, nc).ToList(),
            account);
    }

    private async Task<ImportSeries> RowAsync(
        Media folder, Library library, string matchedBy, AniListMedia remote,
        IReadOnlyDictionary<string, SeriesSync> choices, AniListSyncService.UserReading reading)
    {
        var numberKind = choices.TryGetValue(folder.Id, out var choice) ? choice.NumberKind : null;
        var archives = AniListSyncService.ArchivesInSeries(
            folder, await mediaRepository.GetArchivesUnderAsync(folder.Id), reading).ToList();

        var local = AniListProgress.Compute(archives.Select(a => a.Archive), folder.Title, numberKind);
        var entry = remote.Entry!;
        var everything = entry.Status is "COMPLETED" or "REPEATING";
        var toMark = archives
            .Where(a => !a.Archive.Completed)
            .Where(a => everything || AniListProgress.IsWithin(
                a.Archive.PathInSeries, folder.Title, numberKind, entry.Progress, entry.ProgressVolumes))
            .Select(a => a.Media.Id)
            .ToList();

        return new ImportSeries(folder, library, matchedBy, remote, local, toMark, archives.Count,
            archives.Count(a => a.Archive.Completed));
    }

    private static IEnumerable<string> Ancestors(IReadOnlyDictionary<string, Media> folders, string id)
    {
        var seen = new HashSet<string> { id };
        var current = folders.TryGetValue(id, out var f) ? f.ParentId : null;
        while (current is not null && seen.Add(current) && folders.TryGetValue(current, out var parent))
        {
            yield return current;
            current = parent.ParentId;
        }
    }

    // ── Titles ───────────────────────────────────────────────────────────────

    /// <summary>
    /// A title reduced to what decides whether two names are the same series:
    /// lower case, accents and punctuation gone, anything in round or curly
    /// brackets left out (as in "Overlord (Light Novel)"), and a trailing
    /// "light novel", "LN" or "manga" dropped.
    /// </summary>
    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var text = AsidePattern().Replace(title, " ");

        var decomposed = text.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }

        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && TrailingWords.Contains(words[^1]))
        {
            if (words[^1] == "novel" && words.Count > 2 && words[^2] is "light" or "web")
                words.RemoveAt(words.Count - 1);
            words.RemoveAt(words.Count - 1);
        }
        return string.Join(' ', words);
    }

    private static readonly HashSet<string> TrailingWords = ["ln", "wn", "novel", "manga", "manhwa", "manhua"];

    [GeneratedRegex(@"\([^)]*\)|\{[^}]*\}")]
    private static partial Regex AsidePattern();
}

/// <summary>A library folder and the entry on the user's AniList list it is.</summary>
/// <param name="MatchedBy">"confirmed", "metadata" or, not yet confirmed, "suggested".</param>
/// <param name="ToMark">Archives importing would mark as read.</param>
/// <param name="Archives">Tracked archives in the folder.</param>
/// <param name="Finished">Of those, how many are already finished or marked read.</param>
public record ImportSeries(
    Media Folder,
    Library Library,
    string MatchedBy,
    AniListMedia Remote,
    AniListProgress.Result Local,
    IReadOnlyList<string> ToMark,
    int Archives,
    int Finished)
{
    public string SeriesId => Folder.Id;
}

public record ImportResult(
    SeriesState State,
    IReadOnlyList<ImportSeries>? Matched = null,
    IReadOnlyList<ImportSeries>? Suggested = null,
    IReadOnlyList<AniListMedia>? NotInLibrary = null,
    LinkedAccount? Account = null)
{
    public IReadOnlyList<ImportSeries> Matched { get; } = Matched ?? [];
    public IReadOnlyList<ImportSeries> Suggested { get; } = Suggested ?? [];
    public IReadOnlyList<AniListMedia> NotInLibrary { get; } = NotInLibrary ?? [];
}

public record ImportApplied(SeriesState State, int Series, int Marked);
