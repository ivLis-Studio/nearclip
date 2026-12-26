using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>The history window (DESIGN.md §10.6): how it looks, what happens to an item that is chosen in it, and what it shows of the items.</summary>
internal sealed partial class SettingsPages
{
    ComboBox? _cardSize;
    SettingsCard? _cardSizeCard;

    void AddHistoryWindow(StackPanel p)
    {
        // Two looks (DESIGN.md §10.4). The second one has cards of two sizes.
        var look = new Grid();
        look.Children.Add(Section(SettingsItem.Look.Title));
        var tryIt = new Button { Content = Loc.S("LookTry"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetAutomationId(tryIt, "LookTry");
        tryIt.Click += (_, _) => Host.History?.Toggle();
        look.Children.Add(tryIt);
        p.Children.Add(look);
        p.Children.Add(Row(SettingsItem.Look, Pictures("look",
            [("LookPopup", Loc.S("LookPopup"), Loc.S("LookPopupInfo"), new LookPicture(isBar: false)), ("LookBar", Loc.S("LookBar"), Loc.S("LookBarInfo"), new LookPicture(isBar: true))],
            S.Look == "bar" ? 1 : 0, chosen =>
            {
                S.Look = chosen == 1 ? "bar" : "popup";
                Model.SaveSettings();
                Host.UseLook();
            }), beyond: 6));

        p.Children.Add(Section(SettingsItem.Choose.Title));
        var once = new TextBlock { Style = St("SecondaryText"), FontSize = 12, Margin = new Thickness(1, 4, 0, 14) };
        // Copying or pasting (DESIGN.md §10.5).
        void ShowOnce() => once.Text = Loc.F(S.PasteAfterChoosing ? "ChooseOnceCopy" : "ChooseOncePaste", "Alt+Enter");
        ShowOnce();
        p.Children.Add(Row(SettingsItem.Choose, Pictures("choose",
            [("ChooseCopy", Loc.S("Copy"), Loc.F("ChooseCopyInfo", "Ctrl+V"), new ChoicePicture(pastes: false)),
             ("ChoosePaste", Loc.S("ChoosePaste"), Loc.S("ChoosePasteInfo"), new ChoicePicture(pastes: true))],
            S.PasteAfterChoosing ? 1 : 0, chosen =>
            {
                S.PasteAfterChoosing = chosen == 1;
                Model.SaveSettings();
                ShowOnce();
            }), beyond: 6));
        p.Children.Add(once);

        _cardSize = Choice(SettingsItem.CardSize.Title, 160, [Loc.S("CardLarge"), Loc.S("CardSmall")], S.SmallCards ? 1 : 0, chosen =>
        {
            if (chosen == 1 == S.SmallCards) return;
            S.SmallCards = chosen == 1;
            Model.SaveSettings();
            (Host.History as BarWindow)?.Resize();
        });
        AutomationProperties.SetAutomationId(_cardSize, "CardSize");
        _cardSizeCard = Add(p, SettingsItem.CardSize, _cardSize);
        RefreshCardSize();
        // Previews of links and app names (DESIGN.md §10.3, §9.6).
        AddSwitch(p, SettingsItem.LinkPreviews, S.LinkTitles, Saved(on => S.LinkTitles = on));
        AddSwitch(p, SettingsItem.SourceApps, S.SourceApps, Saved(on => S.SourceApps = on));
    }

    /// <summary>Only the row has cards. Their size can also be changed there.</summary>
    void RefreshCardSize()
    {
        if (_cardSize is null || _cardSizeCard is null) return;
        _cardSize.SelectedIndex = S.SmallCards ? 1 : 0;
        _cardSize.IsEnabled = S.Look == "bar";
        _cardSizeCard.Description = Loc.S(S.Look == "bar" ? "CardSizeInfo" : "CardSizePopup");
    }

    /// <summary>Cards with a picture of each choice, next to each other. A click anywhere on one chooses it.</summary>
    static Grid Pictures(string group, (string Id, string Title, string Info, FrameworkElement Picture)[] choices, int current, Action<int> chosen)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < choices.Length; i++)
        {
            var (id, title, info, picture) = choices[i];
            var label = new StackPanel { Spacing = 1 };
            label.Children.Add(new TextBlock { Text = title, FontWeight = Loc.Strong, TextWrapping = TextWrapping.Wrap });
            label.Children.Add(new TextBlock { Text = info, FontSize = 12, Style = St("TextSecondary"), TextWrapping = TextWrapping.Wrap });
            var button = new RadioButton { Content = label, GroupName = group, IsChecked = i == current, Margin = new Thickness(14, 6, 14, 12) };
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, Loc.Plain(title));
            AutomationProperties.SetHelpText(button, Loc.Plain(info));
            var outline = new Border
            {
                CornerRadius = new CornerRadius(8), IsHitTestVisible = false, Style = St("ChosenOutline"), Visibility = i == current ? Visibility.Visible : Visibility.Collapsed,
            };
            var content = new StackPanel();
            content.Children.Add(picture);
            content.Children.Add(button);
            var card = new Grid();
            card.Children.Add(new Border { Child = content, CornerRadius = new CornerRadius(8), Style = St("CardBorder") });
            card.Children.Add(outline);
            card.Tapped += (_, _) => button.IsChecked = true;
            var index = i;
            button.Checked += (_, _) =>
            {
                outline.Visibility = Visibility.Visible;
                chosen(index);
            };
            button.Unchecked += (_, _) => outline.Visibility = Visibility.Collapsed;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(card, i);
            grid.Children.Add(card);
        }
        return grid;
    }
}
