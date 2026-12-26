using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Nearclip.Core;

/// <summary>What an item is, for the search and for the rules of folders (PROTOCOL.md §16.5), in the order of the reference. A link is nothing else, a text can also be
/// several of the others.</summary>
public enum ItemKind { Text, Link, Image, Color, Email, Phone, Address, Date, Account }

/// <summary>What a text is (PROTOCOL.md §16.5) and the pieces it is pasted in (§16.6; reference: spec/kinds.py, vectors: spec/kinds.json).</summary>
public static partial class ItemKinds
{
    /// <summary>Something longer is a text that mentions a phone number, and not a phone number. In characters.</summary>
    const int Short = 300;

    static readonly ItemKind[] Text = [ItemKind.Text], Link = [ItemKind.Link], Image = [ItemKind.Image], Color = [ItemKind.Text, ItemKind.Color];
    static readonly ItemKind[] InActions = [ItemKind.Email, ItemKind.Phone, ItemKind.Address, ItemKind.Date];

    /// <summary>What was worked out for a text, for as long as that is in the history.</summary>
    static readonly ConditionalWeakTable<string, ItemKind[]> Known = [];

    /// <summary>The name in rules and vectors.</summary>
    public static string Name(ItemKind kind) => kind.ToString().ToLowerInvariant();

    public static IReadOnlyList<ItemKind> Of(Clip clip) => clip.IsImage ? Image : Of(clip.Text ?? "");

    /// <summary>A link alone, or else a text and what is in it. What it can contain only counts in a short text.</summary>
    public static IReadOnlyList<ItemKind> Of(string text) => Known.GetValue(text, static text =>
    {
        if (GroupRules.IsLink(text)) return Link;
        var inside = text.AsSpan().Trim(TextTools.LineSpace);
        if (inside.Length > 2 * Short) return Text;
        var t = inside.ToString();
        if (t.EnumerateRunes().Count() > Short) return Text;
        if (TextTools.Color(t) is not null) return Color;
        var found = TextTools.Actions(t, new DateOnly(2000, 1, 1)).Select(a => a.Kind).ToHashSet();
        var kinds = InActions.Where(k => found.Contains(Name(k))).Prepend(ItemKind.Text);
        return IsAccount(t) ? [.. kinds, ItemKind.Account] : [.. kinds];
    });

    // ---- numbers of bank accounts ----

    /// <summary>Banks of Korea write their numbers with hyphens in many ways, so the text has to say that it is about an account.</summary>
    [GeneratedRegex("은행|뱅크|농협|신협|수협|축협|새마을금고|우체국|계좌|통장|입금|송금", RegexOptions.CultureInvariant)]
    private static partial Regex Bank();

    /// <summary>The names of banks that are everyday words, too, count right before or after the number.</summary>
    const string BankName = "(?:국민|신한|우리|하나|기업|산업|씨티|제일|대구|부산|경남|광주|전북|제주|저축|토스|KB|NH|IBK|SC|KDB)";

    [GeneratedRegex(BankName + @"[ :]{0,3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameBefore();

    [GeneratedRegex(@"\G[ (]{0,3}" + BankName, RegexOptions.CultureInvariant)]
    private static partial Regex NameAfter();

    [GeneratedRegex("(?<![0-9A-Za-z-])[0-9]{2,6}(?:-[0-9]{1,8}){1,3}(?![0-9A-Za-z-])|(?<![0-9A-Za-z-])[0-9]{10,16}(?![0-9A-Za-z-])", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex("(?<![0-9A-Za-z])[A-Z]{2}[0-9]{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Iban();

    static bool IsAccount(string text)
    {
        for (var m = Iban().Match(text); m.Success; m = m.NextMatch())
            if (IsIban(m.Value.Replace(" ", ""))) return true;
        // A phone number stays one, also next to the name of a bank.
        var rest = TextTools.Phone().Replace(text, m => new string('.', m.Length));
        var said = Bank().IsMatch(rest);
        for (var m = Number().Match(rest); m.Success; m = m.NextMatch())
            if (m.Value.Count(c => c != '-') is >= 10 and <= 16 && (said || NameBefore().IsMatch(rest[..m.Index]) || NameAfter().IsMatch(rest, m.Index + m.Length))) return true;
        return false;
    }

    static bool IsIban(string text)
    {
        if (text.Length is < 15 or > 34) return false;
        var rest = 0;
        foreach (var c in text[4..] + text[..4]) rest = char.IsAsciiDigit(c) ? (rest * 10 + c - '0') % 97 : (rest * 100 + c - 'A' + 10) % 97;
        return rest == 1;
    }

    // ---- pieces to paste one after another ----

    /// <summary>The cells of a text with tabs in it, row by row, the way spreadsheets copy them, or else its lines. Without the white space around them and without
    /// empty ones.</summary>
    public static IEnumerable<string> Pieces(string text)
    {
        var t = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return (t.Contains('\t') ? Cells(t) : t.Split('\n')).Select(p => p.Trim()).Where(p => p.Length > 0);
    }

    static IEnumerable<string> Cells(string text)
    {
        for (int start = 0, end; start <= text.Length; start = end + 1)
        {
            // A cell with a line break, a tab or a quotation mark stands in quotation marks, and those in it are doubled.
            if (ClosingQuote(text, start) is { } close)
            {
                yield return text[(start + 1)..close].Replace("\"\"", "\"");
                end = close + 1;
                continue;
            }
            end = text.AsSpan(start).IndexOfAny('\t', '\n') is >= 0 and var length ? start + length : text.Length;
            yield return text[start..end];
        }
    }

    /// <summary>Where the quotation marks end that a cell begins with and that hold all of it, or null.</summary>
    static int? ClosingQuote(string text, int start)
    {
        if (start == text.Length || text[start] != '"') return null;
        for (var i = start + 1; (i = text.IndexOf('"', i)) >= 0; i += 2)
        {
            if (i + 1 == text.Length || text[i + 1] is '\t' or '\n') return i;
            if (text[i + 1] != '"') return null;
        }
        return null;
    }
}
