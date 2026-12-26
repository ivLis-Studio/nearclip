using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>Remote connection on the devices page (DESIGN.md §4.7): the switch, and under it its state with what to do next.</summary>
internal sealed partial class SettingsPages
{
    StackPanel? _remote;

    void AddRemote(StackPanel page)
    {
        _remote = new StackPanel { Spacing = 4 };
        AddSwitch(_remote, SettingsItem.Remote, S.RemoteEnabled, Model.SetRemoteEnabled);
        page.Children.Add(_remote);
        RefreshRemote();
    }

    void RefreshRemote()
    {
        if (_remote is null) return;
        if (_remote.Children.Count > 1) _remote.Children.RemoveAt(1);
        if (!S.RemoteEnabled) return;
        var st = Model.Tailnet;
        string title;
        var description = "";
        var tone = "IconSecondary";
        var busy = false;
        Button? action = null;
        var signOut = false;
        if (S.Paused)
        {
            // Pausing stops the remote connection with everything else; it starts again when syncing resumes.
            title = Loc.S("Remote_Paused");
            description = Loc.S("Remote_PausedHint");
        }
        else if (st.IsRunning)
        {
            title = st.Account is { Length: > 0 } acct ? Loc.F("Remote_OnAccount", acct) : Loc.S("Remote_On");
            description = (st.Ip is { } ip ? Loc.F("Remote_ThisDevice", ip) + "\n" : "") + Loc.S("Remote_Hint");
            tone = "IconOnline";
            signOut = true;
        }
        else if (st.State == "needsLogin")
        {
            title = Loc.S(Model.TailnetSigningIn ? "Remote_Waiting" : "Remote_NeedsLogin");
            tone = "IconWarning";
            busy = Model.TailnetSigningIn;
            action = new Button { Content = Loc.S("Remote_SignIn"), Style = St("AccentButtonStyle") };
            action.Click += async (_, _) => await Model.SignInToTailscaleAsync();
        }
        else if (st.State == "needsApproval")
        {
            title = Loc.S("Remote_NeedsApproval");
            tone = "IconWarning";
            signOut = true;
        }
        else if (st.State == "error")
        {
            title = Loc.F("Remote_Error", st.Error ?? "");
            tone = "IconError";
            action = new Button { Content = Loc.S("Remote_Retry") };
            action.Click += (_, _) => Model.RetryRemote();
        }
        else
        {
            title = Loc.S("Remote_Starting");
            busy = true;
        }
        if (signOut)
        {
            action = new Button { Content = Loc.S("Remote_SignOut") };
            action.Click += (_, _) => Model.SignOutOfTailscale();
        }
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        if (busy) content.Children.Add(new ProgressRing { IsActive = true, Width = 18, Height = 18 });
        if (action is not null) content.Children.Add(action);
        var card = Card("\uE774", title, description, content);
        card.GlyphStyle = St(tone);
        AutomationProperties.SetAutomationId(card, "remote.status");
        _remote.Children.Add(card);
    }
}
