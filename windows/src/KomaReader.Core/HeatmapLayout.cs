namespace KomaReader.Core;

/// <summary>
/// Where the year heatmap's squares go: every week fits the width, and every square is the same
/// size and starts on a whole screen pixel at any display scaling.
/// </summary>
public readonly struct HeatmapLayout
{
    const double Gap = 3;
    readonly double scale;
    readonly double pitch;

    /// <summary>The side of a square.</summary>
    public double Cell { get; }

    public HeatmapLayout(int weeks, double width, double scale)
    {
        this.scale = scale > 0 ? scale : 1;
        weeks = Math.Max(2, weeks);
        var pixels = Math.Floor(width * this.scale);
        var cell = Math.Max(1, Math.Round((pixels - Gap * this.scale * (weeks - 1)) / weeks));
        Cell = cell / this.scale;
        pitch = Math.Max(0, (pixels - cell) / (weeks - 1));
    }

    /// <summary>The left edge of a week's column, or the top of a weekday's row.</summary>
    public double Offset(int index) => Math.Round(index * pitch) / scale;
}
