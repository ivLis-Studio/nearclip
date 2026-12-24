using System.Globalization;
using System.Text;

namespace Nearclip.Core;

/// <summary>Text that was recognized in an image (PROTOCOL.md §13.4): putting it together, and what search shows of it.</summary>
public static class RecognizedText
{
    /// <summary>The words of a line. Windows returns every Chinese or Japanese character as a word of its own; those belong
    /// together, while Korean words are separated by spaces.</summary>
    public static string Join(IEnumerable<string> words)
    {
        var line = new StringBuilder();
        var last = default(Rune);
        foreach (var word in words)
        {
            if (word.Length == 0) continue;
            Rune.DecodeFromUtf16(word, out var first, out _);
            if (line.Length > 0 && (!(IsUnspaced(last) || IsUnspaced(first)) || IsHangul(last) || IsHangul(first))) line.Append(' ');
            line.Append(word);
            Rune.DecodeLastFromUtf16(word, out last, out _);
        }
        return line.ToString();
    }

    static bool IsHangul(Rune r) => r.Value is >= 0xAC00 and <= 0xD7A3 or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F;

    /// <summary>Chinese characters, kana and the punctuation and full-width forms used with them.</summary>
    static bool IsUnspaced(Rune r) => r.Value is >= 0x2E80 and <= 0x312F or >= 0x31A0 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0xFF01 and <= 0xFF9F or >= 0x20000 and <= 0x3FFFF;

    /// <summary>The line that contains <paramref name="query"/>, shortened around it to about <paramref name="length"/>
    /// characters. Null when the text does not contain it. Case and full-width forms do not matter.</summary>
    public static string? Find(string text, string query, int length = 60)
    {
        if (query.Length == 0) return null;
        var at = CultureInfo.CurrentCulture.CompareInfo.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth, out var found);
        if (at < 0 || found == 0) return null;
        var start = text.LastIndexOf('\n', at) + 1;
        var end = text.IndexOf('\n', at + found);
        if (end < 0) end = text.Length;
        if (end - start <= length) return text[start..end].Trim();
        // More of what follows than of what comes before, so that the match shows even when the row cuts the end off.
        var room = Math.Max(0, length - found);
        var from = Math.Max(start, at - room / 4);
        var to = Math.Min(end, at + found + room - (at - from));
        if (from > start && char.IsLowSurrogate(text[from])) from--;
        if (to < end && char.IsLowSurrogate(text[to])) to++;
        return (from > start ? "…" : "") + text[from..to].Trim() + (to < end ? "…" : "");
    }
}
