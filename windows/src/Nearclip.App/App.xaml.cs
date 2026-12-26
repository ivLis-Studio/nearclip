using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        // A tray app: keep running with no visible window until the user quits.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            Log.Write("unhandled: " + e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Menus take the language of the window that they belong to. Tooltips only take its colors.
        Resources[typeof(ToolTip)] = new Style(typeof(ToolTip)) { BasedOn = (Style)Resources["DefaultToolTipStyle"], Setters = { new Setter(FrameworkElement.LanguageProperty, Loc.FontLanguage) } };
        AppHost host;
        try { host = new AppHost(DispatcherQueue.GetForCurrentThread(), Program.Settings, Program.DataDirectory); }
        catch (Exception e)
        {
            // Another program keeps a file open, or the key cannot be unlocked. Without a window, this process would only be in the way
            // of the next start.
            Log.Write("could not start: " + e);
            Environment.Exit(1);
            return;
        }
        host.Start(Program.Args);
    }
}
