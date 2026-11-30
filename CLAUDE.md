# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository layout

```
android/    Native Android client (Kotlin / Jetpack Compose)
desktop/    Desktop client — Linux & Windows (Flutter / Dart)
server/     Backend server (C# / .NET 10 / ASP.NET Core)
wiki/       GitHub Wiki source (Markdown)
fastlane/   F-Droid store metadata and build recipe
```

---

## Commands

### Server

```bash
cd server
dotnet run --project Rekindle.Server          # dev run
dotnet build                                   # build only
dotnet test                                    # all tests
dotnet test --filter "FullyQualifiedName~Unit" # unit tests only
dotnet test --filter "FullyQualifiedName~Integration" # integration only
dotnet publish Rekindle.Server /p:PublishProfile=linux-x64   # release Linux
dotnet publish Rekindle.Server /p:PublishProfile=win-x64     # release Windows
```

### Desktop client

```bash
cd desktop
flutter run -d linux      # run on Linux
flutter run -d windows    # run on Windows
flutter analyze           # lint
flutter test              # widget tests
flutter build linux  --release --obfuscate --split-debug-info=symbols/
flutter build windows --release --obfuscate --split-debug-info=symbols/
```

### Android client

```bash
cd android
./gradlew assembleDebug          # debug APK
./gradlew assembleRelease        # release APK (requires keystore)
./gradlew :app:compileDebugKotlin  # type-check only, fast
```

---

## Server architecture

**Two projects inside `server/`:**

- `Rekindle.Core` — domain logic: models, repositories, services, DB migrations. No ASP.NET dependency.
- `Rekindle.Server` — ASP.NET host: controllers, DI wiring (`Program.cs`), authorization policies, publish profiles.

**Database:** SQLite via Dapper (no ORM). `DbInitializer` runs numbered migrations sequentially on startup (`Migration_001` … `Migration_N`). To add a schema change, add a new `Migration_00N` method and register it in `ApplyMigrationsAsync`. Never modify existing migrations.

**Authorization** is claim-based, not role-based. The JWT contains a `permission_level` integer claim. `PermissionPolicies` maps named policies to minimum levels (1 = read, 2 = download, 3 = manage media, 4 = admin). Apply policies with `[Authorize(Policy = PermissionPolicies.IsAdmin)]` etc.

**Cover generation** is a background `Channel<CoverJob>` pipeline. The scanner enqueues jobs; `CoverGenerationService` dequeues and writes JPEG thumbnails. Custom covers take priority: `rekindle-cover.*` > `cover.*` > first archive image (checked per directory and inside archives).

**Page cache** lives under `CachePath/pages/{mediaId}/` with a `manifest.json` tracking page filenames and spread flags. `ArchiveService` extracts on first access and evicts LRU entries when the cache exceeds `CacheMaxSizeBytes`.

**Landing page:** `GET /` serves a self-contained HTML page (`Rekindle.Server/Landing/LandingPage.cs`, icon embedded) explaining Rekindle, the app downloads and this server's address. No client calls `/`; API routes are untouched. Admin contact links come from `Rekindle:Contacts` in appsettings.json (live-reloaded), filtered by `ContactLinks` to http/https/mailto and HTML-encoded. `Rekindle:LandingTheme` (System/Light/Dark) fixes the page's colour scheme.

**AniList account linking** (`AniListController`, `AniListSyncService`): each user links their own AniList account by pasting a token from AniList's "pin" page (implicit grant, client id in `metadata_config` as `anilist_client_id`). Tokens are encrypted via `ISecretProtector` (Data Protection, keys in `DataPath/keys`). Finishing or marking a chapter enqueues an `AniListSyncJob`; `AniListSyncWorker` batches them and raises (never lowers) AniList progress, worked out from file names by `AniListProgress`. Series not on the user's list are only synced once the user turns them on. These endpoints never return 401 (clients treat 401 as a lost Rekindle session); an expired AniList token is `state: "expired"` or 409. Scraping and sync share one `AniListRateLimiter`.

**AniList series and import:** a series is the nearest folder the user matched themselves (`series_sync.external_id`, per user, wins over metadata) or, in a manga library only, with metadata carrying an AniList or MAL id. Manga and book libraries take part; light novels (AniList format `NOVEL`) match only book-library folders, everything else only manga libraries. `AniListImportService` reads the user's whole `MediaListCollection(type: MANGA)` (never anime), matches it to folders by id (MAL ids straight from the list), suggests exact normalized-title matches for the rest (`NormalizeTitle`), and on `/import/apply` only adds read marks up to AniList's progress (COMPLETED/REPEATING mark everything). It never removes marks or writes to AniList. Rejected suggestions live in `series_match_rejections`.

**Metadata scraping** routes strictly by library type: comics → ComicVine only; manga → MAL then AniList. `MetadataScraperService.ScrapeAsync` returns a `ScrapeResult` with status `Created | NoChange | Conflict` — conflicts are never written automatically; the client must call `/commit`.

---

## Desktop client architecture (Flutter)

State management is **Riverpod** throughout. Providers live in `desktop/lib/providers/`; screens consume them via `ref.watch` / `ref.read`.

Navigation is **GoRouter** (`desktop/lib/app.dart`). The router refreshes on `sourcesProvider` and `authProvider` changes so auth state drives redirects automatically. A 401 interceptor in `ApiClient` calls `clearToken` on the active source, which cascades through the provider graph and redirects to `/libraries`.

**Multi-server support:** `sourcesProvider` holds a list of `ServerSource` objects (persisted via `shared_preferences`). `activeSourceIdProvider` tracks which source the current screen is operating against. `apiClientProvider` derives from both.

**Local progress queue:** Reading progress is written to a local SQLite DB (`sqflite`) and synced to the server with a 3-second debounce. On reconnect, `syncPendingProgress` flushes unsynced rows.

**Reader:** `reader_provider.dart` holds `ReaderState` (currentPage, totalPages, direction, doublePage, scrollMode, spreads). Page-turn navigation gates on `_pageAnimating` to prevent rapid-tap overshooting. Double-page mode uses `buildSlides()` which auto-detects landscape spreads and always isolates the cover (page 0).

---

## Android client architecture

**Single-activity** app. Navigation via Jetpack Compose `NavHost` (`NavGraph.kt`). All transitions use 150 ms fade with a `blockInput` overlay to prevent mis-taps during animations.

**ViewModels** are `@HiltViewModel`. Each screen has one ViewModel. `MultiSourceLibraryViewModel` is the top-level VM that owns the source list and library data; it uses a raw `OkHttpClient` directly rather than Retrofit (the Retrofit singleton is for authenticated per-source calls).

**Retrofit singleton** is scoped to the active source via `BaseUrlInterceptor` (rewrites the base URL at request time from `PrefsStore.activeSource`). `AuthInterceptor` attaches the Bearer token. `UnauthorizedInterceptor` clears the active source token on 401, triggering `MainViewModel.tokenLost` which pops the nav stack to Libraries.

**Progress** is saved to a local Room-like table (`progress_queue`) via `ProgressQueueDao` and synced to the server on close or after a debounce. Completed archives reopen at page 0.

**Downloads** are managed by `DownloadRepository` which tracks per-archive and per-folder download state as `StateFlow`s consumed directly by screens.

---

## Key cross-cutting decisions

- **Completed archives restart at page 0.** Both clients check `isCompleted` from progress before restoring `currentPage`.
- **`NaturalStringComparer`** is used everywhere filenames are sorted (archive entries, directory listings) so "Chapter 2" < "Chapter 10".
- **`FilenameParser`** extracts series/volume/issue metadata from filenames. The scraper uses `media.Title` (folder name), not `media.Series` (parsed from issue filenames), to avoid wrong search terms.
- **Spread detection** is server-side: `width > height` per page, stored in the manifest. Clients consume the `spreads` boolean array; they do not detect spreads themselves.
- **Text books are read as EPUB, streamed.** Kindle formats convert once (`MobiConverter`, cached under `CachePath/books/`). `/book/manifest` and `/book/content/{path}` stream one file at a time straight out of the archive and are open to level 1, like comic pages. `/book` returns the whole file and needs the download permission, so level 1 can read but never holds a copy.
- **For text books, "pages" are chapters.** `/pagecount` returns the spine count, not images. Progress also carries `positionFraction` (0 to 1 within the chapter). A book is completed only near the end of its last chapter, not on reaching it.
- **Permission levels** are integers, not enums, in both server JWT claims and client prefs. Level 4 = admin everywhere.
