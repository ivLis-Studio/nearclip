using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Controls;

/// <summary>"Deleted in 7 min." under a sensitive text (PROTOCOL.md §12.6). It goes on counting for as long as it shows.</summary>
internal sealed class CountdownText
{
    readonly TextBlock _text;
    readonly DispatcherQueueTimer _timer;
    long _expires;

    public CountdownText(FrameworkElement owner, TextBlock text)
    {
        _text = text;
        _timer = owner.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(5);
        _timer.Tick += (_, _) => _text.Text = Format.DeletedIn(_expires);
        owner.Unloaded += (_, _) => _timer.Stop();
    }

    /// <param name="expires">In Unix milliseconds. Null: it stays.</param>
    public void Show(long? expires)
    {
        _timer.Stop();
        _text.Visibility = expires is null ? Visibility.Collapsed : Visibility.Visible;
        if (expires is not { } at) return;
        _expires = at;
        _text.Text = Format.DeletedIn(at);
        _timer.Start();
    }
}
