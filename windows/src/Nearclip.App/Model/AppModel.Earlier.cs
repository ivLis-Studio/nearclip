using Microsoft.UI.Dispatching;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>The whole history of the other devices (DESIGN.md §11.3, PROTOCOL.md §16.3).</summary>
internal sealed partial class AppModel
{
    /// <summary>How far each device is with what it sends.</summary>
    readonly Dictionary<string, (int Received, int Total)> _catchingUp = [];
    long _catchingUpSince;
    /// <summary>The user has asked for it or sees it already. Otherwise it only shows when it takes a moment.</summary>
    bool _showsCatchUp;
    /// <summary>A device went away before all of it was there. The rest comes with the next connection.</summary>
    bool _brokeOff;
    readonly DispatcherQueueTimer _hereTimer;

    /// <summary>This device was added without the history of the others, and nobody has asked for that since.</summary>
    public bool LacksHistory => Me?.HistoryToken is not null && OtherMembers.Any();

    /// <summary>How many items have come in, and of how many. Null: none are on their way, or it is not worth mentioning.</summary>
    public (int Received, int Total)? HistoryProgress { get; private set; }

    /// <summary>All of it has just come in.</summary>
    public bool IsHistoryHere { get; private set; }

    /// <summary>Gets what the other devices have from before this one was added. Returns what keeps it from that; null: it is on its way.</summary>
    public string? GetEarlierHistory()
    {
        if (ConnectedCount == 0) return Loc.S("HistoryGetOffline");
        if (!_node.GetWholeHistory()) return Loc.S("Files_Update");
        _showsCatchUp = true;
        return null;
    }

    /// <summary>The history does not offer it any more. The settings still do.</summary>
    public void CloseHistoryOffer()
    {
        Settings.HistoryOfferClosed = true;
        Settings.Save();
        Raise(ModelChange.Earlier);
    }

    void TakeProgress(NodeEvent.HistoryProgress e)
    {
        if (_catchingUp.Count == 0) (_catchingUpSince, _brokeOff) = (Environment.TickCount64, false);
        if (e.Done)
        {
            _catchingUp.Remove(e.Peer);
            _brokeOff |= !IsOnline(e.Peer);
        }
        else
        {
            _catchingUp[e.Peer] = (e.Received, e.Total);
            _showsCatchUp |= Environment.TickCount64 - _catchingUpSince > 1000;
        }
        var isDone = _catchingUp.Count == 0;
        HistoryProgress = _showsCatchUp && !isDone ? (_catchingUp.Values.Sum(p => p.Received), _catchingUp.Values.Sum(p => p.Total)) : null;
        if (HistoryProgress is not null) IsHistoryHere = false;
        else if (_showsCatchUp && !_brokeOff)
        {
            (IsHistoryHere, _showsCatchUp) = (true, false);
            _hereTimer.Stop();
            _hereTimer.Start();
        }
        Raise(ModelChange.Earlier);
    }
}
