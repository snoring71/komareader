using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace KomaReader.App;

/// <summary>
/// The short fade of everything that opens over a window: menus and their submenus, popovers,
/// and centered cards. WinUI skips its own menu animations (and its implicit show and hide
/// animations) while "Animation effects" is off in Windows, so these are played by hand.
/// </summary>
public static class Fade
{
    static readonly double Slowdown = double.TryParse(Environment.GetEnvironmentVariable("KOMAREADER_FADE_SLOWDOWN"), out var s) ? s : 1;
    static readonly TimeSpan InTime = TimeSpan.FromMilliseconds(150 * Slowdown);
    static readonly TimeSpan OutTime = TimeSpan.FromMilliseconds(120 * Slowdown);

    /// <summary>Flyouts kept open while they fade out.</summary>
    static readonly HashSet<FlyoutBase> closing = [];

    /// <summary>Set by the menu and popover styles, so submenus, which WinUI makes itself, fade in too.</summary>
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(Fade), new PropertyMetadata(false, (d, e) =>
        {
            if (d is FrameworkElement presenter && e.NewValue is true) presenter.Loaded += (_, _) => Play(presenter, 0, 1, InTime);
        }));

    static void Play(UIElement element, float from, float to, TimeSpan duration)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.Duration = duration;
        animation.InsertKeyFrame(0, from);
        animation.InsertKeyFrame(1, to);
        visual.StartAnimation("Opacity", animation);
    }

    static void After(UIElement element, Action action)
    {
        var timer = element.DispatcherQueue.CreateTimer();
        timer.Interval = OutTime;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => action();
        timer.Start();
    }

    // MARK: Menus and popovers

    /// <summary>
    /// The app-wide menu style: WinUI's, with the fade. WinUI's frosted backdrop sits behind the menu
    /// and can't fade with it, so the menu paints the same frosting itself. That only blurs the
    /// menu's own window, so menus stay inside the window (<see cref="Menu"/>).
    /// </summary>
    public static void AddMenuStyle(ResourceDictionary resources)
    {
        var style = (Style)XamlReader.Load("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="MenuFlyoutPresenter">
              <Setter Property="SystemBackdrop" Value="{x:Null}" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"/>
              <Setter Property="Background" Value="{ThemeResource AcrylicInAppFillColorDefaultBrush}"/>
            </Style>
            """);
        style.BasedOn = (Style)resources["DefaultMenuFlyoutPresenterStyle"];
        style.Setters.Add(new Setter(IsOnProperty, true));
        resources[typeof(MenuFlyoutPresenter)] = style;
    }

    public static MenuFlyout Menu() => Fading(new MenuFlyout { ShouldConstrainToRootBounds = true });

    /// <summary>Makes the flyout fade out when it closes. (Its presenter's style fades it in.)</summary>
    public static T Fading<T>(T flyout) where T : FlyoutBase
    {
        flyout.AreOpenCloseAnimationsEnabled = false;
        flyout.Closing += (_, e) =>
        {
            // Closed again while fading out, such as by another menu opening: let it go at once.
            if (closing.Contains(flyout)) return;
            var presenters = OpenPresenters(flyout);
            if (presenters.Count == 0) return;
            e.Cancel = true;
            closing.Add(flyout);
            foreach (var presenter in presenters)
            {
                presenter.IsHitTestVisible = false;
                Play(presenter, 1, 0, OutTime);
            }
            After(presenters[0], () => { if (closing.Contains(flyout)) flyout.Hide(); });
        };
        flyout.Closed += (_, _) => closing.Remove(flyout);
        flyout.Opening += (_, _) => closing.Remove(flyout);
        flyout.Opened += (_, _) => { foreach (var presenter in OpenPresenters(flyout)) presenter.IsHitTestVisible = true; };
        return flyout;
    }

    /// <summary>Brings a flyout that is fading out back.</summary>
    public static void KeepOpen(FlyoutBase flyout)
    {
        if (!closing.Remove(flyout)) return;
        foreach (var presenter in OpenPresenters(flyout))
        {
            presenter.IsHitTestVisible = true;
            Play(presenter, 0, 1, InTime);
        }
    }

    /// <summary>What the flyout shows on screen: a popover's panel, or a menu with its open submenus.</summary>
    static List<Control> OpenPresenters(FlyoutBase flyout)
    {
        var found = new List<Control>();
        if (flyout.XamlRoot is not { } xamlRoot) return found;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (flyout is MenuFlyout && popup.Child is MenuFlyoutPresenter menu) found.Add(menu);
            else if (flyout is Flyout { Content: { } content } && popup.Child is FlyoutPresenter panel && ReferenceEquals(panel.Content, content)) found.Add(panel);
        }
        return found;
    }

    // MARK: Cards

    public static bool IsShown(UIElement card) => card.Visibility == Visibility.Visible && card.IsHitTestVisible;

    public static void Show(UIElement card)
    {
        if (IsShown(card)) return;
        card.IsHitTestVisible = true;
        card.Visibility = Visibility.Visible;
        Play(card, 0, 1, InTime);
    }

    /// <summary>Fades the card out, then hides it, unless it was shown again meanwhile.</summary>
    public static void Hide(UIElement card, Action? hidden = null)
    {
        if (!IsShown(card)) return;
        card.IsHitTestVisible = false;
        Play(card, 1, 0, OutTime);
        After(card, () =>
        {
            if (card.IsHitTestVisible) return;
            card.Visibility = Visibility.Collapsed;
            hidden?.Invoke();
        });
    }
}
