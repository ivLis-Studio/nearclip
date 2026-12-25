using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>The backup group in the History settings (DESIGN.md §9.11).</summary>
internal sealed partial class SettingsPages
{
    void AddBackup(StackPanel page)
    {
        var create = new Button { Content = Loc.S("BackupCreate") };
        create.Click += (_, _) => _ = BackupDialog.BackUpAsync(_window);
        var restore = new Button { Content = Loc.S("BackupRestore") };
        restore.Click += (_, _) => _ = BackupDialog.RestoreAsync(_window);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(create);
        buttons.Children.Add(restore);
        page.Children.Add(Section(Loc.S("BackupTitle")));
        page.Children.Add(Card("\uE777", Loc.S("BackupFile"), Loc.S("BackupInfo"), buttons));
    }
}
