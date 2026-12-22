using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace KomaReader.App;

/// <summary>
/// The short fade of popovers and centered cards. WinUI skips its own popover animations (and its
/// implicit show and hide animations) while "Animation effects" is off in Windows, so these are
/// played by hand. Not for menus (MenuFlyout): holding one open to fade it out loses the click on
/// its item, so they stay as WinUI makes them.
/// </summary>
public static class Fade
{
    static readonly double Slowdown = double.TryParse(Environment.GetEnvironmentVariable("KOMAREADER_FADE_SLOWDOWN"), out var s) ? s : 1;
    static readonly TimeSpan InTime = TimeSpan.FromMilliseconds(250 * Slowdown);
    static readonly TimeSpan OutTime = TimeSpan.FromMilliseconds(200 * Slowdown);

    /// <summary>Elements waiting to start fading in.</summary>
    static readonly HashSet<UIElement> entering = [];

    /// <summary>Popovers kept open while they fade out.</summary>
    static readonly HashSet<Flyout> closing = [];

    /// <summary>Set by the popover style, to fade the popover in.</summary>
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(Fade), new PropertyMetadata(false, (d, e) =>
        {
            if (d is FrameworkElement presenter && e.NewValue is true) presenter.Loaded += (_, _) => PlayIn(presenter);
        }));

    /// <summary>
    /// Fades the element in once its first frames are drawn, nearly invisible. Started right away, the
    /// fade would be over before a full panel (or its frosted glass) first reaches the screen.
    /// </summary>
    static void PlayIn(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.Opacity = 0.01f;
        entering.Add(element);
        var frames = 0;
        void Tick(object? sender, object e)
        {
            if (++frames < 3) return;
            CompositionTarget.Rendering -= Tick;
            if (entering.Remove(element)) Play(element, 1, InTime);
        }
        CompositionTarget.Rendering += Tick;
    }

    static void PlayOut(UIElement element)
    {
        entering.Remove(element);
        Play(element, 0, OutTime);
    }

    /// <summary>Fades evenly from the element's opacity now. (The default easing does most of the fade in its first frames.)</summary>
    static void Play(UIElement element, float to, TimeSpan duration)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.Duration = duration;
        animation.InsertKeyFrame(1, to, compositor.CreateCubicBezierEasingFunction(new(0.37f, 0), new(0.63f, 1)));
        visual.StartAnimation("Opacity", animation);
    }

    static void After(UIElement element, Action action)
    {
        var timer = element.DispatcherQueue.CreateTimer();
        timer.Interval = OutTime + TimeSpan.FromMilliseconds(20);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => action();
        timer.Start();
    }

    // MARK: Popovers

    /// <summary>Makes the popover fade out when it closes. (Its presenter's style fades it in.)</summary>
    public static Flyout Fading(Flyout flyout)
    {
        flyout.AreOpenCloseAnimationsEnabled = false;
        flyout.Closing += (_, e) =>
        {
            // Closed again while fading out, such as by another popover opening: let it go at once.
            if (closing.Contains(flyout) || OpenPresenter(flyout) is not { } presenter) return;
            e.Cancel = true;
            closing.Add(flyout);
            presenter.IsHitTestVisible = false;
            PlayOut(presenter);
            After(presenter, () => { if (closing.Contains(flyout)) flyout.Hide(); });
        };
        flyout.Closed += (_, _) => closing.Remove(flyout);
        return flyout;
    }

    /// <summary>Closes the popover, unless it is already fading out.</summary>
    public static void Close(Flyout flyout)
    {
        if (!closing.Contains(flyout)) flyout.Hide();
    }

    /// <summary>The popover's panel on screen, if it is open.</summary>
    static FlyoutPresenter? OpenPresenter(Flyout flyout)
    {
        if (flyout.XamlRoot is not { } xamlRoot) return null;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is FlyoutPresenter panel && ReferenceEquals(panel.Content, flyout.Content)) return panel;
        }
        return null;
    }

    // MARK: Cards

    public static bool IsShown(UIElement card) => card.Visibility == Visibility.Visible && card.IsHitTestVisible;

    public static void Show(UIElement card)
    {
        if (IsShown(card)) return;
        card.IsHitTestVisible = true;
        card.Visibility = Visibility.Visible;
        PlayIn(card);
    }

    /// <summary>Fades the card out, then hides it, unless it was shown again meanwhile.</summary>
    public static void Hide(UIElement card, Action? hidden = null)
    {
        if (!IsShown(card)) return;
        card.IsHitTestVisible = false;
        PlayOut(card);
        After(card, () =>
        {
            if (card.IsHitTestVisible) return;
            card.Visibility = Visibility.Collapsed;
            hidden?.Invoke();
        });
    }
}
