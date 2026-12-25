using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>The history window (DESIGN.md §10.6): how it looks, what happens to an item that is chosen in it, and what it shows of the items.</summary>
internal sealed partial class SettingsPages
{
    ComboBox? _cardSize;

    FrameworkElement HistoryWindow()
    {
        var p = Page(Loc.S("WindowPage"));
        p.Children.Add(new TextBlock { Text = Loc.S("WindowPageInfo"), Style = St("SecondaryText") });

        // Two looks (DESIGN.md §10.4). The second one has cards of two sizes.
        var look = new Grid();
        look.Children.Add(Section(Loc.S("LookTitle")));
        var tryIt = new Button { Content = Loc.S("LookTry"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetAutomationId(tryIt, "LookTry");
        tryIt.Click += (_, _) => Host.History?.Toggle();
        look.Children.Add(tryIt);
        p.Children.Add(look);
        var sizeCard = Card("\uE8A9", Loc.S("CardSize"));
        p.Children.Add(Pictures("look",
            [("LookPopup", Loc.S("LookPopup"), Loc.S("LookPopupInfo"), new LookPicture(isBar: false)), ("LookBar", Loc.S("LookBar"), Loc.S("LookBarInfo"), new LookPicture(isBar: true))],
            S.Look == "bar" ? 1 : 0, chosen =>
            {
                S.Look = chosen == 1 ? "bar" : "popup";
                Model.SaveSettings();
                Host.UseLook();
                ShowCardSize();
            }));

        p.Children.Add(Section(Loc.S("ChooseTitle")));
        var once = new TextBlock { Style = St("SecondaryText"), FontSize = 12, Margin = new Thickness(1, 4, 0, 14) };
        // Copying or pasting (DESIGN.md §10.5).
        void ShowOnce() => once.Text = Loc.F(S.PasteAfterChoosing ? "ChooseOnceCopy" : "ChooseOncePaste", "Alt+Enter");
        ShowOnce();
        p.Children.Add(Pictures("choose",
            [("ChooseCopy", Loc.S("Copy"), Loc.F("ChooseCopyInfo", "Ctrl+V"), new ChoicePicture(pastes: false)),
             ("ChoosePaste", Loc.S("ChoosePaste"), Loc.S("ChoosePasteInfo"), new ChoicePicture(pastes: true))],
            S.PasteAfterChoosing ? 1 : 0, chosen =>
            {
                S.PasteAfterChoosing = chosen == 1;
                Model.SaveSettings();
                ShowOnce();
            }));
        p.Children.Add(once);

        var size = _cardSize = new ComboBox { MinWidth = 160, Items = { Loc.S("CardLarge"), Loc.S("CardSmall") } };
        AutomationProperties.SetAutomationId(size, "CardSize");
        AutomationProperties.SetName(size, Loc.S("CardSize"));
        sizeCard.Content = size;
        ShowCardSize();
        size.SelectionChanged += (_, _) =>
        {
            if (size.SelectedIndex == 1 == S.SmallCards) return;
            S.SmallCards = size.SelectedIndex == 1;
            Model.SaveSettings();
            (Host.History as BarWindow)?.Resize();
        };
        p.Children.Add(sizeCard);

        // Previews of links and app names (DESIGN.md §10.3, §9.6).
        p.Children.Add(Card("\uE71B", Loc.S("SettingLinkPreviews"), Loc.S("SettingLinkPreviewsInfo"),
            Toggle(S.LinkTitles, v => { S.LinkTitles = v; Model.SaveSettings(); }, Loc.S("SettingLinkPreviews"))));
        p.Children.Add(Card("\uECAA", Loc.S("SettingSourceApp"), Loc.S("SettingSourceAppInfo"),
            Toggle(S.SourceApps, v => { S.SourceApps = v; Model.SaveSettings(); }, Loc.S("SettingSourceApp"))));
        return p;

        void ShowCardSize()
        {
            RefreshCardSize();
            _cardSize!.IsEnabled = S.Look == "bar";
            sizeCard.Description = Loc.S(S.Look == "bar" ? "CardSizeInfo" : "CardSizePopup");
        }
    }

    /// <summary>It can also be changed in the row itself.</summary>
    void RefreshCardSize()
    {
        if (_cardSize is not null) _cardSize.SelectedIndex = S.SmallCards ? 1 : 0;
    }

    /// <summary>Cards with a picture of each choice, next to each other. A click anywhere on one chooses it.</summary>
    static Grid Pictures(string group, (string Id, string Title, string Info, FrameworkElement Picture)[] choices, int current, Action<int> chosen)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < choices.Length; i++)
        {
            var (id, title, info, picture) = choices[i];
            var label = new StackPanel { Spacing = 1 };
            label.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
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
