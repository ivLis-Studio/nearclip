namespace Nearclip.Core;

/// <summary>Cuts a stream into the values that Bluetooth carries, and puts them together again (PROTOCOL.md §16.10). The first byte of each is a counter: when one is missing, everything after it is worth
/// nothing.</summary>
public sealed class NearbyValues
{
    /// <summary>The most a characteristic can hold.</summary>
    internal const int Largest = 512;
    byte _sent, _expected;
    bool _isOver;

    /// <summary>The most bytes in one value. Longer ones would be sent in parts, each with an answer of its own.</summary>
    /// <param name="mtu">What both sides have agreed on. The system needs three bytes of it.</param>
    public static int SizeFor(int mtu) => Math.Min(mtu - 3, Largest);

    /// <summary>Asks the other side to end the connection. Not every system lets the one that was called do that itself.</summary>
    public static byte[] End => [0];

    /// <summary>Whether a value can be the first one of a connection.</summary>
    public static bool IsFirst(byte[] value) => value is [0, _, ..];

    /// <summary>The next value, with a piece of the stream that is shorter than the largest value.</summary>
    public byte[] Next(ReadOnlySpan<byte> piece) => [_sent++, .. piece];

    /// <summary>The piece of the stream in a value that has come. Empty: the connection is over, because the other side wants that or a value is missing.</summary>
    public ReadOnlyMemory<byte> Take(byte[] value)
    {
        _isOver |= value.Length < 2 || value[0] != _expected;
        if (_isOver) return default;
        _expected++;
        return value.AsMemory(1);
    }
}
