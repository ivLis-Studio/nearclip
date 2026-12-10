using System.Globalization;
using System.Text;

namespace Nearclip.Core;

/// <summary>The Windows clipboard's "HTML Format" (CF_HTML). PROTOCOL.md §12.5: Windows senders send the fragment
/// (between StartFragment and EndFragment); Windows receivers wrap <c>html</c> in an envelope, using the inner
/// <c>&lt;body&gt;</c> of a full document as the fragment.</summary>
public static class CfHtml
{
    const string Header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
    const string Prefix = "<html><body>\r\n<!--StartFragment-->";
    const string Suffix = "<!--EndFragment-->\r\n</body></html>";

    /// <summary>The fragment of CF_HTML data, or null when the data is not CF_HTML.</summary>
    public static string? Fragment(byte[]? data)
    {
        if (data is not { Length: > 0 }) return null;
        var end = Array.IndexOf(data, (byte)0);
        if (end < 0) end = data.Length;
        var header = Encoding.ASCII.GetString(data, 0, Math.Min(end, 1024));
        int start = Offset(header, "StartFragment"), stop = Offset(header, "EndFragment");
        if (start >= 0 && stop >= start && stop <= end) return Encoding.UTF8.GetString(data, start, stop - start);
        var html = Encoding.UTF8.GetString(data, 0, end);
        int a = html.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase), b = html.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        if (a >= 0 && b > a) return html[(a + "<!--StartFragment-->".Length)..b];
        int startHtml = Offset(header, "StartHTML"), endHtml = Offset(header, "EndHTML");
        if (startHtml >= 0 && endHtml > startHtml && endHtml <= end) return Encoding.UTF8.GetString(data, startHtml, endHtml - startHtml);
        return null;
    }

    /// <summary>CF_HTML data for <paramref name="html"/> (a fragment or a whole document), NUL-terminated.</summary>
    public static byte[] Envelope(string html)
    {
        var fragment = Encoding.UTF8.GetBytes(Body(html));
        var prefix = Encoding.UTF8.GetBytes(Prefix);
        var suffix = Encoding.UTF8.GetBytes(Suffix);
        var startHtml = Encoding.ASCII.GetByteCount(string.Format(CultureInfo.InvariantCulture, Header, 0, 0, 0, 0));
        var startFragment = startHtml + prefix.Length;
        var endFragment = startFragment + fragment.Length;
        var endHtml = endFragment + suffix.Length;
        var header = Encoding.ASCII.GetBytes(string.Format(CultureInfo.InvariantCulture, Header, startHtml, endHtml, startFragment, endFragment));
        return [.. header, .. prefix, .. fragment, .. suffix, 0];
    }

    /// <summary>The inner body of a full document; a fragment as it is.</summary>
    static string Body(string html)
    {
        var open = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        if (open < 0) return html;
        var openEnd = html.IndexOf('>', open);
        var close = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
        return openEnd < 0 ? html : close > openEnd ? html[(openEnd + 1)..close] : html[(openEnd + 1)..];
    }

    static int Offset(string header, string name)
    {
        var i = header.IndexOf(name + ":", StringComparison.Ordinal);
        if (i < 0) return -1;
        var digits = new string(header.Skip(i + name.Length + 1).TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : -1;
    }
}
