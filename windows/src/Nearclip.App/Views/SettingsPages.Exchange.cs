using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>What goes to the other devices, and what happens when something arrives (DESIGN.md §12.2).</summary>
internal sealed partial class SettingsPages
{
    SettingsCard? _pauseCard;
    ToggleSwitch? _pause;

    void AddExchange(StackPanel p)
    {
        p.Children.Add(Gap());
        // The switch also follows a pause that ends by itself; only the user pauses or resumes with it.
        (_pauseCard, _pause) = AddSwitch(p, SettingsItem.Pause, S.Paused, on => { if (on != S.Paused) Model.SetPaused(on); });
        RefreshPause();
        AddSwitch(p, SettingsItem.Images, S.SyncImages, Model.SetSyncImages);

        p.Children.Add(Section(Loc.S("GroupSending")));
        AddSwitch(p, SettingsItem.SendFiles, S.SendCopiedFiles, Saved(on => S.SendCopiedFiles = on));
        AddSwitch(p, SettingsItem.PhotoLocation, S.RemovePhotoLocation, Model.SetRemovePhotoLocation);
        AddSwitch(p, SettingsItem.CleanLinks, S.CleanLinks, Saved(on => S.CleanLinks = on));

        p.Children.Add(Section(Loc.S("GroupArriving")));
        AddSwitch(p, SettingsItem.AutoApply, S.AutoApply, Saved(on => S.AutoApply = on));
        AddSwitch(p, SettingsItem.Toasts, S.ShowToasts, Saved(on => S.ShowToasts = on));
        AddSwitch(p, SettingsItem.OpenLinks, S.OpenLinks, Model.SetOpenLinks);
        AddSwitch(p, SettingsItem.ReceiveFiles, S.ReceiveCopiedFiles, Model.SetReceiveCopiedFiles);

        AddReceiveLimits(p);
        p.Children.Add(Gap());
        AddFolder(p);
    }

    /// <summary>A pause that ends by itself says when (DESIGN.md §8.4).</summary>
    void RefreshPause()
    {
        if (_pause is null || _pauseCard is null) return;
        _pause.IsOn = S.Paused;
        _pauseCard.Description = Model.IsPausedForAWhile ? Model.PausedText : SettingsItem.Pause.Detail;
    }
}
