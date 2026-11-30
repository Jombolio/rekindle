using Dapper;
using Rekindle.Core.Database;
using Rekindle.Core.Models;

namespace Rekindle.Core.Repositories;

/// <summary>
/// Linked tracking-site accounts, each user's per-series sync choices, and
/// the cached MyAnimeList-to-AniList id lookups.
/// </summary>
public class LinkedAccountRepository(DbConnectionFactory factory)
{
    private const string AccountColumns =
        """
        user_id AS UserId, provider AS Provider, external_user_id AS ExternalUserId,
        external_name AS ExternalName, avatar_url AS AvatarUrl, score_format AS ScoreFormat,
        access_token AS AccessToken, expires_at AS ExpiresAt, auto_sync AS AutoSync,
        linked_at AS LinkedAt
        """;

    public async Task<LinkedAccount?> GetAsync(string userId, string provider)
    {
        using var conn = factory.Create();
        var row = await conn.QuerySingleOrDefaultAsync<LinkedAccount>(
            $"SELECT {AccountColumns} FROM linked_accounts WHERE user_id = @userId AND provider = @provider;",
            new { userId, provider });
        if (row is null) return null;
        // Stored as offset-less text, always from UTC values.
        row.LinkedAt = DateTime.SpecifyKind(row.LinkedAt, DateTimeKind.Utc);
        if (row.ExpiresAt is { } at)
            row.ExpiresAt = DateTime.SpecifyKind(at, DateTimeKind.Utc);
        return row;
    }

    /// Links the account, replacing any account the user linked before on the
    /// same site. Their per-series choices are kept.
    public async Task UpsertAsync(LinkedAccount account)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            """
            INSERT INTO linked_accounts
                (user_id, provider, external_user_id, external_name, avatar_url,
                 score_format, access_token, expires_at, auto_sync, linked_at)
            VALUES
                (@UserId, @Provider, @ExternalUserId, @ExternalName, @AvatarUrl,
                 @ScoreFormat, @AccessToken, @ExpiresAt, @AutoSync, @LinkedAt)
            ON CONFLICT(user_id, provider) DO UPDATE SET
                external_user_id = excluded.external_user_id,
                external_name    = excluded.external_name,
                avatar_url       = excluded.avatar_url,
                score_format     = excluded.score_format,
                access_token     = excluded.access_token,
                expires_at       = excluded.expires_at,
                linked_at        = excluded.linked_at;
            """,
            account);
    }

    /// Updates what the site last said about the user, when they change their
    /// name or score format there.
    public async Task UpdateProfileAsync(string userId, string provider, string name, string? avatarUrl, string? scoreFormat)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            """
            UPDATE linked_accounts
            SET external_name = @name, avatar_url = @avatarUrl, score_format = @scoreFormat
            WHERE user_id = @userId AND provider = @provider;
            """,
            new { userId, provider, name, avatarUrl, scoreFormat });
    }

    public async Task SetAutoSyncAsync(string userId, string provider, bool autoSync)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            "UPDATE linked_accounts SET auto_sync = @autoSync WHERE user_id = @userId AND provider = @provider;",
            new { userId, provider, autoSync });
    }

    /// Marks the token as no longer working, as when the site refuses it.
    public async Task ExpireAsync(string userId, string provider, DateTime now)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            "UPDATE linked_accounts SET expires_at = @now WHERE user_id = @userId AND provider = @provider;",
            new { userId, provider, now });
    }

    /// Unlinks the account and forgets the user's per-series choices for it.
    public async Task DeleteAsync(string userId, string provider)
    {
        using var conn = factory.Create();
        using var tx = conn.BeginTransaction();
        await conn.ExecuteAsync(
            "DELETE FROM linked_accounts WHERE user_id = @userId AND provider = @provider;",
            new { userId, provider }, tx);
        await conn.ExecuteAsync(
            "DELETE FROM series_sync WHERE user_id = @userId AND provider = @provider;",
            new { userId, provider }, tx);
        await conn.ExecuteAsync(
            "DELETE FROM series_match_rejections WHERE user_id = @userId AND provider = @provider;",
            new { userId, provider }, tx);
        tx.Commit();
    }

    // ── Per-series choices ───────────────────────────────────────────────────

    private const string SeriesColumns =
        """
        user_id AS UserId, provider AS Provider, media_id AS MediaId,
        auto_sync AS AutoSync, number_kind AS NumberKind,
        last_synced_at AS LastSyncedAt, external_id AS ExternalId
        """;

    public async Task<SeriesSync?> GetSeriesAsync(string userId, string provider, string mediaId)
    {
        using var conn = factory.Create();
        var row = await conn.QuerySingleOrDefaultAsync<SeriesSync>(
            $"SELECT {SeriesColumns} FROM series_sync WHERE user_id = @userId AND provider = @provider AND media_id = @mediaId;",
            new { userId, provider, mediaId });
        return row is null ? null : FixTimes(row);
    }

    /// Every series the user has made a choice for, by folder id.
    public async Task<IReadOnlyDictionary<string, SeriesSync>> GetAllSeriesAsync(string userId, string provider)
    {
        using var conn = factory.Create();
        var rows = await conn.QueryAsync<SeriesSync>(
            $"SELECT {SeriesColumns} FROM series_sync WHERE user_id = @userId AND provider = @provider;",
            new { userId, provider });
        return rows.Select(FixTimes).ToDictionary(r => r.MediaId);
    }

    private static SeriesSync FixTimes(SeriesSync row)
    {
        if (row.LastSyncedAt is { } at)
            row.LastSyncedAt = DateTime.SpecifyKind(at, DateTimeKind.Utc);
        return row;
    }

    public async Task UpsertSeriesAsync(SeriesSync sync)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            """
            INSERT INTO series_sync (user_id, provider, media_id, auto_sync, number_kind, last_synced_at, external_id)
            VALUES (@UserId, @Provider, @MediaId, @AutoSync, @NumberKind, @LastSyncedAt, @ExternalId)
            ON CONFLICT(user_id, provider, media_id) DO UPDATE SET
                auto_sync      = excluded.auto_sync,
                number_kind    = excluded.number_kind,
                last_synced_at = excluded.last_synced_at,
                external_id    = excluded.external_id;
            """,
            sync);
    }

    // ── Rejected title matches ───────────────────────────────────────────────

    /// The title matches the user said were wrong, as (folder id, site id).
    public async Task<IReadOnlySet<(string MediaId, int ExternalId)>> GetRejectionsAsync(string userId, string provider)
    {
        using var conn = factory.Create();
        var rows = await conn.QueryAsync<(string, long)>(
            "SELECT media_id, external_id FROM series_match_rejections WHERE user_id = @userId AND provider = @provider;",
            new { userId, provider });
        return rows.Select(r => (r.Item1, (int)r.Item2)).ToHashSet();
    }

    public async Task RejectAsync(string userId, string provider, string mediaId, int externalId)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            """
            INSERT OR IGNORE INTO series_match_rejections (user_id, provider, media_id, external_id)
            VALUES (@userId, @provider, @mediaId, @externalId);
            """,
            new { userId, provider, mediaId, externalId });
    }

    public async Task UnrejectAsync(string userId, string provider, string mediaId, int externalId)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            """
            DELETE FROM series_match_rejections
            WHERE user_id = @userId AND provider = @provider AND media_id = @mediaId AND external_id = @externalId;
            """,
            new { userId, provider, mediaId, externalId });
    }

    // ── MyAnimeList to AniList ids ───────────────────────────────────────────

    /// The cached lookup for a MAL id: Found is false when it was never looked
    /// up; AnilistId is null when AniList had no match at ResolvedAt.
    public async Task<(bool Found, int? AnilistId, DateTime ResolvedAt)> GetAnilistIdForMalAsync(int malId)
    {
        using var conn = factory.Create();
        var row = await conn.QuerySingleOrDefaultAsync<IdMapRow>(
            "SELECT anilist_id AS AnilistId, resolved_at AS ResolvedAt FROM anilist_id_map WHERE mal_id = @malId;",
            new { malId });
        return row is null
            ? (false, null, default)
            : (true, row.AnilistId, DateTime.SpecifyKind(row.ResolvedAt, DateTimeKind.Utc));
    }

    private sealed class IdMapRow
    {
        public int? AnilistId { get; set; }
        public DateTime ResolvedAt { get; set; }
    }

    public async Task SetAnilistIdForMalAsync(int malId, int? anilistId, DateTime resolvedAt)
    {
        using var conn = factory.Create();
        await conn.ExecuteAsync(
            """
            INSERT INTO anilist_id_map (mal_id, anilist_id, resolved_at)
            VALUES (@malId, @anilistId, @resolvedAt)
            ON CONFLICT(mal_id) DO UPDATE SET
                anilist_id  = excluded.anilist_id,
                resolved_at = excluded.resolved_at;
            """,
            new { malId, anilistId, resolvedAt });
    }
}
