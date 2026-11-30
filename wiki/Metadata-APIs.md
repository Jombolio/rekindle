# Metadata APIs

Rekindle can automatically fetch series information; synopsis, genres, score, publication year, and status from third-party databases. This appears as an "About" card at the top of any manga or comic series view.

Metadata is stored in the server's local database after the first scrape. It is never silently overwritten; if a re-scrape returns different data, a diff dialog lets you choose which version to keep.

Only **admins** can trigger scrapes or configure API keys. All users can view cached metadata.

---

## Sources

| Source | Used for | Key required? | Rate limit |
|--------|----------|---------------|------------|
| [ComicVine](https://comicvine.gamespot.com) | Comics only | Yes | 200 req / resource / hour |
| [MyAnimeList](https://myanimelist.net) | Manga only | Yes | Varies |
| [AniList](https://anilist.co) | Manga only (automatic fallback) | No | 30 req / min |

Routing is **strict and exclusive**:

- **Comic libraries** → ComicVine only. MAL and AniList are never queried. No key = no metadata.
- **Manga libraries** → MyAnimeList first (if a key is set), then AniList as a fallback if MAL returns no result.
- The sources are never mixed across library types.

---

## Getting a ComicVine API Key

ComicVine is a community-maintained comic database covering Western comics, graphic novels, and more.

1. Create a free account at [comicvine.gamespot.com](https://comicvine.gamespot.com).
2. Go to **[comicvine.gamespot.com/api](https://comicvine.gamespot.com/api)**.
3. Your API key is shown at the top of the page under **"Your API Key"**. Copy it.
4. In the Rekindle client, go to **Admin Panel → APIs** and paste it into **ComicVine API Key**, then click **Save**.

> ComicVine uses velocity detection in addition to the hourly quota. Rekindle enforces a minimum 1-second gap between requests to avoid triggering it.

---

## Getting a MyAnimeList Client ID

MyAnimeList is the primary source for manga metadata.

1. Log in at [myanimelist.net](https://myanimelist.net) (create a free account if you don't have one).
2. Go to **[myanimelist.net/apiconfig](https://myanimelist.net/apiconfig)** and click **Create ID**.
3. Fill in the form:
   - **App Name:** `Rekindle` (or any name)
   - **App Type:** `other`
   - **App Description:** A brief note (e.g. "Personal self-hosted reader")
   - **App Redirect URL:** `http://localhost` (required as a placeholder even though Rekindle does not use OAuth)
4. Accept the licence agreement and click **Submit**.
5. Copy the **Client ID** shown on the next page.
6. In the Rekindle client, go to **Admin Panel → APIs** and paste it into **MAL Client ID**, then click **Save**.

> Rekindle only makes read-only `GET` requests to MAL. It never posts to or modifies your account.

---

## AniList

AniList is used automatically as a fallback when MAL is not configured or returns no result. No registration or API key is required. Rekindle enforces a sliding-window cap of 30 requests per minute to stay within AniList's rate limits. Scraping and account sync (below) share that cap.

---

## Linking AniList accounts

Each user can link their own AniList account to their account on this server. A manga or light novel series' chapter list then shows an **AniList** card where they can set the series' status, score, and chapters and volumes read on their AniList list. Account linking is open to every permission level: it only changes the user's own AniList list.

### Turning it on (admins)

Linking needs an AniList API client. You only need its client ID, not its secret.

1. Sign in at [anilist.co](https://anilist.co) and go to **[anilist.co/settings/developer](https://anilist.co/settings/developer)**.
2. Click **Create New Client**. Use any name, such as `Rekindle`, and set **Redirect URL** to `https://anilist.co/api/v2/oauth/pin`.
3. Copy the client's **ID** (a number).
4. In the Rekindle client, go to **Admin Panel → APIs** and paste it into **AniList client ID**, then click **Save**.

The redirect URL makes AniList show users a token to paste into Rekindle instead of sending them back to a server, so the same client works whatever address your server has.

### Linking an account (users)

1. Open a manga or light novel series and choose **Link account** on its AniList row, or on desktop go to **Settings → AniList**.
2. Choose **Open AniList**, sign in, and approve Rekindle. AniList shows a long token.
3. Copy all of it, paste it into Rekindle, and choose **Link**.

AniList tokens last a year. When one expires, or is revoked on AniList, the card shows **Reconnect**. The server keeps tokens encrypted, with its encryption keys in the `keys` folder inside the data folder. Back that folder up with the database: without it, users have to link their accounts again.

### Automatic progress

When a user finishes a chapter, or marks chapters as read, Rekindle raises their progress on AniList:

- **It only goes up.** Rekindle never lowers AniList's chapter or volume count.
- **It only touches series the user chose.** Until a user turns **Update AniList as I read** on for a series, Rekindle only updates it if it's already on their AniList list. A wrong metadata match therefore can't add a series they never read.
- **Status follows.** A planned, paused or dropped series becomes *Reading*; reaching the last chapter or volume of a finished series makes it *Completed*. Completed and rereading series keep their status.
- Users can turn it off for one series on its card, or for every series (desktop: **Settings → AniList**; Android: the card's **⋮** menu).

Progress is read from file and folder names inside the series: volumes from `v03`, `Vol. 3` or `Volume 3`, chapters from `c012`, `Ch. 12`, `Chapter 12` or `#12`. A volume counts once every file in it is finished. Files with only a number, such as `Berserk 01.cbz`, could be either, so the card asks the user once whether they are volumes or chapters. Files marked **Not tracked** are left out.

Series whose metadata came from MyAnimeList are matched to AniList by their MyAnimeList ID.

### Light novels and matching by hand

Book libraries get the AniList card too, for light novels. A light novel folder has no metadata, so each user matches it themselves: choose **Find** on the folder's AniList card, search AniList, pick the series and confirm it's the same one. A manga folder with no metadata, or matched to the wrong series, can be matched the same way.

- A match only applies to the user who made it, and wins over the folder's metadata for them. **Unmatch** goes back to the metadata.
- Light novels are only offered for folders in book libraries, and manga, manhwa and manhua only for folders in manga libraries.
- Put each light novel series in a folder of its own: only folders can be matched. Volumes are read from file names such as `Overlord v03.epub` or `Vol. 3`.

### Importing an AniList list

Desktop: **Settings → AniList → Import list**. Android: **Import my AniList list** in a series' AniList **⋮** menu. Rekindle reads the user's manga, manhwa, manhua, one-shots and light novels on AniList (never anime) and shows:

| Group | What it holds |
|-------|---------------|
| **In your libraries** | Series matched by metadata or by the user, with their AniList progress and how many files that would mark as read. The user picks which to mark. |
| **Possible matches** | Folders whose name is the same as a series on the list (ignoring case, accents, punctuation and asides such as "(Light Novel)"). The user confirms each with **Same series** or turns it down with **Not this**, which stops it being suggested again. |
| **Not in your libraries** | The rest of the list, with links to AniList. |

Importing only adds read marks: files whose volume or chapter is within the user's AniList progress, or every file of a series they completed. It never removes a read mark and never changes anything on AniList. Files with no volume or chapter number in their names are only marked for a completed series.

---

## Scraping metadata for a series

1. Navigate to any manga or comic **series** (the folder view showing the list of issues, not an individual issue).
2. An **About** card appears at the top of the issue list.
3. As an admin, tap the **↻ (refresh)** icon in the About card.
4. Rekindle queries the appropriate source and compares the result with any stored data:

| Result | What happens |
|--------|-------------|
| No prior metadata | Data is written immediately and displayed. |
| Matches stored data | No write is performed. A "Metadata is already up to date" notice is shown. |
| Conflicts with stored data | A **diff dialog** shows the changed fields side-by-side. Choose **Keep existing** to leave stored data unchanged, or **Use new data** to overwrite with the fresh result. |

---

## Tips

- **Folder names matter.** Rekindle searches for metadata using the series folder name. If a folder is named `One Piece (Color)`, the `(Color)` part is automatically stripped before querying. Brackets are preserved, `[Oshi No Ko]` is searched as-is.
- **No result?** Rename the folder to match the series title exactly as it appears on ComicVine or MyAnimeList, then re-scrape.
- **Manual editing** is available to users with permission level 3 or higher, tap the pencil icon in the About card to edit any field directly without triggering a rescrape.
