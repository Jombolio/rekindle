using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Rekindle.Core.Database;

public class DbInitializer(DbConnectionFactory factory, ILogger<DbInitializer> logger)
{
    public async Task InitializeAsync()
    {
        logger.LogInformation("Initializing database...");

        using var connection = factory.Create();

        await connection.ExecuteAsync("PRAGMA journal_mode=WAL;");
        await connection.ExecuteAsync("PRAGMA foreign_keys=ON;");

        await connection.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS schema_version (
                version INTEGER PRIMARY KEY,
                applied_at DATETIME DEFAULT CURRENT_TIMESTAMP
            );
            """);

        var currentVersion = await connection.QuerySingleOrDefaultAsync<int?>(
            "SELECT MAX(version) FROM schema_version;") ?? 0;

        await ApplyMigrationsAsync(connection, currentVersion);

        logger.LogInformation("Database ready.");
    }

    private static async Task ApplyMigrationsAsync(SqliteConnection connection, int fromVersion)
    {
        if (fromVersion < 1)
            await ApplyMigration(connection, 1, Migration_001);
        if (fromVersion < 2)
            await ApplyMigration(connection, 2, Migration_002);
        if (fromVersion < 3)
            await ApplyMigration(connection, 3, Migration_003);
        if (fromVersion < 4)
            await ApplyMigration(connection, 4, Migration_004);
        if (fromVersion < 5)
            await ApplyMigration(connection, 5, Migration_005);
        if (fromVersion < 6)
            await ApplyMigration(connection, 6, Migration_006);
        if (fromVersion < 7)
            await ApplyMigration(connection, 7, Migration_007);
        if (fromVersion < 8)
            await ApplyMigration(connection, 8, Migration_008);
        if (fromVersion < 9)
            await ApplyMigration(connection, 9, Migration_009);
        if (fromVersion < 10)
            await ApplyMigration(connection, 10, Migration_010);
        if (fromVersion < 11)
            await ApplyMigration(connection, 11, Migration_011);
        if (fromVersion < 12)
            await ApplyMigration(connection, 12, Migration_012);
        if (fromVersion < 13)
            await ApplyMigration(connection, 13, Migration_013);
        if (fromVersion < 14)
            await ApplyMigration(connection, 14, Migration_014);
    }

    private static async Task Migration_014(SqliteConnection connection)
    {
        // external_id: the AniList series a user confirmed a folder is, for
        // series with no metadata (such as light novels in a book library) or
        // whose metadata matched the wrong one. It wins over the metadata, for
        // that user only.
        //
        // series_match_rejections: title matches the user said were wrong, so
        // an import doesn't suggest them again.
        await connection.ExecuteAsync(
            """
            ALTER TABLE series_sync ADD COLUMN external_id INTEGER;

            CREATE TABLE IF NOT EXISTS series_match_rejections (
                user_id     TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                provider    TEXT NOT NULL,
                media_id    TEXT NOT NULL REFERENCES media(id) ON DELETE CASCADE,
                external_id INTEGER NOT NULL,
                PRIMARY KEY (user_id, provider, media_id, external_id)
            );
            """);
    }

    private static async Task Migration_013(SqliteConnection connection)
    {
        // Tracking-site accounts a user linked (AniList for now). The token is
        // encrypted by the server before it is stored; auto_sync is the user's
        // switch for sending reading progress on its own.
        //
        // series_sync holds each user's choices for one series on that site:
        // whether to sync it automatically (null: not decided, which syncs only
        // if the series is already on their list), and whether bare numbers in
        // its file names are volumes or chapters.
        //
        // anilist_id_map caches the AniList id of a MyAnimeList id, for series
        // whose metadata came from MAL. Kept apart from manga_metadata so a
        // rescrape doesn't see it as a change.
        await connection.ExecuteAsync(
            """
            CREATE TABLE IF NOT EXISTS linked_accounts (
                user_id          TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                provider         TEXT NOT NULL,
                external_user_id INTEGER NOT NULL,
                external_name    TEXT NOT NULL,
                avatar_url       TEXT,
                score_format     TEXT,
                access_token     TEXT NOT NULL,
                expires_at       TEXT,
                auto_sync        INTEGER NOT NULL DEFAULT 1,
                linked_at        TEXT NOT NULL,
                PRIMARY KEY (user_id, provider)
            );

            CREATE TABLE IF NOT EXISTS series_sync (
                user_id        TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                provider       TEXT NOT NULL,
                media_id       TEXT NOT NULL REFERENCES media(id) ON DELETE CASCADE,
                auto_sync      INTEGER,
                number_kind    TEXT,
                last_synced_at TEXT,
                PRIMARY KEY (user_id, provider, media_id)
            );

            CREATE TABLE IF NOT EXISTS anilist_id_map (
                mal_id      INTEGER PRIMARY KEY,
                anilist_id  INTEGER,
                resolved_at TEXT NOT NULL
            );
            """);
    }

    private static async Task Migration_012(SqliteConnection connection)
    {
        // Archives a user leaves out of their series progress, such as annuals
        // or bundled volumes. Their own progress stays in reading_progress.
        await connection.ExecuteAsync(
            """
            CREATE TABLE IF NOT EXISTS tracking_ignores (
                user_id    TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                media_id   TEXT NOT NULL REFERENCES media(id) ON DELETE CASCADE,
                ignored_at TEXT NOT NULL,
                PRIMARY KEY (user_id, media_id)
            );
            """);
    }

    private static async Task Migration_011(SqliteConnection connection)
    {
        // Chapters a user marked as read. Kept apart from reading_progress so a
        // mark survives rereading, and progress survives a mark.
        await connection.ExecuteAsync(
            """
            CREATE TABLE IF NOT EXISTS read_marks (
                user_id   TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                media_id  TEXT NOT NULL REFERENCES media(id) ON DELETE CASCADE,
                marked_at TEXT NOT NULL,
                PRIMARY KEY (user_id, media_id)
            );
            """);
    }

    private static async Task Migration_010(SqliteConnection connection)
    {
        // Scheduled library scans, set in the Admin Panel. No row means the
        // library is only scanned on request. Times are UTC.
        await connection.ExecuteAsync(
            """
            CREATE TABLE IF NOT EXISTS library_scan_schedules (
                library_id     TEXT PRIMARY KEY REFERENCES libraries(id) ON DELETE CASCADE,
                interval_hours INTEGER NOT NULL,
                last_run_at    TEXT,
                next_run_at    TEXT NOT NULL
            );
            """);
    }

    private static async Task Migration_009(SqliteConnection connection)
    {
        // Where in the chapter a text book was left. Nullable: comics don't use
        // it, and older clients keep writing without it.
        await connection.ExecuteAsync(
            "ALTER TABLE reading_progress ADD COLUMN position_fraction REAL;");
    }

    private static async Task Migration_008(SqliteConnection connection)
    {
        // parent_id (Migration_004) is filtered on every folder open and during
        // recursive deletes/rescans but was never indexed — full table scans.
        await connection.ExecuteAsync(
            "CREATE INDEX IF NOT EXISTS idx_media_parent ON media(parent_id);");
    }

    private static async Task ApplyMigration(SqliteConnection connection, int version, Func<SqliteConnection, Task> migration)
    {
        using var tx = connection.BeginTransaction();
        await migration(connection);
        await connection.ExecuteAsync(
            "INSERT INTO schema_version (version) VALUES (@version);",
            new { version }, tx);
        tx.Commit();
    }

    private static async Task Migration_007(SqliteConnection connection)
    {
        await connection.ExecuteAsync(
            "ALTER TABLE manga_metadata ADD COLUMN comicvine_id INTEGER;");
    }

    private static async Task Migration_006(SqliteConnection connection)
    {
        await connection.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS manga_metadata (
                media_id        TEXT PRIMARY KEY REFERENCES media(id) ON DELETE CASCADE,
                title           TEXT,
                synopsis        TEXT,
                genres          TEXT,
                score           REAL,
                status          TEXT,
                year            INTEGER,
                mal_id          INTEGER,
                anilist_id      INTEGER,
                source          TEXT,
                last_scraped_at DATETIME
            );

            CREATE TABLE IF NOT EXISTS metadata_config (
                key   TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """);
    }

    private static async Task Migration_005(SqliteConnection connection)
    {
        // Introduce numeric permission levels (1=read-only, 2=download, 3=manage media, 4=admin).
        // Backfill from the legacy 'role' column: admin → 4, everyone else → 2.
        await connection.ExecuteAsync(
            "ALTER TABLE users ADD COLUMN permission_level INTEGER NOT NULL DEFAULT 2;");
        await connection.ExecuteAsync(
            "UPDATE users SET permission_level = 4 WHERE role = 'admin';");
    }

    private static async Task Migration_004(SqliteConnection connection)
    {
        // Links individual chapter archives to their parent folder entry.
        // Cascade is enforced in application code (SQLite ALTER TABLE cannot add FK constraints).
        await connection.ExecuteAsync(
            "ALTER TABLE media ADD COLUMN parent_id TEXT;");
    }

    private static async Task Migration_003(SqliteConnection connection)
    {
        // Server-relative path used by clients to mirror directory structure when downloading
        await connection.ExecuteAsync(
            "ALTER TABLE media ADD COLUMN relative_path TEXT NOT NULL DEFAULT '';");
    }

    private static async Task Migration_002(SqliteConnection connection)
    {
        // Distinguish standalone archives from directory-grouped series
        await connection.ExecuteAsync(
            "ALTER TABLE media ADD COLUMN media_type TEXT NOT NULL DEFAULT 'archive';");
    }

    private static async Task Migration_001(SqliteConnection connection)
    {
        await connection.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS users (
                id TEXT PRIMARY KEY,
                username TEXT UNIQUE NOT NULL,
                password_hash TEXT NOT NULL,
                role TEXT NOT NULL DEFAULT 'user',
                created_at DATETIME DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS libraries (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                root_path TEXT NOT NULL,
                type TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS media (
                id TEXT PRIMARY KEY,
                library_id TEXT NOT NULL REFERENCES libraries(id) ON DELETE CASCADE,
                title TEXT NOT NULL,
                series TEXT,
                volume INTEGER,
                file_path TEXT UNIQUE NOT NULL,
                format TEXT NOT NULL,
                page_count INTEGER,
                cover_cache_path TEXT,
                added_at DATETIME DEFAULT CURRENT_TIMESTAMP
            );

            CREATE INDEX IF NOT EXISTS idx_media_library ON media(library_id);
            CREATE INDEX IF NOT EXISTS idx_media_series ON media(series);

            CREATE TABLE IF NOT EXISTS reading_progress (
                user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                media_id TEXT NOT NULL REFERENCES media(id) ON DELETE CASCADE,
                current_page INTEGER NOT NULL DEFAULT 0,
                is_completed INTEGER NOT NULL DEFAULT 0,
                last_read_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (user_id, media_id)
            );
            """);
    }
}
