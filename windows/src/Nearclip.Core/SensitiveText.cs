using System.Text;
using System.Text.RegularExpressions;

namespace Nearclip.Core;

/// <summary>The sensitive-text detector (PROTOCOL.md §12.6; reference: spec/sensitive.py). Case-sensitive, ASCII digits
/// only. Returns <c>privatekey</c>, <c>token</c>, <c>card</c>, <c>rrn</c> or null; the first matching rule wins.</summary>
public static partial class SensitiveText
{
    const int MaxBytes = 8192;
    static readonly char[] Trim = ['\t', '\n', '\v', '\f', '\r', ' '];

    [GeneratedRegex(@"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----", RegexOptions.CultureInvariant)]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])(?:" +
        @"sk-[A-Za-z0-9_-]{20,}" +
        @"|gh[pousr]_[A-Za-z0-9]{36,}" +
        @"|github_pat_[A-Za-z0-9_]{22,}" +
        @"|glpat-[A-Za-z0-9_-]{20,}" +
        @"|xox[abprs]-[A-Za-z0-9-]{10,}" +
        @"|(?:AKIA|ASIA)[A-Z0-9]{16}" +
        @"|AIza[A-Za-z0-9_-]{35}" +
        @"|ya29\.[A-Za-z0-9_-]{20,}" +
        @"|(?:sk|rk)_(?:live|test)_[A-Za-z0-9]{16,}" +
        @"|npm_[A-Za-z0-9]{36}" +
        @"|pypi-[A-Za-z0-9_-]{50,}" +
        @"|hf_[A-Za-z0-9]{30,}" +
        @"|SG\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}" +
        @"|eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}" +
        @"|[0-9]{8,10}:AA[A-Za-z0-9_-]{33}" +
        @")(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9]{13,19}(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CardPlain();

    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9]{4}(?: [0-9]{4}){2,3}(?: [0-9]{1,4})?(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CardSpaced();

    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9]{4} [0-9]{6} [0-9]{4,5}(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CardSpaced465();

    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9]{4}(?:-[0-9]{4}){2,3}(?:-[0-9]{1,4})?(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CardHyphens();

    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9]{4}-[0-9]{6}-[0-9]{4,5}(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CardHyphens465();

    [GeneratedRegex(@"(?<![0-9])[0-9]{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12][0-9]|3[01])-[1-8][0-9]{6}(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex Rrn();

    public static string? Detect(string? text)
    {
        var t = (text ?? "").Trim(Trim);
        if (t.Length == 0 || Encoding.UTF8.GetByteCount(t) > MaxBytes) return null;
        if (PrivateKey().IsMatch(t)) return "privatekey";
        if (Token().IsMatch(t)) return "token";
        // The candidate patterns in the reference order: plain, then space-separated, then hyphen-separated.
        foreach (var pattern in new[] { CardPlain(), CardSpaced(), CardSpaced465(), CardHyphens(), CardHyphens465() })
            for (var m = pattern.Match(t); m.Success; m = m.NextMatch())
                if (IsCard(m.Value)) return "card";
        if (Rrn().IsMatch(t)) return "rrn";
        return null;
    }

    /// <summary>The last four digits of the first card number in <paramref name="text"/> (for "Card number •••• 4242"),
    /// or null.</summary>
    public static string? CardSuffix(string? text)
    {
        var t = (text ?? "").Trim(Trim);
        foreach (var pattern in new[] { CardPlain(), CardSpaced(), CardSpaced465(), CardHyphens(), CardHyphens465() })
            for (var m = pattern.Match(t); m.Success; m = m.NextMatch())
                if (IsCard(m.Value)) return m.Value.Replace(" ", "").Replace("-", "")[^4..];
        return null;
    }

    static bool IsCard(string candidate)
    {
        var digits = candidate.Replace(" ", "").Replace("-", "");
        if (digits.Length is < 13 or > 19 || !Luhn(digits)) return false;
        return digits[0] switch
        {
            '4' or '3' or '6' or '9' => true,
            '5' => digits[1] is >= '1' and <= '5',
            '2' => digits[1] is >= '2' and <= '7',
            _ => false,
        };
    }

    static bool Luhn(string digits)
    {
        var total = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            total += d;
        }
        return total % 10 == 0;
    }
}
