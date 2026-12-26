using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Platform;
using Windows.Foundation;
using Windows.UI;

namespace Nearclip.App.Controls;

/// <summary>A backdrop that keeps its material while the window is not focused: toasts, prompts and the card of a list never take the focus from the app the user is working in, and the
/// history gives it back while it still shows.</summary>
/// <param name="isSeeThrough">Acrylic, so that what is behind the window shines through, blurred (DESIGN.md §11.13). Else Mica.</param>
internal sealed partial class ActiveBackdrop(bool isSeeThrough) : SystemBackdrop
{
    /// <summary>The tint for light and dark, and how much of the picture behind it stays. Over a white and over a black one every text has a contrast of 4.5:1: the usual ones and the
    /// accent color for text on the window itself, all others on rows and cards, which are more solid.</summary>
    static readonly (Color Tint, float Opacity, float Luminosity) Light = (ColorHelper.FromArgb(0xFF, 0xF3, 0xF3, 0xF3), 0.3f, 0.86f), Dark = (ColorHelper.FromArgb(0xFF, 0x20, 0x20, 0x20), 0.3f, 0.82f);

    ISystemBackdropControllerWithTargets? _controller;
    SystemBackdropConfiguration? _config;
    /// <summary>What a plain backdrop would use here. Windows keeps it up to date.</summary>
    SystemBackdropConfiguration? _default;
    FrameworkElement? _root;
    /// <summary>Whether anything shines through is up to Windows. The log says what it decided last.</summary>
    static SystemBackdropState? s_state;

    /// <summary>A new one like this for the window.</summary>
    public ActiveBackdrop Fresh() => new(isSeeThrough);

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        if (!(isSeeThrough ? DesktopAcrylicController.IsSupported() : MicaController.IsSupported())) return;
        _config = new SystemBackdropConfiguration { IsInputActive = true };
        _default = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        _root = xamlRoot.Content as FrameworkElement;
        // Acrylic turns into its fallback color by itself without transparency effects, in battery saver and in contrast themes, and back again.
        _controller = isSeeThrough ? new DesktopAcrylicController { Kind = DesktopAcrylicKind.Thin } : new MicaController { Kind = MicaKind.Base };
        FollowTheme();
        FollowContrast();
        if (_root is not null) _root.ActualThemeChanged += Root_ActualThemeChanged;
        _controller.SetSystemBackdropConfiguration(_config);
        _controller.AddSystemBackdropTarget(connectedTarget);
        if (_controller is not DesktopAcrylicController acrylic) return;
        acrylic.StateChanged += (_, _) => Note(acrylic.State);
        Note(acrylic.State);
    }

    static void Note(SystemBackdropState state)
    {
        if (state == s_state) return;
        s_state = state;
        Log.Write("see-through windows: " + state);
    }

    void Root_ActualThemeChanged(FrameworkElement sender, object args) => FollowTheme();

    void FollowTheme()
    {
        if (_config is null) return;
        _config.Theme = _root?.ActualTheme switch
        {
            ElementTheme.Dark => SystemBackdropTheme.Dark,
            ElementTheme.Light => SystemBackdropTheme.Light,
            _ => SystemBackdropTheme.Default,
        };
        if (_controller is not DesktopAcrylicController acrylic) return;
        var (tint, opacity, luminosity) = _root?.ActualTheme == ElementTheme.Dark ? Dark : Light;
        // Every change of a blurred picture would have to go over the network.
        if (Native.GetSystemMetrics(Native.SM_REMOTESESSION) != 0) opacity = luminosity = 1;
        (acrylic.TintColor, acrylic.FallbackColor, acrylic.TintOpacity, acrylic.LuminosityOpacity) = (tint, tint, opacity, luminosity);
    }

    /// <summary>Contrast themes have a background color of their own.</summary>
    void FollowContrast()
    {
        if (_config is null || _default is null) return;
        _config.IsHighContrast = _default.IsHighContrast;
        _config.HighContrastBackgroundColor = _default.HighContrastBackgroundColor;
    }

    /// <summary>Not passed on: the base method throws at the call that comes when a contrast theme is turned on or off.</summary>
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot) => FollowContrast();

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        if (_root is not null) _root.ActualThemeChanged -= Root_ActualThemeChanged;
        _controller?.RemoveSystemBackdropTarget(disconnectedTarget);
        (_controller as IDisposable)?.Dispose();
        _controller = null;
    }
}
