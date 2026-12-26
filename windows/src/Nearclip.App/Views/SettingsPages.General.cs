using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

/// <summary>Opening at sign-in, colors, the language, and the version with what is in it (DESIGN.md §12.2). A new version comes before all of that (§12.3).</summary>
internal sealed partial class SettingsPages
{
    UpdateCard? _update;
    TextBlock? _version;

    void AddGeneral(StackPanel p)
    {
        p.Children.Add(Gap());
        if (Updates.AreHere) p.Children.Add(_update = new UpdateCard { Margin = new Thickness(0, 0, 0, 14) });
        AddSwitch(p, SettingsItem.AtLogin, Startup.IsEnabled, on => Startup.Set(on));
        string[] themes = ["system", "light", "dark"];
        Add(p, SettingsItem.Theme, Choice(SettingsItem.Theme.Title, 220, new[] { "Gen_ThemeSystem", "Gen_ThemeLight", "Gen_ThemeDark" }.Select(Loc.S), Array.IndexOf(themes, S.Theme), chosen =>
        {
            S.Theme = themes[chosen];
            Model.SaveSettings();
            Host.ApplyTheme();
        }));
        AddLanguage(p);

        p.Children.Add(Section(SettingsItem.About.Title));
        p.Children.Add(Row(SettingsItem.About, VersionCard()));
        if (Updates.AreHere) AddSwitch(p, SettingsItem.UpdateAuto, S.UpdateAuto, Saved(on => S.UpdateAuto = on));
        p.Children.Add(Row(SettingsItem.Licenses, Licenses()));
        p.Children.Add(new TextBlock { Text = "© 2026 ivLis Studio · MIT License", FontSize = 12, Style = St("TextTertiary"), Margin = new Thickness(1, 14, 0, 0) });
        RefreshUpdate();
    }

    void AddLanguage(StackPanel p)
    {
        // Each language in its own name; the codes match Strings\<code>\Resources.resw.
        (string Code, string Name)[] languages =
        [
            ("en-US", "English"), ("ko-KR", "한국어"), ("ja-JP", "日本語"), ("zh-Hans", "简体中文"),
            ("zh-Hant", "繁體中文"), ("es-ES", "Español"), ("de-DE", "Deutsch"),
        ];
        var restart = new Button { Content = Loc.S("Gen_RestartNow") };
        restart.Click += (_, _) => Host.Restart("--show settings:general");
        var bar = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Informational, Message = Loc.S("Gen_RestartNeeded"), ActionButton = restart, Visibility = Visibility.Collapsed };
        var names = languages.Select(l => (object)new ComboBoxItem { Content = l.Name, Language = l.Code }).Prepend(Loc.S("Gen_LangSystem"));
        Add(p, SettingsItem.Language, Choice(SettingsItem.Language.Title, 220, names, Array.FindIndex(languages, l => l.Code == S.Language) + 1, chosen =>
        {
            S.Language = chosen > 0 ? languages[chosen - 1].Code : "";
            Model.SaveSettings();
            (bar.Visibility, bar.IsOpen) = (Visibility.Visible, true);
        }));
        p.Children.Add(bar);
    }

    /// <summary>What this is, and whether there is a newer version.</summary>
    Grid VersionCard()
    {
        var card = new Grid { ColumnSpacing = 18, Padding = new Thickness(18, 16, 16, 16), CornerRadius = new CornerRadius(4), Style = St("CardGrid") };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) card.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        card.Children.Add(new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/win-256.png")), Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = "Nearclip", FontSize = 16, FontWeight = Loc.Strong });
        text.Children.Add(new TextBlock { Text = Loc.S("Tagline"), TextWrapping = TextWrapping.Wrap, Style = St("TextSecondary") });
        _version = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Style = St("TextSecondary") };
        AutomationProperties.SetAutomationId(_version, "Version");
        text.Children.Add(_version);
        var facts = new WrapPanel { Spacing = 6, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (glyph, fact) in new[] { ("\uE8AB", "About_Direct"), ("\uE72E", "Onb_E2eTitle") })
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(0, 0, 12, 0) };
            label.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13, Style = St("IconIris") });
            label.Children.Add(new TextBlock { Text = Loc.S(fact), FontSize = 12 });
            facts.Children.Add(label);
        }
        text.Children.Add(facts);
        Grid.SetColumn(text, 1);
        card.Children.Add(text);
        if (!Updates.AreHere) return card;
        var look = new Button { Content = Loc.S("UpdateCheck"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(look, "UpdateCheck");
        look.Click += async (_, _) =>
        {
            await Host.Updates.LookAsync();
            if (!look.IsLoaded) return;
            // What it has found stands at the top of the page.
            if (Host.Updates.New is not null) _update?.StartBringIntoView();
            Narration.Say(_version, NewsDot.News ?? _version.Text);
        };
        Grid.SetColumn(look, 2);
        card.Children.Add(look);
        return card;
    }

    /// <summary>What there is to say about a new version now (DESIGN.md §12.3).</summary>
    public void RefreshUpdate()
    {
        _update?.Refresh();
        var news = Host.Updates.IsCurrent switch { true => "UpdateCurrent", false => "UpdateUnknown", null => null };
        if (_version is not null) _version.Text = Loc.F("About_Version", AppHost.AppVersion) + (news is null ? "" : " · " + Loc.S(news));
    }

    /// <summary>The work of others that is in Nearclip, in a list that opens.</summary>
    static Expander Licenses()
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, MinHeight = 62, Margin = new Thickness(2, 0, 0, 0) };
        header.Children.Add(new FontIcon { Glyph = SettingsItem.Licenses.Glyph, FontSize = 20 });
        header.Children.Add(new TextBlock { Text = SettingsItem.Licenses.Title, VerticalAlignment = VerticalAlignment.Center });
        var list = new StackPanel();
        foreach (var (name, license) in new[] { ("Windows App SDK / WinUI 3", "MIT"), (".NET", "MIT"), ("QRCoder", "MIT"),
                     ("ZXing.Net", "Apache-2.0"), ("Tailscale (tsnet)", "BSD-3-Clause"), ("wireguard-go", "MIT"), ("gVisor", "Apache-2.0"), ("Go, golang.org/x", "BSD-3-Clause") })
            list.Children.Add(Line(name, new TextBlock { Text = license, Style = St("TextSecondary") }));
        // Every module inside the embedded Tailscale node with its license text (copied next to Nearclip.exe).
        var notices = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.txt");
        if (File.Exists(notices))
        {
            var link = new HyperlinkButton { Content = Loc.S("About_LicenseTexts"), Margin = new Thickness(-12, 4, 0, 0) };
            link.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(notices) { UseShellExecute = true }); }
                catch (Exception e) { Log.Write("open notices failed: " + e.Message); }
            };
            list.Children.Add(link);
        }
        // What is in the list begins below the words of the header.
        var licenses = new Expander
        {
            Header = header, Content = list, Padding = new Thickness(56, 6, 16, 10), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(licenses, Loc.Plain(SettingsItem.Licenses.Title));
        AutomationProperties.SetAutomationId(licenses, "Licenses");
        return licenses;
    }
}
