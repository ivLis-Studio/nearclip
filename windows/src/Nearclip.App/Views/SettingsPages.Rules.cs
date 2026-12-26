using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>The sync settings of the devices with what each of them gets (DESIGN.md §9.12).</summary>
internal sealed partial class SettingsPages
{
    SettingsCard? _ownRule;

    /// <summary>What this PC gets.</summary>
    void AddOwnRule(StackPanel p)
    {
        var edit = new Button { Content = Loc.S("SyncSettings_Title") };
        edit.Click += async (_, _) =>
        {
            var panel = new StackPanel { Spacing = 8 };
            var editor = AddRule(panel, Model.DeviceId, Model.Platform);
            if (await SaveDialogAsync(SettingsItem.OwnRule.Title, panel)) Model.Node.SetRule(Model.DeviceId, editor.Rule);
        };
        _ownRule = Add(p, SettingsItem.OwnRule, edit);
    }

    void RefreshOwnRule()
    {
        if (_ownRule is not null) _ownRule.Description = Model.RuleText(Model.DeviceId, Model.Platform) ?? SettingsItem.OwnRule.Detail;
    }

    async Task EditSyncAsync(MemberRecord m)
    {
        var policy = Model.Node.PolicyFor(m.Id);
        var panel = new StackPanel { Spacing = 8 };
        // What waits while the two only have Bluetooth (DESIGN.md §11.12).
        if (Model.Route(m.Id) == PeerRoute.Nearby) panel.Children.Add(RuleEditor.Caption(Loc.S("NearbyWaits")));
        var send = RuleEditor.AddSwitch(panel, Loc.S("SyncPolicy_Send"), policy.Send);
        var receive = RuleEditor.AddSwitch(panel, Loc.S("SyncPolicy_Receive"), policy.Receive);
        // From before 1.7, only between this PC and that device. Who never used them does not need two ways to say the same.
        var (images, codes) = policy is { Images: true, Codes: true } ? default
            : (RuleEditor.AddSwitch(panel, Loc.S("SyncPolicy_Images"), policy.Images), RuleEditor.AddSwitch(panel, Loc.S("SyncPolicy_Codes"), policy.Codes));
        panel.Children.Add(new TextBlock
        {
            Text = Loc.F("RulesTitle", Model.DeviceNameOf(m.Id)), FontWeight = Loc.Strong, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
        });
        var editor = AddRule(panel, m.Id, m.Platform);
        if (!await SaveDialogAsync(m.Name, panel)) return;
        Model.Node.SetPolicy(m.Id, new SyncPolicy(send.IsOn, receive.IsOn, images?.IsOn ?? true, codes?.IsOn ?? true));
        Model.Node.SetRule(m.Id, editor.Rule);
    }

    static RuleEditor AddRule(StackPanel panel, string device, string platform)
    {
        var editor = new RuleEditor(Model.Rules.GetValueOrDefault(device), AppModel.IsComputer(platform));
        panel.Children.Add(RuleEditor.Caption(Loc.S("RulesInfo")));
        panel.Children.Add(editor.View);
        if (Model.DevicesWithoutRules is { } names)
            panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational, Message = Loc.F("RulesOldDevices", names) });
        return editor;
    }

    /// <summary>True: the user saves. The content scrolls when it is too high for the window.</summary>
    async Task<bool> SaveDialogAsync(string title, StackPanel content) => await SaveDialog(title, content).ShowAsync() == ContentDialogResult.Primary;

    ContentDialog SaveDialog(string title, StackPanel content)
    {
        var dialog = Dialog(title, "", Loc.S("Save"));
        dialog.Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) };
        dialog.DefaultButton = ContentDialogButton.Primary;
        return dialog;
    }
}
