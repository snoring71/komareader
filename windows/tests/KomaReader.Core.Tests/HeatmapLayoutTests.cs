using KomaReader.Core;
using Xunit;

namespace KomaReader.Core.Tests;

public class HeatmapLayoutTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void EveryWeekFitsAtAnyDisplayScaling(double scale)
    {
        foreach (var weeks in new[] { 53, 54 })
        {
            const double width = 736;
            var layout = new HeatmapLayout(weeks, width, scale);
            Assert.InRange(layout.Offset(weeks - 1) + layout.Cell, width - 2, width + 0.001);
            Assert.InRange(layout.Cell, 9, 12);
            for (var w = 1; w < weeks; w++)
                Assert.InRange(layout.Offset(w) - layout.Offset(w - 1) - layout.Cell, 1.5, 4.5);
        }
    }
}
