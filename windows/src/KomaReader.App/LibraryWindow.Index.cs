using KomaReader.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KomaReader.App;

/// <summary>
/// The letter index down the right edge of a long grid in name order, as on the iPad: A to Z,
/// each kana row, 漢 and #; clicking one jumps to its first book or group.
/// </summary>
public sealed partial class LibraryWindow
{
    readonly StackPanel letterIndex = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 84, 22, 24),
        Visibility = Visibility.Collapsed,
    };

    List<object> indexedItems = [];
    bool indexByName;

    void WireLetterIndex()
    {
        root.Children.Insert(root.Children.IndexOf(body) + 1, letterIndex);
        root.SizeChanged += (_, _) => UpdateLetterIndex(indexedItems, indexByName);
    }

    static string IndexName(object item) => item switch
    {
        BookGroup group => group.DisplayName,
        LibraryBook book => book.Title,
        _ => "",
    };

    void UpdateLetterIndex(List<object> items, bool byName)
    {
        indexedItems = items;
        indexByName = byName;
        letterIndex.Children.Clear();
        var anchors = new List<(string Key, object Item)>();
        if (byName && items.Count > 24)
        {
            var seen = new HashSet<string>();
            foreach (var item in items)
            {
                var key = IndexKey.Of(IndexName(item));
                if (seen.Add(key)) anchors.Add((key, item));
            }
        }
        if (anchors.Count < 2)
        {
            letterIndex.Visibility = Visibility.Collapsed;
            ReserveIndexRoom(false);
            return;
        }
        ReserveIndexRoom(true);
        var room = Math.Max(120, root.ActualHeight - 150);
        var height = Math.Clamp(room / anchors.Count, 8, 18);
        // Too many to fit: every other one (the jump still finds the nearest).
        var step = height < 10 ? 2 : 1;
        if (step > 1) height = Math.Clamp(room / ((anchors.Count + 1) / 2), 8, 18);
        for (var i = 0; i < anchors.Count; i += step)
        {
            var (key, item) = anchors[i];
            var button = new Button
            {
                Style = Look.PlainButtonStyle,
                Width = 22,
                Height = height,
                Padding = new Thickness(0),
                Content = new TextBlock
                {
                    Text = key,
                    FontSize = Math.Min(11.5, height * 0.78),
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = Look.Font,
                    Foreground = Look.Brush(palette.Secondary),
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
            ToolTipService.SetToolTip(button, key);
            button.Click += (_, _) => JumpTo(item);
            letterIndex.Children.Add(button);
        }
        letterIndex.Visibility = Visibility.Visible;
    }

    /// <summary>Keeps the covers clear of the index: the grid's right edge moves in while it shows.</summary>
    void ReserveIndexRoom(bool on)
    {
        var right = on ? 66.0 : 20.0;
        // The Resume pill moves in too, so it doesn't sit over the index (22 wide, 22 from the edge).
        var pillRight = on ? 58.0 : 26.0;
        if (resumePill.Margin.Right != pillRight) resumePill.Margin = new Thickness(0, 0, pillRight, 24);
        if (grid.Padding.Right != right) grid.Padding = new Thickness(grid.Padding.Left, grid.Padding.Top, right, grid.Padding.Bottom);
    }

    void JumpTo(object item)
    {
        grid.ScrollIntoView(item, ScrollIntoViewAlignment.Leading);
        grid.UpdateLayout();
        // Clear of the frosted top bar.
        if (Scroller is { } scroller && scroller.VerticalOffset > 0)
            scroller.ChangeView(null, Math.Max(0, scroller.VerticalOffset - 80), null, disableAnimation: true);
    }
}
