using System.Text.Json;
using System.Text.Json.Serialization;

namespace KomaReader.Core;

// Typed views of a record's groups (docs/SCHEMA.md, "books/<bookId>.json"). Each keeps the
// keys it does not know in Extra, so a group written back loses nothing a newer app added.
// Choices that may gain values later (direction, fit, night mode and so on) stay strings:
// readers treat values they do not know as the default.

public abstract class SyncGroup
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A group that holds nothing but its date (<c>progressReset</c>, <c>removed</c>).</summary>
public class Dated : SyncGroup
{
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class FileInfo : SyncGroup
{
    /// <summary>Path relative to the library folder, with "/" separators.</summary>
    public string Path { get; set; } = "";
    public long? Size { get; set; }
    public DateTimeOffset? Modified { get; set; }
    /// <summary>Hex digest of the first and last 64 KB, set once the book has been opened.</summary>
    public string? Fingerprint { get; set; }
}

/// <summary>The book's data, as edits (<c>metadata</c>) or an online match's values.</summary>
public class BookData : SyncGroup
{
    public string? Series { get; set; }
    public string? Number { get; set; }
    public string? Title { get; set; }
    public string? Volume { get; set; }
    public int? Count { get; set; }
    public string? Summary { get; set; }
    public int? Year { get; set; }
    public int? Month { get; set; }
    public int? Day { get; set; }
    public virtual List<string>? Writers { get; set; }
    public List<string>? Pencillers { get; set; }
    public List<string>? Inkers { get; set; }
    public List<string>? Colorists { get; set; }
    public List<string>? Letterers { get; set; }
    public List<string>? CoverArtists { get; set; }
    public List<string>? Editors { get; set; }
    public List<string>? Translators { get; set; }
    public string? Publisher { get; set; }
    public string? Imprint { get; set; }
    public List<string>? Genres { get; set; }
    public string? Language { get; set; }
    public string? AgeRating { get; set; }
    public string? Isbn { get; set; }
    public string? Web { get; set; }
}

/// <summary>The user's own edits to the book's data. <c>writers</c> is always written.</summary>
public sealed class Metadata : BookData
{
    public override List<string>? Writers { get => base.Writers ?? []; set => base.Writers = value; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>An online match's values: book data plus tags and reading direction.</summary>
public sealed class OnlineValues : BookData
{
    public List<string>? Tags { get; set; }
    public bool? RightToLeft { get; set; }
}

public sealed class TagsGroup : SyncGroup
{
    /// <summary>The user's tags for the book, in the user's spelling.</summary>
    public List<string> Value { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class CoverEdit : SyncGroup
{
    public static readonly DateTimeOffset AutomaticDate = DateTimeOffset.UnixEpoch;
    public int Page { get; set; }
    /// <summary>x, y, width, height as fractions of the page after rotation.</summary>
    public double[] Crop { get; set; } = [0, 0, 1, 1];
    /// <summary>Degrees clockwise: 0, 90, 180 or 270.</summary>
    public int Rotation { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The first page, uncropped and upright: the same as having no edit.</summary>
    [JsonIgnore]
    public bool IsDefault => Page == 0 && Rotation % 360 == 0 && Crop.SequenceEqual([0.0, 0, 1, 1]);
}

public sealed class Flags : SyncGroup
{
    public bool Favorite { get; set; }
    public bool Bookmarked { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Reading direction as version 0.1 wrote it. Kept up to date for older versions.</summary>
public sealed class ReaderSettings : SyncGroup
{
    /// <summary><c>ltr</c> or <c>rtl</c>.</summary>
    public string Direction { get; set; } = "ltr";
    /// <summary><c>auto</c>, <c>single</c> or <c>double</c>.</summary>
    public string Layout { get; set; } = "auto";
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>The book's own reader settings. A key left out means "use the default for books".</summary>
public sealed class ReaderOptions : SyncGroup
{
    public string? Direction { get; set; }
    public string? PortraitLayout { get; set; }
    public string? LandscapeLayout { get; set; }
    public string? Fit { get; set; }
    public string? Background { get; set; }
    public double? BindingShadow { get; set; }
    public bool? SplitDoublePages { get; set; }
    public double? Contrast { get; set; }
    public double? Sharpness { get; set; }
    public double? PaperGrain { get; set; }
    public double? PaperTint { get; set; }
    public double? Brightness { get; set; }
    public double? Gamma { get; set; }
    public double? Saturation { get; set; }
    public bool? BlackAndWhite { get; set; }
    public bool? AutoFix { get; set; }
    public string? NightMode { get; set; }
    public bool? NightOnlyInDark { get; set; }
    public double? Descreen { get; set; }
    public double? JpegCleanup { get; set; }
    public bool? SharperScaling { get; set; }
    public bool? KeepColorPages { get; set; }
    public bool? Upscale { get; set; }
    public string? PaperStock { get; set; }
    public bool? AutoTrim { get; set; }
    public string? PageTurn { get; set; }
    public bool? PageEdges { get; set; }
    public PageCrop? Crop { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PageCrop : SyncGroup
{
    public static readonly double[] None = [0, 0, 1, 1];
    public double[] Left { get; set; } = [0, 0, 1, 1];
    public double[] Right { get; set; } = [0, 0, 1, 1];
    /// <summary><c>mirrored</c>, <c>same</c> or <c>separate</c>.</summary>
    public string Link { get; set; } = "mirrored";

    static double[] Valid(double[]? rect) => rect is { Length: 4 } ? rect : None;

    /// <summary><paramref name="rect"/> flipped side to side.</summary>
    public static double[] Mirror(double[] rect)
    {
        var r = Valid(rect);
        return [Math.Max(0, 1 - r[0] - r[2]), r[1], r[2], r[3]];
    }

    /// <summary>
    /// The crop for a page on <paramref name="side"/>, as <c>[x, y, width, height]</c>. For an
    /// image holding two pages shown whole: the left page's outer edge to the right page's.
    /// </summary>
    public double[] RectFor(PageSide side)
    {
        var l = Valid(Left);
        var r = Valid(Right);
        switch (side)
        {
            case PageSide.Left: return l;
            case PageSide.Right: return r;
            default:
                var minX = l[0] / 2;
                var maxX = 0.5 + (r[0] + r[2]) / 2;
                var minY = Math.Min(l[1], r[1]);
                var maxY = Math.Max(l[1] + l[3], r[1] + r[3]);
                return [minX, minY, maxX - minX, maxY - minY];
        }
    }

    [JsonIgnore]
    public bool IsNone => Valid(Left).SequenceEqual(None) && Valid(Right).SequenceEqual(None);
}

public sealed class Progress : SyncGroup
{
    /// <summary>Zero-based index of the first page on screen.</summary>
    public int Page { get; set; }
    public int PageCount { get; set; }
    public bool Finished { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>
    /// The newest <c>updatedAt</c> among the other devices' entries that the writing device had
    /// (1970 when it had none). A finish on another device after this date was unknown to it,
    /// so this entry, if unfinished, does not undo it. Null in entries written before this rule:
    /// those count as knowing everything up to <see cref="UpdatedAt"/>.
    /// </summary>
    public DateTimeOffset? Seen { get; set; }

    public static readonly DateTimeOffset NothingSeen = DateTimeOffset.UnixEpoch;
}

public sealed class PageBookmarks : SyncGroup
{
    public List<int> Pages { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Rating : SyncGroup
{
    /// <summary>1 to 5, or null for a removed rating.</summary>
    public int? Value { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Online : SyncGroup
{
    public string? Source { get; set; }
    public string? Id { get; set; }
    public string? Url { get; set; }
    public OnlineValues? Values { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    [JsonIgnore]
    public bool IsMatched => Source is not null;
}

public sealed class PageTable : SyncGroup
{
    public List<int> Hidden { get; set; } = [];
    public List<int> Joined { get; set; } = [];
    public List<int> Alone { get; set; } = [];
    public bool Shift { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
