using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>The row of a folder among the pinned items (DESIGN.md §9.5): a click opens or closes it, and its menu renames or deletes
/// it.</summary>
public sealed partial class FolderRowView : UserControl
{
    public static readonly DependencyProperty FolderProperty =
        DependencyProperty.Register(nameof(Folder), typeof(FolderRow), typeof(FolderRowView), new PropertyMetadata(null, (d, _) => ((FolderRowView)d).Bind()));

    public FolderRowView()
    {
        InitializeComponent();
        ToolTipService.SetToolTip(MoreButton, Loc.S("More"));
    }

    public FolderRow? Folder { get => (FolderRow?)GetValue(FolderProperty); set => SetValue(FolderProperty, value); }

    void Bind()
    {
        if (Folder is not { } folder) return;
        Chevron.Glyph = folder.IsOpen ? "\uE70D" : "\uE76C";
        Glyph.Glyph = folder.IsOpen ? "\uE838" : "\uE8B7";
        NameText.Text = folder.Name;
        CountText.Text = folder.Count.ToString();
        Controls.Themed.FollowRow(this, [Chevron, Glyph, CountText]);
        AutomationProperties.SetName(this, Loc.Plain(Loc.F(folder.IsOpen ? "FolderOpenA11y" : "FolderClosedA11y", folder.Name, folder.Count)));
        AutomationProperties.SetName(MoreButton, Loc.Plain(Loc.S("More") + " " + folder.Name));
    }

    void More_Click(object sender, RoutedEventArgs e)
    {
        if (Folder is { } folder) ClipMenu.For(folder).ShowAt(MoreButton);
    }
}

/// <summary>The rows of the history: items, and folders among the pinned ones.</summary>
public sealed partial class RowTemplates : DataTemplateSelector
{
    public DataTemplate? Clip { get; set; }
    public DataTemplate? Folder { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is FolderRow ? Folder : Clip;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
