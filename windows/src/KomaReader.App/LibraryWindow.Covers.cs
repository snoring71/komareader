using System.Runtime.InteropServices.WindowsRuntime;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// The book menu's Cover submenu, as on the iPad: Edit Cover… (any page, turned and cropped),
/// Use Default Cover and Regenerate Cover. An edit is saved as the book's cover recipe and the
/// cover made from it (covers/&lt;id&gt;.custom.jpg), so every device shows it.
/// </summary>
public sealed partial class LibraryWindow
{
    MenuFlyoutSubItem CoverMenu(LibraryBook book, List<LibraryBook> books)
    {
        var menu = new MenuFlyoutSubItem { Text = "Cover", Icon = new FontIcon { Glyph = "\uEB9F" } };
        if (library is not { } lib) return menu;
        if (books.Count == 1) menu.Items.Add(Item("Edit Cover…", "\uE7A8", () => _ = EditCoverAsync(book)));
        if (books.Any(b => b.Record?.Cover is { IsDefault: false }))
            menu.Items.Add(Item("Use Default Cover", "\uE7A7", () => Each(books.Where(b => b.Record?.Cover is { IsDefault: false }).ToList(), b =>
            {
                lib.ResetCover(b);
                covers?.Invalidate(b.BookId);
            })));
        menu.Items.Add(Item(books.Count == 1 ? "Regenerate Cover" : "Regenerate Covers", "\uE72C", () => _ = RegenerateCoversAsync(books)));
        return menu;
    }

    async Task RegenerateCoversAsync(List<LibraryBook> books)
    {
        if (library is not { } lib) return;
        // An edited cover is lost: ask first, as the iPad does.
        if (books.Any(b => b.Record?.Cover is { IsDefault: false }))
        {
            var text = new TextBlock { Text = "Edited covers go back to the first page, on all your devices.", TextWrapping = TextWrapping.Wrap };
            if (await Dialog(books.Count == 1 ? "Regenerate Cover?" : $"Regenerate {books.Count} Covers?", text, "Regenerate").ShowAsync() != ContentDialogResult.Primary) return;
        }
        foreach (var book in books)
        {
            try
            {
                lib.RegenerateCover(book);
                covers?.Invalidate(book.BookId);
            }
            catch (IOException e) { Log.Error("Regenerating a cover", e); }
        }
    }

    async Task EditCoverAsync(LibraryBook book)
    {
        if (library is not { } lib) return;
        BookSource source;
        try
        {
            await lib.EnsureDownloadedAsync(book);
            source = await Task.Run(() => BookSource.Open(book.File));
        }
        catch (Exception e)
        {
            Log.Error("Opening a book for its cover", e);
            ShowNotice($"Couldn't open {book.Title}: {e.Message}");
            return;
        }
        using var openBook = source;

        var edit = book.Record?.Cover;
        var page = Math.Clamp(edit?.Page ?? 0, 0, Math.Max(0, source.PageCount - 1));
        var rotation = ((edit?.Rotation ?? 0) % 360 + 360) % 360;
        var crop = edit?.Crop is { Length: 4 } c ? (double[])c.Clone() : [0, 0, 1, 1];

        // The page box fits the window, so the page row, tools and buttons below it always show.
        // Most of the window, so a wide page (a cover with its spine and back) is big enough to crop.
        const double handle = 14, minSize = 0.05, loupeSize = 180, magnification = 3;
        var boxH = Math.Round(Math.Max(240, root.ActualHeight - 360));
        var boxW = Math.Round(Math.Clamp(root.ActualWidth - 220, 360, 1800));
        var canvas = new Canvas { Width = boxW, Height = boxH, Background = Look.Brush(Colors.Transparent) };
        var image = new Image { Stretch = Stretch.Fill };
        canvas.Children.Add(image);
        var shades = Enumerable.Range(0, 4).Select(_ => new Rectangle { Fill = Look.Brush(Color.FromArgb(0x99, 0, 0, 0)), IsHitTestVisible = false }).ToList();
        foreach (var shade in shades) canvas.Children.Add(shade);
        var frame = new Rectangle { Stroke = Look.Brush(Colors.White), StrokeThickness = 2, IsHitTestVisible = false };
        canvas.Children.Add(frame);
        var knobs = Enumerable.Range(0, 4).Select(_ => new Ellipse
        {
            Width = handle, Height = handle, Fill = Look.Brush(Colors.White),
            Stroke = Look.Brush(Color.FromArgb(0x80, 0, 0, 0)), StrokeThickness = 1, IsHitTestVisible = false,
        }).ToList();
        foreach (var knob in knobs) canvas.Children.Add(knob);

        // The page on screen: where it is and how big, inside the box.
        double left = 0, top = 0, width = boxW, height = boxH;

        // Proportions, as on the iPad: Free, Comic 2:3, Manga B6 or the page's own. When locked,
        // a corner drag keeps them and the opposite corner stays put.
        var proportions = "free";
        // Crop height per crop width, both as fractions of the page, or null when free.
        double? LockedRatio()
        {
            if (width <= 0 || height <= 0) return null;
            double pixelAspect = proportions switch
            {
                "comic" => 2.0 / 3.0,
                "manga" => 128.0 / 182.0,
                "original" => width / height,
                _ => 0,
            };
            return pixelAspect <= 0 ? null : width / (pixelAspect * height);
        }

        // The loupe (as on the iPad): while a corner is dragged, the page around that corner at 3×,
        // with what falls outside the crop grayed out as in the editor, placed above the pointer so
        // the pointer does not hide it.
        var loupeOn = true;
        var loupeImage = new Image { Stretch = Stretch.Fill };
        var loupeShades = Enumerable.Range(0, 4).Select(_ => new Rectangle { Fill = Look.Brush(Color.FromArgb(0x99, 0, 0, 0)) }).ToList();
        var loupeFrame = new Rectangle { Stroke = Look.Brush(Colors.White), StrokeThickness = 1.5 };
        var loupeCanvas = new Canvas
        {
            Width = loupeSize, Height = loupeSize, Background = Look.Brush(Colors.Black),
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, loupeSize, loupeSize) },
        };
        loupeCanvas.Children.Add(loupeImage);
        foreach (var shade in loupeShades) loupeCanvas.Children.Add(shade);
        loupeCanvas.Children.Add(loupeFrame);
        var loupe = new Border
        {
            Width = loupeSize + 6, Height = loupeSize + 6, CornerRadius = new CornerRadius(14),
            BorderBrush = Look.Brush(Colors.White), BorderThickness = new Thickness(3),
            Child = loupeCanvas, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        canvas.Children.Add(loupe);

        void ShowLoupe(Point at)
        {
            if (!loupeOn || image.Source is null) { loupe.Visibility = Visibility.Collapsed; return; }
            loupeImage.Source = image.Source;
            // The page at 3×, with the point under the pointer in the middle.
            double w3 = width * magnification, h3 = height * magnification;
            var ox = loupeSize / 2 - (at.X - left) * magnification;
            var oy = loupeSize / 2 - (at.Y - top) * magnification;
            void Put(FrameworkElement e, double ex, double ey, double ew, double eh)
            {
                Canvas.SetLeft(e, ex); Canvas.SetTop(e, ey);
                e.Width = Math.Max(0, ew); e.Height = Math.Max(0, eh);
            }
            Put(loupeImage, ox, oy, w3, h3);
            var cx = ox + crop[0] * w3;
            var cy = oy + crop[1] * h3;
            var cw = crop[2] * w3;
            var ch = crop[3] * h3;
            Put(loupeShades[0], ox, oy, w3, cy - oy);
            Put(loupeShades[1], ox, cy + ch, w3, oy + h3 - cy - ch);
            Put(loupeShades[2], ox, cy, cx - ox, ch);
            Put(loupeShades[3], cx + cw, cy, ox + w3 - cx - cw, ch);
            Put(loupeFrame, cx, cy, cw, ch);
            var size = loupeSize + 6;
            var x = Math.Clamp(at.X - size / 2, 0, boxW - size);
            var y = at.Y - size * 1.3 >= 0 ? at.Y - size * 1.3 : at.Y + size * 0.3;
            Canvas.SetLeft(loupe, x);
            Canvas.SetTop(loupe, Math.Clamp(y, 0, boxH - size));
            loupe.Visibility = Visibility.Visible;
        }

        void Place()
        {
            var x = left + crop[0] * width;
            var y = top + crop[1] * height;
            var w = crop[2] * width;
            var h = crop[3] * height;
            void Put(FrameworkElement e, double ex, double ey, double ew, double eh)
            {
                Canvas.SetLeft(e, ex); Canvas.SetTop(e, ey);
                e.Width = Math.Max(0, ew); e.Height = Math.Max(0, eh);
            }
            Put(shades[0], left, top, width, y - top);
            Put(shades[1], left, y + h, width, top + height - y - h);
            Put(shades[2], left, y, x - left, h);
            Put(shades[3], x + w, y, left + width - x - w, h);
            Put(frame, x, y, w, h);
            var corners = new[] { (x, y), (x + w, y), (x, y + h), (x + w, y + h) };
            for (var i = 0; i < 4; i++)
            {
                Canvas.SetLeft(knobs[i], corners[i].Item1 - handle / 2);
                Canvas.SetTop(knobs[i], corners[i].Item2 - handle / 2);
            }
        }

        // Makes the crop as large as the locked proportions allow, around its current centre.
        void ApplyProportions()
        {
            if (LockedRatio() is not { } ratio) return;
            double w = 1, h = ratio;
            if (h > 1) { h = 1; w = 1 / ratio; }
            var cx = crop[0] + crop[2] / 2;
            var cy = crop[1] + crop[3] / 2;
            crop = [Math.Clamp(cx - w / 2, 0, 1 - w), Math.Clamp(cy - h / 2, 0, 1 - h), w, h];
            Place();
        }

        var pageLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
        var loading = 0;
        async Task LoadPage(bool keepCrop = false)
        {
            var ticket = ++loading;
            pageLabel.Text = $"Page {page + 1} of {source.PageCount}";
            var bytes = await source.PageAsync(page);
            if (bytes is null || ticket != loading) return;
            // The page turned, as it will be cropped (a fraction of the turned page).
            var turned = await CoverCache.ScaleAsync(bytes, new CoverEdit { Rotation = rotation }, (int)Math.Max(1000, boxH * 2));
            if (ticket != loading) return;
            var bitmap = new BitmapImage();
            using (var stream = new InMemoryRandomAccessStream())
            {
                await stream.WriteAsync(turned.AsBuffer());
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
            }
            if (ticket != loading) return;
            var aspect = bitmap.PixelWidth / (double)Math.Max(1, bitmap.PixelHeight);
            (width, height) = aspect > boxW / boxH ? (boxW, boxW / aspect) : (boxH * aspect, boxH);
            left = (boxW - width) / 2;
            top = (boxH - height) / 2;
            image.Source = bitmap;
            image.Width = width;
            image.Height = height;
            Canvas.SetLeft(image, left);
            Canvas.SetTop(image, top);
            Place();
            if (!keepCrop) ApplyProportions();
        }

        // Drag a corner to resize the crop, or inside it to move it.
        int? corner = null;
        Point? grabbed = null;
        double[] startCrop = crop;
        canvas.PointerPressed += (_, e) =>
        {
            var at = e.GetCurrentPoint(canvas).Position;
            var x = left + crop[0] * width;
            var y = top + crop[1] * height;
            var w = crop[2] * width;
            var h = crop[3] * height;
            var corners = new[] { (x, y), (x + w, y), (x, y + h), (x + w, y + h) };
            corner = null;
            for (var i = 0; i < 4; i++)
                if (Math.Abs(at.X - corners[i].Item1) <= handle && Math.Abs(at.Y - corners[i].Item2) <= handle) corner = i;
            if (corner is null && !(at.X >= x && at.X <= x + w && at.Y >= y && at.Y <= y + h)) return;
            grabbed = at;
            startCrop = (double[])crop.Clone();
            canvas.CapturePointer(e.Pointer);
            e.Handled = true;
        };
        canvas.PointerMoved += (_, e) =>
        {
            if (grabbed is not { } from) return;
            var at = e.GetCurrentPoint(canvas).Position;
            var dx = (at.X - from.X) / width;
            var dy = (at.Y - from.Y) / height;
            double x0 = startCrop[0], y0 = startCrop[1], x1 = startCrop[0] + startCrop[2], y1 = startCrop[1] + startCrop[3];
            switch (corner)
            {
                case null:
                    var mx = Math.Clamp(dx, -x0, 1 - x1);
                    var my = Math.Clamp(dy, -y0, 1 - y1);
                    x0 += mx; x1 += mx; y0 += my; y1 += my;
                    break;
                case { } locked when LockedRatio() is { } ratio:
                {
                    // The opposite corner stays put; the width follows the pointer, the height the ratio.
                    var left0 = locked is 0 or 2;
                    var top0 = locked is 0 or 1;
                    var ax = left0 ? x1 : x0;
                    var ay = top0 ? y1 : y0;
                    var roomX = left0 ? ax : 1 - ax;
                    var roomY = top0 ? ay : 1 - ay;
                    var fx = (left0 ? x0 : x1) + dx;
                    var w = Math.Min(Math.Max(Math.Abs(fx - ax), minSize), roomX);
                    var h = w * ratio;
                    if (h > roomY) { h = roomY; w = h / ratio; }
                    x0 = left0 ? ax - w : ax; x1 = x0 + w;
                    y0 = top0 ? ay - h : ay; y1 = y0 + h;
                    break;
                }
                case 0: x0 = Math.Clamp(x0 + dx, 0, x1 - minSize); y0 = Math.Clamp(y0 + dy, 0, y1 - minSize); break;
                case 1: x1 = Math.Clamp(x1 + dx, x0 + minSize, 1); y0 = Math.Clamp(y0 + dy, 0, y1 - minSize); break;
                case 2: x0 = Math.Clamp(x0 + dx, 0, x1 - minSize); y1 = Math.Clamp(y1 + dy, y0 + minSize, 1); break;
                default: x1 = Math.Clamp(x1 + dx, x0 + minSize, 1); y1 = Math.Clamp(y1 + dy, y0 + minSize, 1); break;
            }
            crop = [x0, y0, x1 - x0, y1 - y0];
            Place();
            if (corner is { } c)
            {
                // The corner's own point, so the cross sits on the crop's corner.
                var cx = left + (c is 0 or 2 ? x0 : x1) * width;
                var cy = top + (c is 0 or 1 ? y0 : y1) * height;
                ShowLoupe(new Point(cx, cy));
            }
        };
        canvas.PointerReleased += (_, e) =>
        {
            grabbed = null;
            loupe.Visibility = Visibility.Collapsed;
            canvas.ReleasePointerCapture(e.Pointer);
        };

        var slider = new Slider
        {
            Minimum = 1, Maximum = Math.Max(1, source.PageCount), Value = page + 1, StepFrequency = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsThumbToolTipEnabled = true,
        };
        var pageTimer = DispatcherQueue.CreateTimer();
        pageTimer.Interval = TimeSpan.FromMilliseconds(200);
        pageTimer.IsRepeating = false;
        pageTimer.Tick += (_, _) => _ = LoadPage();
        slider.ValueChanged += (_, e) =>
        {
            var chosen = (int)e.NewValue - 1;
            if (chosen == page) return;
            page = chosen;
            crop = [0, 0, 1, 1];
            pageLabel.Text = $"Page {page + 1} of {source.PageCount}";
            pageTimer.Stop();
            pageTimer.Start();
        };

        Button Small(string text, Action action)
        {
            var button = new Button { Content = text };
            button.Click += (_, _) => action();
            return button;
        }
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tools.Children.Add(Small("Rotate Left", () => { rotation = (rotation + 270) % 360; crop = [0, 0, 1, 1]; _ = LoadPage(); }));
        tools.Children.Add(Small("Rotate Right", () => { rotation = (rotation + 90) % 360; crop = [0, 0, 1, 1]; _ = LoadPage(); }));
        MonoChoiceBar<string>? proportionChoice = null;
        tools.Children.Add(Small("Whole Page", () =>
        {
            // The whole page is free proportions, as Reset is on the iPad.
            proportions = "free";
            proportionChoice?.SetSelection("free");
            crop = [0, 0, 1, 1];
            Place();
        }));
        var magnifier = new ToggleButton { Content = "Magnifier", IsChecked = loupeOn };
        ToolTipService.SetToolTip(magnifier, "Shows the page larger while you drag a corner");
        magnifier.Click += (_, _) => loupeOn = magnifier.IsChecked == true;
        tools.Children.Add(magnifier);

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new Border { Child = canvas, Background = Look.Brush(Color.FromArgb(0x18, 0x80, 0x80, 0x80)), CornerRadius = new CornerRadius(8) });
        var pageRow = new Grid { ColumnSpacing = 12 };
        pageRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageRow.ColumnDefinitions.Add(new ColumnDefinition());
        pageRow.Children.Add(pageLabel);
        Grid.SetColumn(slider, 1);
        pageRow.Children.Add(slider);
        panel.Children.Add(pageRow);
        proportionChoice = new MonoChoiceBar<string>(
            new[] { ("free", "Free"), ("comic", "Comic 2:3"), ("manga", "Manga B6"), ("original", "Original") },
            proportions,
            palette,
            chosen => { proportions = chosen; ApplyProportions(); });
        proportionChoice.Root.MaxWidth = 460;
        proportionChoice.Root.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(proportionChoice.Root);
        panel.Children.Add(tools);

        await LoadPage(keepCrop: true);
        var dialog = Dialog("Edit Cover", panel, "Save");
        dialog.Resources["ContentDialogMaxWidth"] = boxW + 80;
        dialog.Resources["ContentDialogMaxHeight"] = Math.Max(600.0, root.ActualHeight - 24);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var result = new CoverEdit { Page = page, Rotation = rotation, Crop = crop.Select(v => Math.Round(v, 4)).ToArray() };
        try
        {
            if (result.IsDefault)
            {
                lib.ResetCover(book);
            }
            else if (await source.PageAsync(page) is { } bytes)
            {
                var jpeg = await CoverCache.ScaleAsync(bytes, result, 1200);
                lib.SaveCoverEdit(book, result, jpeg);
            }
            covers?.Invalidate(book.BookId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Saving a cover", e);
        }
    }
}
