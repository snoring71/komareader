using System.Runtime.InteropServices.WindowsRuntime;
using KomaReader.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace KomaReader.App;

/// <summary>
/// Crop Pages, as the iPad's PageCropView: trims the margins of every page in the book. Shows a
/// left page and a right page side by side (or the two halves of an image that holds both), each
/// with its own crop frame to drag; Mirror keeps the two crops flipped copies of each other, so
/// outer and inner margins match. Detect Margins finds the plain margins; No Crop clears them.
/// </summary>
public sealed partial class ReaderWindow
{
    readonly Grid cropEditor = new() { Visibility = Visibility.Collapsed, Background = Look.Brush(Colors.Black), RequestedTheme = ElementTheme.Dark };
    readonly Grid cropCanvases = new() { ColumnSpacing = 24 };
    readonly TextBlock cropCaption = new()
    {
        FontSize = 12.5,
        FontFamily = Look.Font,
        Foreground = Look.Brush(Color.FromArgb(255, 0x98, 0x98, 0x9F)),
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        MaxWidth = 720,
    };
    MonoChoiceBar<string>? cropLinkBar;

    string cropLink = "mirrored";
    double[] cropLeft = [0, 0, 1, 1], cropRight = [0, 0, 1, 1];
    CropCanvas? leftCanvas, rightCanvas;
    (byte[] Pixels, int Width, int Height)? cropLeftImage, cropRightImage;
    bool cropSameImage;

    void BuildCropEditor()
    {
        var dark = new Palette(ThemeMode.Dark);
        cropEditor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cropEditor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cropEditor.RowDefinitions.Add(new RowDefinition());
        cropEditor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cropEditor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cropEditor.Padding = new Thickness(20, 14, 20, 18);
        cropEditor.RowSpacing = 14;

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(DarkButton("Cancel", primary: false, CloseCropEditor));
        var title = new TextBlock
        {
            Text = "Crop Pages",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            FontFamily = Look.Font,
            Foreground = Look.Brush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 1);
        top.Children.Add(title);
        var save = DarkButton("Save", primary: true, SaveCropEditor);
        Grid.SetColumn(save, 2);
        top.Children.Add(save);
        cropEditor.Children.Add(top);

        cropLinkBar = new MonoChoiceBar<string>(
            [("mirrored", "Mirror"), ("same", "Same on Both"), ("separate", "Separate")], cropLink, dark, link =>
            {
                cropLink = link;
                Follow(cropLeft, left: true);
                UpdateCropCaption();
            });
        cropLinkBar.Root.MaxWidth = 520;
        cropLinkBar.Root.HorizontalAlignment = HorizontalAlignment.Center;
        cropLinkBar.Root.Width = 520;
        Grid.SetRow(cropLinkBar.Root, 1);
        cropEditor.Children.Add(cropLinkBar.Root);

        cropCanvases.ColumnDefinitions.Add(new ColumnDefinition());
        cropCanvases.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(cropCanvases, 2);
        cropEditor.Children.Add(cropCanvases);

        Grid.SetRow(cropCaption, 3);
        cropEditor.Children.Add(cropCaption);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(DarkButton("Detect Margins", primary: false, DetectMargins));
        buttons.Children.Add(DarkButton("No Crop", primary: false, () =>
        {
            cropLeft = [0, 0, 1, 1];
            cropRight = [0, 0, 1, 1];
            leftCanvas?.SetRect(cropLeft);
            rightCanvas?.SetRect(cropRight);
        }));
        Grid.SetRow(buttons, 4);
        cropEditor.Children.Add(buttons);
        root.Children.Add(cropEditor);
    }

    static Button DarkButton(string text, bool primary, Action click)
    {
        var button = new Button
        {
            Style = Look.PlainButtonStyle,
            Content = new TextBlock
            {
                Text = text,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = Look.Font,
                Foreground = Look.Brush(primary ? Colors.Black : Colors.White),
            },
            Height = 34,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(17),
            Background = Look.Brush(primary ? Colors.White : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => click();
        return button;
    }

    async void ShowCropEditor()
    {
        if (source is null) return;
        SetChrome(false);
        HideEnd();
        var crop = Crop;
        cropLink = crop?.Link is "same" or "separate" ? crop.Link : "mirrored";
        cropLeft = Valid(crop?.Left);
        cropRight = Valid(crop?.Right);
        cropLinkBar?.SetSelection(cropLink);
        cropCanvases.Children.Clear();
        leftCanvas = rightCanvas = null;
        cropLeftImage = cropRightImage = null;
        UpdateCropCaption();
        cropEditor.Visibility = Visibility.Visible;
        root.Focus(FocusState.Programmatic);
        await LoadCropPreviewAsync();
        if (cropEditor.Visibility != Visibility.Visible) return;
        UpdateCropCaption();

        leftCanvas = new CropCanvas("Left Page", cropLeftImage, hugRight: true, rect => Follow(rect, left: true));
        rightCanvas = new CropCanvas("Right Page", cropRightImage, hugRight: false, rect => Follow(rect, left: false));
        leftCanvas.SetRect(cropLeft);
        rightCanvas.SetRect(cropRight);
        cropCanvases.ColumnSpacing = cropSameImage ? 0 : 24;
        cropCanvases.Children.Add(leftCanvas.Root);
        Grid.SetColumn(rightCanvas.Root, 1);
        cropCanvases.Children.Add(rightCanvas.Root);
    }

    static double[] Valid(double[]? rect) => rect is { Length: 4 } ? (double[])rect.Clone() : [0, 0, 1, 1];

    void UpdateCropCaption()
    {
        var what = cropSameImage
            ? "This image holds two pages, so each half has its own crop. Split Double Pages splits it after cropping."
            : "Left pages and right pages each have their own crop, as they sit in a two-page spread.";
        var how = cropLink switch
        {
            "same" => "Both sides use the same crop.",
            "separate" => "Each side is cropped on its own.",
            _ => "Mirror flips one side's crop onto the other, so the outer margins match.",
        };
        cropCaption.Text = $"{what} {how} The crop applies to every page in the book. Drag an edge or a corner to trim, or the middle to move the frame.";
    }

    /// <summary>The pages to crop on: the two halves of a double page on screen, else the nearest pair of single pages, else this page on its side.</summary>
    async Task LoadCropPreviewAsync()
    {
        if (source is null) return;
        var page = CurrentPage;
        cropSameImage = false;
        if (IsWide(page) && await DecodePixelsAsync(page, 1800) is { } wide)
        {
            cropSameImage = true;
            cropLeftImage = Half(wide, left: true);
            cropRightImage = Half(wide, left: false);
            return;
        }
        var pages = SpreadLayout.DisplayPages(source.PageCount, rightToLeft, _ => false).Where(p => !hidden.Contains(p.Page)).ToList();
        var pairs = SpreadLayout.Spreads(pages, true, IsWide, joined, alone);
        var here = Math.Max(0, pairs.FindIndex(s => s.Any(d => d.Page == page)));
        var order = Enumerable.Range(0, pairs.Count)
            .OrderBy(i => Math.Abs(i - here)).ThenByDescending(i => i);
        foreach (var index in order)
        {
            var pair = pairs[index];
            if (pair.Count != 2 || pair[0].Page == pair[1].Page) continue;
            var leftPage = rightToLeft ? pair[1].Page : pair[0].Page;
            var rightPage = rightToLeft ? pair[0].Page : pair[1].Page;
            cropLeftImage = await DecodePixelsAsync(leftPage, 1800);
            cropRightImage = await DecodePixelsAsync(rightPage, 1800);
            return;
        }
        // No pairs (a book of one page, say): show this page on its side.
        var image = await DecodePixelsAsync(page, 1800);
        var side = page < sides.Length ? sides[page] : PageSide.Right;
        if (side == PageSide.Left) cropLeftImage = image;
        else cropRightImage = image;
    }

    static (byte[] Pixels, int Width, int Height) Half((byte[] Pixels, int Width, int Height) image, bool left)
    {
        var half = image.Width / 2;
        var width = left ? half : image.Width - half;
        var pixels = new byte[width * image.Height * 4];
        for (var y = 0; y < image.Height; y++)
            System.Buffer.BlockCopy(image.Pixels, (y * image.Width + (left ? 0 : half)) * 4, pixels, y * width * 4, width * 4);
        return (pixels, width, image.Height);
    }

    /// <summary>A page as it is in the book (no crop or adjustments), at most <paramref name="longest"/> pixels on its long side.</summary>
    async Task<(byte[] Pixels, int Width, int Height)?> DecodePixelsAsync(int page, int longest)
    {
        if (source is null || await source.PageAsync(page) is not { } bytes) return null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            int w = (int)decoder.OrientedPixelWidth, h = (int)decoder.OrientedPixelHeight;
            var shrink = Math.Min(1, (double)longest / Math.Max(1, Math.Max(w, h)));
            var transform = new BitmapTransform { InterpolationMode = BitmapInterpolationMode.Fant };
            if (shrink < 1)
            {
                var swapped = decoder.OrientedPixelWidth != decoder.PixelWidth;
                transform.ScaledWidth = (uint)Math.Max(1, Math.Round((swapped ? h : w) * shrink));
                transform.ScaledHeight = (uint)Math.Max(1, Math.Round((swapped ? w : h) * shrink));
                w = (int)Math.Max(1, Math.Round(w * shrink));
                h = (int)Math.Max(1, Math.Round(h * shrink));
            }
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            var pixels = data.DetachPixelData();
            return pixels.Length >= w * h * 4 ? (pixels, w, h) : null;
        }
        catch (Exception e)
        {
            Log.Error($"Decoding page {page + 1} for cropping", e);
            return null;
        }
    }

    /// <summary>Sets one side's crop and, unless the sides are separate, the other side's to match.</summary>
    void Follow(double[] rect, bool left)
    {
        var other = cropLink switch
        {
            "mirrored" => PageCrop.Mirror(rect),
            "same" => (double[])rect.Clone(),
            _ => left ? cropRight : cropLeft,
        };
        if (left) { cropLeft = rect; cropRight = other; }
        else { cropRight = rect; cropLeft = other; }
        leftCanvas?.SetRect(cropLeft);
        rightCanvas?.SetRect(cropRight);
    }

    /// <summary>Finds the plain margins on each page shown. Linked sides keep whatever either page needs, so no art is trimmed from the other.</summary>
    void DetectMargins()
    {
        double[]? foundLeft = cropLeftImage is { } l ? PageFilter.ContentBounds(l.Pixels, l.Width, l.Height) : null;
        double[]? foundRight = cropRightImage is { } r ? PageFilter.ContentBounds(r.Pixels, r.Width, r.Height) : null;
        static double[] Union(double[] a, double[] b)
        {
            var minX = Math.Min(a[0], b[0]);
            var minY = Math.Min(a[1], b[1]);
            var maxX = Math.Max(a[0] + a[2], b[0] + b[2]);
            var maxY = Math.Max(a[1] + a[3], b[1] + b[3]);
            return [minX, minY, maxX - minX, maxY - minY];
        }
        switch (cropLink)
        {
            case "separate":
                if (foundLeft is not null) cropLeft = foundLeft;
                if (foundRight is not null) cropRight = foundRight;
                leftCanvas?.SetRect(cropLeft);
                rightCanvas?.SetRect(cropRight);
                break;
            case "mirrored":
            {
                var candidates = new[] { foundLeft, foundRight is null ? null : PageCrop.Mirror(foundRight) }.OfType<double[]>().ToList();
                if (candidates.Count > 0) Follow(candidates.Aggregate(Union), left: true);
                break;
            }
            default:
            {
                var candidates = new[] { foundLeft, foundRight }.OfType<double[]>().ToList();
                if (candidates.Count > 0) Follow(candidates.Aggregate(Union), left: true);
                break;
            }
        }
    }

    /// <summary>The crop as stored: fractions rounded to 4 places, so an untouched edge reads as exactly 0 or 1.</summary>
    static double[] Stored(double[] rect)
    {
        static double Round(double v) => Math.Round(v * 10_000) / 10_000;
        var x = Math.Max(0, Round(rect[0]));
        var y = Math.Max(0, Round(rect[1]));
        return [x, y, Math.Min(1 - x, Round(rect[2])), Math.Min(1 - y, Round(rect[3]))];
    }

    void SaveCropEditor()
    {
        var crop = new PageCrop { Left = Stored(cropLeft), Right = Stored(cropRight), Link = cropLink };
        CloseCropEditor();
        SetOption(o => o.Crop = crop.IsNone ? null : crop);
        Announce(crop.IsNone ? "Crop Removed" : "Crop Saved");
    }

    void CloseCropEditor()
    {
        cropEditor.Visibility = Visibility.Collapsed;
        cropCanvases.Children.Clear();
        leftCanvas = rightCanvas = null;
        cropLeftImage = cropRightImage = null;
        root.Focus(FocusState.Programmatic);
    }

    /// <summary>One page with a crop frame: drag an edge or corner to resize it, or the middle to move it.</summary>
    sealed class CropCanvas
    {
        const double MinimumSize = 0.2;
        public Grid Root { get; }
        readonly Canvas canvas = new();
        readonly Image image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
        readonly Microsoft.UI.Xaml.Shapes.Path shade = new() { Fill = Look.Brush(Color.FromArgb(0x99, 0, 0, 0)), IsHitTestVisible = false };
        readonly Rectangle frame = new() { Stroke = Look.Brush(Colors.White), StrokeThickness = 2, Fill = Look.Brush(Colors.Transparent) };
        readonly List<(int X, int Y, Border Handle)> handles = [];
        readonly int imageWidth, imageHeight;
        readonly bool hugRight;
        readonly Action<double[]> changed;
        double[] rect = [0, 0, 1, 1];
        Rect display;
        (int X, int Y)? dragging;
        Point dragStart;
        double[] startRect = [0, 0, 1, 1];

        public CropCanvas(string title, (byte[] Pixels, int Width, int Height)? page, bool hugRight, Action<double[]> changed)
        {
            this.hugRight = hugRight;
            this.changed = changed;
            Root = new Grid { RowSpacing = 8 };
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition());
            Root.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontFamily = Look.Font,
                Foreground = Look.Brush(Color.FromArgb(255, 0x98, 0x98, 0x9F)),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            var host = new Grid();
            Grid.SetRow(host, 1);
            Root.Children.Add(host);
            if (page is not { } px)
            {
                host.Children.Add(new TextBlock
                {
                    Text = "No page on this side here",
                    FontSize = 12.5,
                    FontFamily = Look.Font,
                    Foreground = Look.Brush(Color.FromArgb(255, 0x63, 0x63, 0x66)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                return;
            }
            imageWidth = px.Width;
            imageHeight = px.Height;
            var bitmap = new WriteableBitmap(px.Width, px.Height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(px.Pixels, 0, px.Width * px.Height * 4);
            bitmap.Invalidate();
            image.Source = bitmap;
            canvas.Children.Add(image);
            canvas.Children.Add(shade);
            canvas.Children.Add(frame);
            foreach (var (hx, hy) in new[] { (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1) })
            {
                var corner = hx != 0 && hy != 0;
                var knob = new Rectangle
                {
                    Width = corner ? 18 : hx == 0 ? 34 : 8,
                    Height = corner ? 18 : hy == 0 ? 34 : 8,
                    RadiusX = 3,
                    RadiusY = 3,
                    Fill = Look.Brush(Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                // A larger, invisible target around each handle.
                var handle = new Border { Width = 40, Height = 40, Background = Look.Brush(Colors.Transparent), Child = knob };
                Hook(handle, (hx, hy));
                canvas.Children.Add(handle);
                handles.Add((hx, hy, handle));
            }
            Hook(frame, (0, 0));
            host.Children.Add(canvas);
            host.SizeChanged += (_, e) => { Lay(e.NewSize); };
        }

        public void SetRect(double[] value)
        {
            rect = (double[])value.Clone();
            Place();
        }

        void Lay(Size size)
        {
            if (imageWidth <= 0 || imageHeight <= 0 || size.Width <= 0 || size.Height <= 0) return;
            canvas.Width = size.Width;
            canvas.Height = size.Height;
            var scale = Math.Min(size.Width / imageWidth, size.Height / imageHeight);
            double w = imageWidth * scale, h = imageHeight * scale;
            // Each page hugs its half of the screen, so two halves of one image meet.
            var x = hugRight ? size.Width - w : 0;
            display = new Rect(x, (size.Height - h) / 2, w, h);
            image.Width = w;
            image.Height = h;
            Canvas.SetLeft(image, display.X);
            Canvas.SetTop(image, display.Y);
            Place();
        }

        Rect CropView => new(display.X + rect[0] * display.Width, display.Y + rect[1] * display.Height,
            Math.Max(0, rect[2] * display.Width), Math.Max(0, rect[3] * display.Height));

        void Place()
        {
            if (display.Width <= 0) return;
            var crop = CropView;
            var geometry = new GeometryGroup { FillRule = FillRule.EvenOdd };
            geometry.Children.Add(new RectangleGeometry { Rect = display });
            geometry.Children.Add(new RectangleGeometry { Rect = crop });
            shade.Data = geometry;
            frame.Width = crop.Width;
            frame.Height = crop.Height;
            Canvas.SetLeft(frame, crop.X);
            Canvas.SetTop(frame, crop.Y);
            foreach (var (hx, hy, handle) in handles)
            {
                Canvas.SetLeft(handle, crop.X + (hx + 1) / 2.0 * crop.Width - 20);
                Canvas.SetTop(handle, crop.Y + (hy + 1) / 2.0 * crop.Height - 20);
            }
        }

        void Hook(FrameworkElement target, (int X, int Y) handle)
        {
            target.PointerPressed += (_, e) =>
            {
                dragging = handle;
                dragStart = e.GetCurrentPoint(canvas).Position;
                startRect = (double[])rect.Clone();
                target.CapturePointer(e.Pointer);
                e.Handled = true;
            };
            target.PointerMoved += (_, e) =>
            {
                if (dragging is not { } d || d != handle) return;
                var at = e.GetCurrentPoint(canvas).Position;
                Drag(handle, (at.X - dragStart.X) / Math.Max(display.Width, 1), (at.Y - dragStart.Y) / Math.Max(display.Height, 1));
                e.Handled = true;
            };
            target.PointerReleased += (_, e) => { dragging = null; target.ReleasePointerCapture(e.Pointer); };
            target.PointerCaptureLost += (_, _) => dragging = null;
        }

        void Drag((int X, int Y) handle, double dx, double dy)
        {
            var s = startRect;
            double minX = s[0], maxX = s[0] + s[2], minY = s[1], maxY = s[1] + s[3];
            if (handle == (0, 0))
            {
                // The middle moves the whole frame.
                var x = Math.Clamp(s[0] + dx, 0, 1 - s[2]);
                var y = Math.Clamp(s[1] + dy, 0, 1 - s[3]);
                rect = [x, y, s[2], s[3]];
            }
            else
            {
                if (handle.X < 0) minX = Math.Min(Math.Max(0, s[0] + dx), maxX - MinimumSize);
                if (handle.X > 0) maxX = Math.Max(Math.Min(1, maxX + dx), minX + MinimumSize);
                if (handle.Y < 0) minY = Math.Min(Math.Max(0, s[1] + dy), maxY - MinimumSize);
                if (handle.Y > 0) maxY = Math.Max(Math.Min(1, maxY + dy), minY + MinimumSize);
                rect = [minX, minY, maxX - minX, maxY - minY];
            }
            Place();
            changed((double[])rect.Clone());
        }
    }
}
