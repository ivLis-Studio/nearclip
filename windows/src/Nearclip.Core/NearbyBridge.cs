using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace Nearclip.Core;

/// <summary>A connection over Bluetooth: values of a few hundred bytes that arrive whole and in order (PROTOCOL.md §16.10).</summary>
public interface INearbyLink
{
    /// <summary>The most bytes in one value. It can grow once both sides have agreed on more.</summary>
    int Capacity { get; }

    /// <summary>Is through when the next value may follow. False: nothing goes any more.</summary>
    Task<bool> SendAsync(byte[] value);

    /// <summary>Ends the connection, without waiting for it.</summary>
    void Close();

    /// <summary>The engine knows who is at the other end of a connection that this device has opened. It can be another member than the one it was opened for.</summary>
    void Met(string member) { }
}

/// <summary>Carries bytes between the engine and Bluetooth (PROTOCOL.md §16.10). To the engine it is like the bridge of the tailnet (§10.1): it listens on a port of the loopback address, where a line asks
/// for a member, and connects to the engine when another device calls.</summary>
public sealed class NearbyBridge : IDisposable
{
    const int LongestRequest = 200;
    /// <summary>The engine of a device that is there says something every 15 s (§3). Here each piece of a long frame counts, so this is shorter than the 120 s of a session.</summary>
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(45);

    readonly NearclipNode _node;
    readonly Func<string, Task<INearbyLink?>> _open;
    readonly string _token = B64u.Encode(NcCrypto.Random(18));
    readonly Socket _listener = NearclipNode.BindLoopback();
    /// <summary>Where the engine takes the connections that others open.</summary>
    readonly int _enginePort;
    readonly CancellationTokenSource _over = new();
    readonly Dictionary<INearbyLink, Pipe> _pipes = [];
    /// <summary>Those of the devices that have called this one, by what the system calls each.</summary>
    readonly Dictionary<string, Pipe> _callers = [];
    bool _isOver;

    /// <summary>Whether there is any connection.</summary>
    public bool IsUsed
    {
        get { lock (_pipes) return _pipes.Count > 0; }
    }

    /// <param name="open">Opens a connection to a member that was found. Null: not now.</param>
    public NearbyBridge(NearclipNode node, Func<string, Task<INearbyLink?>> open)
    {
        (_node, _open) = (node, open);
        _enginePort = node.SetNearby((((IPEndPoint)_listener.LocalEndPoint!).Port, _token), Met);
        _ = Task.Run(() => NearclipNode.AcceptLoop(_listener, engine => _ = TakeRequestAsync(engine), _over.Token));
    }

    public void Dispose()
    {
        List<Pipe> open;
        lock (_pipes)
        {
            if (_isOver) return;
            _isOver = true;
            open = [.. _pipes.Values];
        }
        _over.Cancel();
        _listener.Dispose();
        _node.SetNearby(null);
        foreach (var pipe in open) End(pipe);
    }

    // ---------------------------------------------------------------- from the engine

    /// <summary>"NCBT1 &lt;token&gt; &lt;member id&gt;\n", answered with one byte as in §10.1.</summary>
    async Task TakeRequestAsync(Socket engine)
    {
        try
        {
            Dialer.Configure(engine);
            var port = ((IPEndPoint)engine.RemoteEndPoint!).Port;
            var member = await ReadRequestAsync(engine).ConfigureAwait(false);
            if (member is not null && await _open(member).ConfigureAwait(false) is { } link)
            {
                await RunAsync(Join(new Pipe(link, answer: [0], port: port)), engine).ConfigureAwait(false);
                return;
            }
            await engine.SendAsync(new[] { (byte)(member is null ? 1 : 2) }, SocketFlags.None).ConfigureAwait(false);
        }
        catch (Exception) { /* not now: the engine tries it again */ }
        engine.Dispose();
    }

    async Task<string?> ReadRequestAsync(Socket engine)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(_over.Token);
        patience.CancelAfter(TimeSpan.FromSeconds(5));
        var line = new byte[LongestRequest];
        var length = 0;
        while (length == 0 || line[length - 1] != '\n')
        {
            var read = length < line.Length ? await engine.ReceiveAsync(line.AsMemory(length), SocketFlags.None, patience.Token).ConfigureAwait(false) : 0;
            if (read == 0) return null;
            length += read;
        }
        return Encoding.ASCII.GetString(line, 0, length - 1).Split(' ') is ["NCBT1", var token, var member] && token == _token ? member : null;
    }

    /// <param name="port">The one that the engine uses for the connection.</param>
    void Met(int port, string member)
    {
        Pipe? pipe;
        lock (_pipes) pipe = _pipes.Values.FirstOrDefault(p => p.Port == port);
        pipe?.Link.Met(member);
    }

    // ---------------------------------------------------------------- from Bluetooth

    /// <summary>A value has come over a connection that this device has opened. One that does not follow the last one ends it.</summary>
    public void Received(INearbyLink link, byte[] value)
    {
        if (PipeOf(link) is { } pipe && !pipe.Take(value)) End(pipe);
    }

    /// <summary>The system says that a connection is over.</summary>
    public void Closed(INearbyLink link)
    {
        if (PipeOf(link) is { } pipe) End(pipe);
    }

    /// <summary>A value has come from a device that has called this one. The first one opens the connection, because the caller speaks first.</summary>
    /// <param name="caller">What the system calls that device.</param>
    /// <param name="answers">Makes the way back to it.</param>
    /// <returns>False: the value belongs to no connection, or it ends one.</returns>
    public bool ReceivedFrom(string caller, byte[] value, Func<INearbyLink> answers)
    {
        Pipe? known;
        lock (_pipes) known = _callers.GetValueOrDefault(caller);
        if (known?.Take(value) == true) return true;
        // It has come back, and nobody has noticed that it was gone. Ending the last connection would end this one.
        var isBack = NearbyValues.IsFirst(value);
        if (known is not null) End(known, hangsUp: !isBack);
        if (!isBack) return false;
        var pipe = Join(new Pipe(answers(), caller: caller));
        pipe.Take(value);
        _ = ConnectAsync(pipe);
        return true;
    }

    /// <summary>A device that has called this one has gone.</summary>
    public void Left(string caller)
    {
        Pipe? gone;
        lock (_pipes) gone = _callers.GetValueOrDefault(caller);
        if (gone is not null) End(gone, hangsUp: false);
    }

    /// <summary>Ends the connections over which nothing has come for a long time. Not every system says when a device is gone.</summary>
    /// <param name="now">By <see cref="Clock.Running"/>.</param>
    public void EndSilent(TimeSpan now)
    {
        List<Pipe> silent;
        lock (_pipes) silent = _pipes.Values.Where(p => now - p.Heard > Silence).ToList();
        foreach (var pipe in silent) End(pipe);
    }

    async Task ConnectAsync(Pipe pipe)
    {
        var engine = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await engine.ConnectAsync(new IPEndPoint(IPAddress.Loopback, _enginePort), _over.Token).ConfigureAwait(false);
            Dialer.Configure(engine);
        }
        catch (Exception)
        {
            engine.Dispose();
            End(pipe);
            return;
        }
        await RunAsync(pipe, engine).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- connections

    Pipe? PipeOf(INearbyLink link)
    {
        lock (_pipes) return _pipes.GetValueOrDefault(link);
    }

    Pipe Join(Pipe pipe)
    {
        bool isLate;
        lock (_pipes)
        {
            _pipes[pipe.Link] = pipe;
            if (pipe.Caller is { } caller) _callers[caller] = pipe;
            isLate = _isOver;
        }
        if (isLate) End(pipe);
        return pipe;
    }

    /// <param name="hangsUp">Not when the other side has done so already.</param>
    void End(Pipe pipe, bool hangsUp = true)
    {
        lock (_pipes)
        {
            if (!_pipes.Remove(pipe.Link)) return;
            if (pipe.Caller is { } caller && _callers.GetValueOrDefault(caller) == pipe) _callers.Remove(caller);
        }
        pipe.End();
        if (hangsUp) pipe.Link.Close();
    }

    /// <summary>Carries the bytes until one of the two sides is through.</summary>
    async Task RunAsync(Pipe pipe, Socket engine)
    {
        var stream = new NetworkStream(engine, ownsSocket: true);
        var (from, to) = (pipe.ReadAsync(stream), pipe.WriteAsync(stream));
        await Task.WhenAny(from, to).ConfigureAwait(false);
        End(pipe);
        // What came before the end still reaches the engine.
        await to.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await stream.DisposeAsync().ConfigureAwait(false);
        await from.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>The two ends of one connection.</summary>
    /// <param name="answer">What the engine hears first.</param>
    /// <param name="port">The one of the engine, when the engine has asked for it.</param>
    sealed class Pipe(INearbyLink link, string? caller = null, byte[]? answer = null, int port = 0)
    {
        readonly NearbyValues _values = new();
        /// <summary>What has come and waits for the engine.</summary>
        readonly Channel<ReadOnlyMemory<byte>> _arrived = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(new() { SingleReader = true });

        public INearbyLink Link => link;
        public string? Caller => caller;
        public int Port => port;
        /// <summary>When something came the last time.</summary>
        public TimeSpan Heard { get; private set; } = Clock.Running;

        /// <summary>False: the value does not follow the last one, or the connection is over.</summary>
        public bool Take(byte[] value)
        {
            lock (_values)
            {
                var piece = _values.Take(value);
                if (piece.IsEmpty || !_arrived.Writer.TryWrite(piece)) return false;
                Heard = Clock.Running;
                return true;
            }
        }

        public void End() => _arrived.Writer.TryComplete();

        public async Task WriteAsync(Stream engine)
        {
            if (answer is not null) await engine.WriteAsync(answer).ConfigureAwait(false);
            await foreach (var piece in _arrived.Reader.ReadAllAsync().ConfigureAwait(false)) await engine.WriteAsync(piece).ConfigureAwait(false);
        }

        /// <summary>Takes as much from the engine as fits into a value, whenever the one before is gone.</summary>
        public async Task ReadAsync(Stream engine)
        {
            var piece = new byte[NearbyValues.Largest];
            while (!_arrived.Reader.Completion.IsCompleted)
            {
                var length = await engine.ReadAsync(piece.AsMemory(0, Math.Clamp(link.Capacity - 1, 1, piece.Length))).ConfigureAwait(false);
                if (length == 0 || !await link.SendAsync(_values.Next(piece.AsSpan(0, length))).ConfigureAwait(false)) return;
            }
        }
    }
}
