using System.Globalization;
using System.Text.RegularExpressions;

namespace Rekindle.Core.Services;

/// <summary>
/// Works out how many chapters and volumes of a series a user has read, as a
/// tracking site counts them, from the file names of the archives they
/// finished.
/// </summary>
/// <remarks>
/// Only numbers the names mark clearly are counted: "v03", "Vol. 3" and
/// "Volume 3" for volumes, "c012", "Ch. 12", "Chapter 12" and "#12" for
/// chapters. A bare number, as in "Berserk 01.cbz", could be either, so it
/// counts only once the user has said which (<see cref="NumberKind"/>).
/// Anything in brackets, such as a year or a scan group, is left out.
/// </remarks>
public static partial class AniListProgress
{
    public static class NumberKind
    {
        public const string Volume = "volume";
        public const string Chapter = "chapter";

        public static bool IsValid(string? kind) => kind is null or Volume or Chapter;
    }

    /// <param name="PathInSeries">
    /// The archive's path below the series folder, such as
    /// "Vol. 02/Berserk c012.cbz".
    /// </param>
    /// <param name="Completed">Finished or marked as read.</param>
    public record Archive(string PathInSeries, bool Completed);

    /// <param name="Chapters">Highest chapter finished, or null if none counts.</param>
    /// <param name="Volumes">
    /// Highest volume whose every archive is finished, or null if none counts.
    /// </param>
    /// <param name="HasBareNumbers">
    /// Some archives are numbered with nothing saying whether that's a volume
    /// or a chapter, and the user hasn't said which.
    /// </param>
    public record Result(int? Chapters, int? Volumes, bool HasBareNumbers);

    /// Numbers read from one archive's path.
    public record Numbers(double? Volume, double? Chapter, double? Bare);

    private static readonly HashSet<string> Extensions =
        [".cbz", ".cbr", ".cb7", ".zip", ".rar", ".7z", ".pdf", ".epub", ".mobi", ".azw", ".azw3"];

    /// <param name="seriesTitle">
    /// The series folder's name. Taken off the start of file names before a
    /// bare number is looked for, so the 8 in "Kaiju No. 8 012.cbz" isn't one.
    /// </param>
    /// <param name="numberKind">What bare numbers count as, if the user said.</param>
    public static Result Compute(IEnumerable<Archive> archives, string? seriesTitle, string? numberKind)
    {
        double? maxChapter = null;
        var volumes = new Dictionary<int, bool>(); // volume → every archive in it finished
        var hasBare = false;

        foreach (var archive in archives)
        {
            var numbers = Parse(archive.PathInSeries, seriesTitle);
            var volume = numbers.Volume;
            var chapter = numbers.Chapter;

            if (volume is null && chapter is null && numbers.Bare is { } bare)
            {
                switch (numberKind)
                {
                    case NumberKind.Volume: volume = bare; break;
                    case NumberKind.Chapter: chapter = bare; break;
                    default: hasBare = true; break;
                }
            }

            if (chapter is { } c && archive.Completed && (maxChapter is null || c > maxChapter))
                maxChapter = c;

            if (volume is { } v)
            {
                var key = (int)Math.Floor(v);
                volumes[key] = volumes.TryGetValue(key, out var allRead)
                    ? allRead && archive.Completed
                    : archive.Completed;
            }
        }

        int? readVolumes = volumes.Where(kv => kv.Value).Select(kv => (int?)kv.Key).Max();
        return new Result(
            maxChapter is { } m ? (int)Math.Floor(m) : null,
            readVolumes,
            hasBare);
    }

    /// <summary>
    /// Whether an archive falls within what a tracking site says the user has
    /// read: its volume is at most <paramref name="volumesRead"/>, or its
    /// chapter (the last, for a range) at most <paramref name="chaptersRead"/>.
    /// An archive with no number it can be placed by never does.
    /// </summary>
    public static bool IsWithin(string pathInSeries, string? seriesTitle, string? numberKind, int chaptersRead, int volumesRead)
    {
        var numbers = Parse(pathInSeries, seriesTitle);
        var volume = numbers.Volume;
        var chapter = numbers.Chapter;
        if (volume is null && chapter is null && numbers.Bare is { } bare)
        {
            if (numberKind == NumberKind.Volume) volume = bare;
            else if (numberKind == NumberKind.Chapter) chapter = bare;
        }

        if (volume is { } v && volumesRead > 0 && Math.Floor(v) <= volumesRead) return true;
        if (chapter is { } c && chaptersRead > 0 && c <= chaptersRead) return true;
        return false;
    }

    /// Reads the volume, chapter and any bare number from an archive's path
    /// below the series folder.
    public static Numbers Parse(string pathInSeries, string? seriesTitle)
    {
        var segments = pathInSeries.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return new Numbers(null, null, null);

        var fileName = StripExtension(segments[^1]);
        var file = StripBrackets(fileName);

        double? volume = Match(VolumePattern(), file);
        double? chapter = MatchChapter(file);

        // A folder such as "Vol. 03" gives the volume of the chapters in it.
        for (var i = segments.Length - 2; volume is null && i >= 0; i--)
            volume = Match(VolumePattern(), StripBrackets(segments[i]));

        double? bare = null;
        if (volume is null && chapter is null)
        {
            var rest = file;
            if (!string.IsNullOrWhiteSpace(seriesTitle))
            {
                var title = StripBrackets(seriesTitle).Trim();
                if (title.Length > 0 && rest.TrimStart().StartsWith(title, StringComparison.OrdinalIgnoreCase))
                    rest = rest.TrimStart()[title.Length..];
            }
            var bareMatch = BarePattern().Match(rest);
            if (bareMatch.Success)
                bare = ParseNumber(bareMatch.Groups["n"].Value);
        }

        return new Numbers(volume, chapter, bare);
    }

    private static string StripExtension(string name)
    {
        var ext = Path.GetExtension(name);
        return Extensions.Contains(ext.ToLowerInvariant()) ? name[..^ext.Length] : name;
    }

    private static string StripBrackets(string text) => BracketPattern().Replace(text, " ");

    private static double? Match(Regex pattern, string text)
    {
        var match = pattern.Match(text);
        return match.Success ? ParseNumber(match.Groups["n"].Value) : null;
    }

    /// A chapter range such as "c001-008" counts as its last chapter.
    private static double? MatchChapter(string text)
    {
        var match = ChapterPattern().Match(text);
        if (!match.Success) return null;
        return match.Groups["to"].Success
            ? ParseNumber(match.Groups["to"].Value)
            : ParseNumber(match.Groups["n"].Value);
    }

    private static double? ParseNumber(string digits) =>
        double.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
        && n < 100_000
            ? n
            : null;

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]|\{[^}]*\}")]
    private static partial Regex BracketPattern();

    [GeneratedRegex(@"(?<![\p{L}\d])(?:volume|vol|v)\.?\s*(?<n>\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex VolumePattern();

    [GeneratedRegex(@"(?:(?<![\p{L}\d])(?:chapter|chap|ch|c)\.?\s*|#\s*)(?<n>\d+(?:\.\d+)?)(?:\s*-\s*(?<to>\d+(?:\.\d+)?))?", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterPattern();

    [GeneratedRegex(@"(?<![\p{L}\d.])(?<n>\d{1,4}(?:\.\d+)?)(?![\p{L}\d])")]
    private static partial Regex BarePattern();
}
