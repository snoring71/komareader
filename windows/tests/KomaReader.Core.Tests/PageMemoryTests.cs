namespace KomaReader.Core.Tests;

public class PageMemoryTests
{
    const long MB = 1024 * 1024;
    static readonly HashSet<int> None = [];

    static Dictionary<int, long> Pages(int count, long bytes) => Enumerable.Range(0, count).ToDictionary(i => i, _ => bytes);

    [Fact]
    public void OrdinaryPagesAreKeptByCount()
    {
        Assert.Empty(PageMemory.ToDrop(Pages(12, 16 * MB), 11, None));
        Assert.Equal([0], PageMemory.ToDrop(Pages(13, 16 * MB), 12, None));
    }

    [Fact]
    public void BigPagesAreKeptByMemory()
    {
        // 7 × 36 MB fit in 256 MB; the farthest go first.
        Assert.Equal([0, 1, 2, 3, 4], PageMemory.ToDrop(Pages(12, 36 * MB), 11, None));
    }

    [Fact]
    public void NeededPagesStayOverTheLimit()
    {
        var needed = Enumerable.Range(0, 8).ToHashSet();
        Assert.Equal([8], PageMemory.ToDrop(Pages(9, 50 * MB), 2, needed));
    }
}
