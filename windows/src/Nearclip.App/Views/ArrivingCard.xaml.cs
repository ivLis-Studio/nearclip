using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.Foundation;

namespace Nearclip.App.Views;

/// <summary>An image on its way from another device (PROTOCOL.md §6.6), in front of the cards along the bottom of the screen (DESIGN.md §10.4).</summary>
public sealed partial class ArrivingCard : UserControl
{
    /// <summary>What the other cards have around them for their ring, on both sides together.</summary>
    const double Ring = 16;

    readonly double _growth = WindowHelper.Growth;
    bool _isLow;

    public ArrivingCard() => InitializeComponent();

    /// <summary>One line high, like the cards beside it.</summary>
    public bool IsLow
    {
        get => _isLow;
        set
        {
            _isLow = value;
            Sign.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            Text.MaxLines = value ? 1 : 2;
            InvalidateMeasure();
        }
    }

    internal void Show(IncomingTransfer transfer)
    {
        Text.Text = Loc.F("Toast_Receiving", AppHost.Current.Model.DeviceNameOf(transfer.From));
        Progress.IsIndeterminate = transfer.Fraction is null;
        Progress.Value = transfer.Fraction ?? 0;
        Percent.Text = transfer.Fraction?.ToString("P0", CultureInfo.CurrentUICulture) ?? "";
        AutomationProperties.SetName(this, Loc.Plain(Text.Text));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = ClipCardView.HeightIn(availableSize.Height - Ring);
        var size = new Size((IsLow ? 252 * _growth : ClipCardView.WidthFor(height, _growth)) + Ring, height + Ring);
        base.MeasureOverride(size);
        return size;
    }
}
