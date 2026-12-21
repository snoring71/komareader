using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;

namespace KomaReader.App;

/// <summary>
/// The short fade of everything that opens over a window: menus and their submenus, popovers,
/// and centered cards. WinUI's own menu animations are turned off in favor of this one, since
/// Windows skips them when its animation effects are off.
/// </summary>
public static class Fade
{
    static readonly double Slowdown = double.TryParse(Environment.GetEnvironmentVariable("KOMAREADER_FADE_SLOWDOWN"), out var s) ? s : 1;
    static readonly TimeSpan In = TimeSpan.FromMilliseconds(150 * Slowdown);
    static readonly TimeSpan Out = TimeSpan.FromMilliseconds(120 * Slowdown);

    /// <summary>Set by the menu and popover styles, so submenus, which WinUI makes itself, fade too.</summary>
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(Fade), new PropertyMetadata(false, (d, e) =>
        {
            if (d is UIElement element && e.NewValue is true) Attach(element);
        }));

    /// <summary>Fades the element in when it appears and out when it goes, by Visibility or with its popup.</summary>
    public static void Attach(UIElement element)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(element).Compositor;
        ElementCompositionPreview.SetImplicitShowAnimation(element, Animation(compositor, 0, 1, In));
        ElementCompositionPreview.SetImplicitHideAnimation(element, Animation(compositor, 1, 0, Out));
    }

    static ScalarKeyFrameAnimation Animation(Compositor compositor, float from, float to, TimeSpan duration)
    {
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.Target = "Opacity";
        animation.Duration = duration;
        animation.InsertKeyFrame(0, from);
        animation.InsertKeyFrame(1, to, compositor.CreateCubicBezierEasingFunction(new(0.33f, 0), new(0.67f, 1)));
        return animation;
    }

    /// <summary>Empties a hidden card once it has faded out, unless it was shown again meanwhile.</summary>
    public static void ClearWhenHidden(UIElement hidden, Border card)
    {
        var content = card.Child;
        var timer = card.DispatcherQueue.CreateTimer();
        timer.Interval = Out + TimeSpan.FromMilliseconds(50);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (hidden.Visibility == Visibility.Collapsed && card.Child == content) card.Child = null;
        };
        timer.Start();
    }

    /// <summary>The app-wide menu style: WinUI's, with the fade.</summary>
    public static void AddMenuStyle(ResourceDictionary resources)
    {
        var style = new Style(typeof(MenuFlyoutPresenter)) { BasedOn = (Style)resources["DefaultMenuFlyoutPresenterStyle"] };
        style.Setters.Add(new Setter(IsOnProperty, true));
        resources[typeof(MenuFlyoutPresenter)] = style;
    }

    public static MenuFlyout Menu() => new() { AreOpenCloseAnimationsEnabled = false };
}
