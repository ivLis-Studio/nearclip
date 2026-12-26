using System.Buffers;
using System.Text;

namespace Nearclip.Core;

/// <summary>The search in the history and the keywords of its items (PROTOCOL.md §15.2, §15.4; reference: spec/search.py, vectors:
/// spec/search.json).</summary>
public static class Search
{
    // ---- letters ----

    /// <summary>What every character is compared as: full-width letters and digits as the usual ones, and capitals as small letters. Each one
    /// stays one character.</summary>
    static readonly string Folds = string.Create(char.MaxValue + 1, 0, static (to, _) =>
    {
        for (var c = 0; c < to.Length; c++) to[c] = (char)(c is >= 0xFF01 and <= 0xFF5E ? c - 0xFEE0 : c);
    }).ToLowerInvariant();

    /// <summary>The character at a place of a text as it is compared.</summary>
    internal static char At(ReadOnlySpan<char> text, int i)
    {
        var c = text[i];
        if (!char.IsLowSurrogate(c) || i == 0 || !char.IsHighSurrogate(text[i - 1])) return Folds[c];
        // Capitals beyond the BMP differ from their small letters in the second half only.
        Span<char> pair = stackalloc char[2];
        Rune.ToLowerInvariant(new Rune(text[i - 1], c)).EncodeToUtf16(pair);
        return pair[1];
    }

    /// <summary>Every character that is compared as this one.</summary>
    internal static IEnumerable<char> ComparedAs(char folded)
    {
        for (var c = Folds.IndexOf(folded); c >= 0; c = c < char.MaxValue ? Folds.IndexOf(folded, c + 1) : -1) yield return (char)c;
    }

    /// <summary>A text in the form the search takes it in: composed (NFC). Nearly every text is already, and comes back as it is.</summary>
    public static string Compose(string text) => Utf8.Compose(text);

    /// <summary>A text as it is compared.</summary>
    public static string Fold(string text)
    {
        text = Compose(text);
        return string.Create(text.Length, text, static (to, from) =>
        {
            for (var i = 0; i < to.Length; i++) to[i] = At(from, i);
        });
    }

    // ---- search ----

    /// <summary>The first piece of a text that one word stands for, or null.</summary>
    public static string? Find(string word, string text)
    {
        text = Compose(text);
        return new SearchQuery.Word(word).In(text) is var (start, length) ? text.Substring(start, length) : null;
    }

    /// <summary><see cref="SearchQuery.Rank"/> for one item.</summary>
    public static int? Rank(string query, IEnumerable<string> keywords, IEnumerable<string> fields) =>
        new SearchQuery(query).Rank(keywords.Select(Compose).ToList(), fields.Select(Compose).ToList());

    /// <summary>The same with what words can stand for (PROTOCOL.md §16.7).</summary>
    public static int? Rank(string query, IEnumerable<string> keywords, IEnumerable<string> fields, IReadOnlyList<ItemKind> kinds, DateOnly day, DateOnly today, int first) =>
        new SearchQuery(query, today, first).Rank(keywords.Select(Compose).ToList(), fields.Select(Compose).ToList(), () => kinds, day);

    // ---- keywords ----

    public const int MostKeywords = 8;
    const int KeywordLength = 20;

    /// <summary>The keywords of an item as they are stored and sent: names (§14.2) of at most 20 characters without a # in front, none twice, and
    /// at most 8. The first ones count.</summary>
    public static string[] CleanKeywords(IEnumerable<string> items)
    {
        var (words, known) = (new List<string>(), new HashSet<string>());
        foreach (var item in items)
        {
            if (words.Count == MostKeywords) break;
            var word = GroupRules.OneLine(GroupRules.OneLine(item, 40).TrimStart('#', ' '), KeywordLength);
            if (word.Length > 0 && known.Add(Fold(word))) words.Add(word);
        }
        return [.. words];
    }

    /// <summary>Decides between two changes of the same moment: the greater one in UTF-8 wins.</summary>
    internal static string Key(string[] keywords) => string.Join('\n', keywords);
}

/// <summary>What is looked for, taken apart once for all the items of a history. The texts it goes through have to be composed
/// (<see cref="Search.Compose"/>). They are compared where they are, because one of them can be megabytes long.</summary>
public sealed class SearchQuery
{
    readonly List<Word> _words, _tags;
    readonly Word _whole;

    /// <param name="today">With it a word or a phrase can also stand for a kind of item or for days (PROTOCOL.md §16.7).</param>
    /// <param name="first">The day a week begins with, from 1 for Monday to 7.</param>
    public SearchQuery(string text, DateOnly? today = null, int first = 1)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _words = words.Select(w => new Word(w)).ToList();
        _tags = words.Select(w => new Word(Tag(Search.Fold(w)))).ToList();
        _whole = new Word(Tag(Search.Fold(string.Join(' ', words))));
        Terms = today is { } day ? SearchMeaning.Terms(words, day, first) : [];
    }

    /// <summary>Keywords show with a # in front, so they are also looked for with one. A full-width one is one as well, once the word is folded.</summary>
    static string Tag(string word) => word.Length > 1 && word[0] == '#' ? word[1..] : word;

    public bool IsEmpty => _words.Count == 0;

    /// <summary>The words, those of a phrase that means something together.</summary>
    public IReadOnlyList<SearchTerm> Terms { get; }

    /// <summary>How well an item fits: 0 when a keyword is exactly this, 1 when one begins with it, 2 when every word is in one of its keywords or
    /// fields, 3 when it fits by what words stand for, null when it does not. Results come in this order, and within it as usual.</summary>
    /// <param name="kinds">What the item is, if that is asked for.</param>
    /// <param name="day">The day of the item.</param>
    public int? Rank(IReadOnlyCollection<string> keywords, IReadOnlyCollection<string> fields, Func<IReadOnlyList<ItemKind>>? kinds = null, DateOnly day = default)
    {
        if (IsEmpty) return null;
        if (keywords.Any(_whole.Is)) return 0;
        if (keywords.Any(_whole.Begins)) return 1;
        // Looked for once, because a text can be megabytes long.
        var found = new bool?[_words.Count];
        bool Has(int i) => found[i] ??= keywords.Any(k => _tags[i].In(k) is not null) || fields.Any(f => _words[i].In(f) is not null);
        if (Enumerable.Range(0, _words.Count).All(Has)) return 2;
        var at = 0;
        foreach (var term in Terms)
        {
            if (!(term.Kind is { } kind && kinds?.Invoke().Contains(kind) == true) && !(term.Days is var (from, to) && from <= day && day <= to) &&
                !Enumerable.Range(at, term.Words.Count).All(Has)) return null;
            at += term.Words.Count;
        }
        return at > 0 ? 3 : null;
    }

    /// <summary>Whether a keyword is one of those that were looked for.</summary>
    public bool Finds(string keyword) => !IsEmpty && (_whole.Begins(keyword) || _tags.Any(t => t.In(keyword) is not null));

    /// <summary>Where the first of the words is that a text has.</summary>
    public (int Start, int Length)? FirstIn(string text) => _words.Select(w => w.In(text)).FirstOrDefault(found => found is not null);

    /// <summary>One word. A consonant of Korean stands for every syllable that begins with it, and the last syllable for every one it can still
    /// become while it is typed. Everything else has to be the same.</summary>
    internal sealed class Word
    {
        const string Leads = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ", Vowels = "ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ", Tails = " ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ";
        const int FirstSyllable = 0xAC00, Syllables = 11172, PerLead = 588, PerVowel = 28;
        /// <summary>Consonants of two keys. Keyboards make one letter of them when no vowel comes in between, so "ㄳ" can be the beginning of
        /// "감사".</summary>
        static readonly Dictionary<char, string> Pairs = new()
        {
            ['ㄳ'] = "ㄱㅅ", ['ㄵ'] = "ㄴㅈ", ['ㄶ'] = "ㄴㅎ", ['ㄺ'] = "ㄹㄱ", ['ㄻ'] = "ㄹㅁ", ['ㄼ'] = "ㄹㅂ", ['ㄽ'] = "ㄹㅅ", ['ㄾ'] = "ㄹㅌ", ['ㄿ'] = "ㄹㅍ", ['ㅀ'] = "ㄹㅎ", ['ㅄ'] = "ㅂㅅ",
        };
        /// <summary>Vowels that become another one with one more key.</summary>
        static readonly Dictionary<char, string> Growing = new() { ['ㅗ'] = "ㅘㅙㅚ", ['ㅜ'] = "ㅝㅞㅟ", ['ㅡ'] = "ㅢ" };

        readonly string _letters;
        /// <summary>The characters a match can begin with. Most places of a long text are out of the question at once.</summary>
        readonly SearchValues<char> _starts;

        public Word(string text)
        {
            _letters = Search.Fold(text);
            _starts = SearchValues.Create(_letters.Length == 0 ? "" : string.Concat(Starts()));
        }

        IEnumerable<char> Starts()
        {
            var first = _letters[0];
            IEnumerable<char> From(int syllable, int count) => Enumerable.Range(FirstSyllable + syllable, count).Select(c => (char)c);
            IEnumerable<char> Beginning(char consonant) => From(Leads.IndexOf(consonant) * PerLead, PerLead).Append(consonant);
            IEnumerable<char> With(char lead, char vowel) => From(Leads.IndexOf(lead) * PerLead + Vowels.IndexOf(vowel) * PerVowel, PerVowel);
            return Search.ComparedAs(first).Concat(
                Pairs.TryGetValue(first, out var pair) ? Beginning(pair[0])
                : Leads.Contains(first) ? Beginning(first)
                : _letters.Length == 1 && Syllable(first) is var (lead, vowel, _) ? (vowel + Growing.GetValueOrDefault(vowel)).SelectMany(v => With(lead, v)) : []);
        }

        public bool Is(string keyword) => Search.Fold(keyword) == _letters;

        public bool Begins(string keyword) => End(keyword, 0) is not null;

        /// <summary>The first piece of a text this stands for.</summary>
        public (int Start, int Length)? In(string text)
        {
            for (int i = 0, next; _letters.Length > 0 && (next = text.AsSpan(i).IndexOfAny(_starts)) >= 0; i++)
            {
                i += next;
                if (End(text, i) is { } end) return (i, end - i);
            }
            return null;
        }

        /// <summary>Where the match ends that begins at a place, or null.</summary>
        int? End(string text, int i)
        {
            for (var k = 0; k < _letters.Length; k++)
            {
                var c = _letters[k];
                if (i < text.Length && Search.At(text, i) == c) i++;
                else if (c < Leads[0]) return null; // no Korean
                else if (Pairs.TryGetValue(c, out var pair))
                {
                    if (!HasLead(pair[0], text, i) || !HasLead(pair[1], text, i + 1)) return null;
                    i += 2;
                }
                else if (Leads.Contains(c) && HasLead(c, text, i)) i++;
                else return k == _letters.Length - 1 ? Grown(c, text, i) : null;
            }
            return i;
        }

        static (char Lead, char Vowel, char Tail)? Syllable(char c) =>
            c - FirstSyllable is >= 0 and < Syllables and var n ? (Leads[n / PerLead], Vowels[n % PerLead / PerVowel], Tails[n % PerVowel]) : null;

        static (char Lead, char Vowel, char Tail)? SyllableAt(string text, int i) => i < text.Length ? Syllable(text[i]) : null;

        /// <summary>Whether there is this consonant or a syllable that begins with it.</summary>
        static bool HasLead(char consonant, string text, int i) => i < text.Length && (text[i] == consonant || Syllable(text[i])?.Lead == consonant);

        /// <summary>Where something ends that this syllable can still become with the next keys: "조" is on the way to "좌", "달" to "닭" and "각" to
        /// "가구". Null when it is something else.</summary>
        static int? Grown(char syllable, string text, int i)
        {
            if (Syllable(syllable) is not { } want || SyllableAt(text, i) is not { } have || want.Lead != have.Lead) return null;
            if (want.Tail == ' ') return have.Vowel == want.Vowel || Growing.GetValueOrDefault(want.Vowel)?.Contains(have.Vowel) == true ? i + 1 : null;
            if (have.Vowel != want.Vowel) return null;
            if (have.Tail == want.Tail || Pairs.GetValueOrDefault(have.Tail)?[0] == want.Tail) return i + 1;
            // The last consonant can also be the first one of the next syllable.
            var (stays, goes) = Pairs.TryGetValue(want.Tail, out var pair) ? (pair[0], pair[1]) : (' ', want.Tail);
            return have.Tail == stays && SyllableAt(text, i + 1)?.Lead == goes ? i + 2 : null;
        }
    }
}
