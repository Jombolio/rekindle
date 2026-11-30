namespace Rekindle.Core.Models;

/// <summary>
/// A tracking-site account (AniList for now) a Rekindle user linked to their
/// own. Each user links at most one account per provider.
/// </summary>
public class LinkedAccount
{
    public const string AniList = "anilist";

    public string UserId { get; set; } = string.Empty;
    public string Provider { get; set; } = AniList;
    public long ExternalUserId { get; set; }
    public string ExternalName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }

    /// The user's score format on the site, such as POINT_10 or POINT_5.
    /// Scores travel as 0 to 100 either way; clients use this to show them.
    public string? ScoreFormat { get; set; }

    /// The access token, encrypted by the server. Never sent to clients.
    public string AccessToken { get; set; } = string.Empty;

    /// When the token stops working, if known. AniList tokens can't be
    /// refreshed, so after this the user has to link the account again.
    public DateTime? ExpiresAt { get; set; }

    /// Whether finished chapters are sent to the site on their own.
    public bool AutoSync { get; set; } = true;

    public DateTime LinkedAt { get; set; } = DateTime.UtcNow;

    public bool IsExpired(DateTime now) => ExpiresAt is { } at && at <= now;
}

/// <summary>
/// One user's choices for one series on a tracking site.
/// </summary>
public class SeriesSync
{
    public string UserId { get; set; } = string.Empty;
    public string Provider { get; set; } = LinkedAccount.AniList;
    public string MediaId { get; set; } = string.Empty;

    /// True or false once the user has chosen. Null until then: the series
    /// is then synced only if it is already on their list, so a wrong
    /// metadata match never adds a series to it.
    public bool? AutoSync { get; set; }

    /// What bare numbers in the series' file names count as ("volume" or
    /// "chapter"), as in "Berserk 01.cbz". Null: not known, so they're not
    /// counted.
    public string? NumberKind { get; set; }

    public DateTime? LastSyncedAt { get; set; }

    /// The series on the site the user confirmed this folder is. Wins over
    /// the folder's metadata. Null: use the metadata, if any.
    public int? ExternalId { get; set; }
}
