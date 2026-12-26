using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nearclip.Core;

/// <summary>Something that has to be done on the disk.</summary>
/// <param name="Deletes">A file goes that nothing is in any more. That comes last, when what was in it is safely in another one.</param>
/// <param name="Do">For the queue of the files.</param>
/// <param name="Again">It did not work: it stays to be done. For the queue of the node.</param>
internal sealed record DiskChange(bool Deletes, Action Do, Action Again);

/// <summary>Things with an id that are on the disk in pieces, so that a change of one of them writes only the few that are in the same file (DESIGN.md §11.2). New ones go into the
/// last piece until that is full. For the queue of the node, which hands the writing to another one.</summary>
/// <param name="most">So many things are in one piece.</param>
/// <param name="sizeOf">About how many bytes a thing takes there.</param>
/// <param name="read">The things in a file. For any thread, like <paramref name="write"/>.</param>
internal sealed class Pieces<T>(string folder, LocalVault vault, int most, Func<T, string> idOf, Func<T, int> sizeOf, Func<byte[], IEnumerable<T>> read, Func<IReadOnlyList<T>, byte[]> write)
    where T : class
{
    const int MostBytes = 64 * 1024;

    sealed class Piece(int number)
    {
        public int Number { get; } = number;
        public OrderedDictionary<string, T> Things { get; } = [];
        public int Bytes { get; set; }
    }

    readonly Dictionary<string, Piece> _where = new();
    readonly HashSet<Piece> _changed = [];
    Piece _last = new(1);

    string PathOf(Piece piece) => PathOf(piece.Number);
    string PathOf(int number) => Path.Combine(folder, FormattableString.Invariant($"{number}.json"));

    public int Count => _where.Count;
    /// <summary>In the order in which they came.</summary>
    public IEnumerable<T> All => _where.Values.Distinct().OrderBy(p => p.Number).SelectMany(p => p.Things.Values);
    public bool Has(string id) => _where.ContainsKey(id);
    public T? Get(string id) => _where.TryGetValue(id, out var piece) ? piece.Things[id] : null;

    /// <summary>Reads what is there. False: a piece is damaged. That costs nothing but what is in it, and its file stays.</summary>
    public bool Load()
    {
        Directory.CreateDirectory(folder);
        var numbers = Directory.EnumerateFiles(folder, "*.json").Select(p => int.TryParse(Path.GetFileNameWithoutExtension(p), out var n) ? n : 0).Where(n => n > 0).Order().ToArray();
        var contents = new List<T>?[numbers.Length];
        try
        {
            Parallel.For(0, numbers.Length, i =>
            {
                try { contents[i] = read(vault.Read(PathOf(numbers[i]))).ToList(); }
                catch (Exception e) when (e is CryptographicException or JsonException) { }
            });
        }
        // One that cannot be opened now is no reason to go on without it.
        catch (AggregateException e) { ExceptionDispatchInfo.Throw(e.InnerException!); }
        var pieces = new List<Piece>();
        foreach (var (number, things) in numbers.Zip(contents))
        {
            if (things is null) continue;
            var piece = new Piece(number);
            pieces.Add(piece);
            foreach (var thing in things)
            {
                // Nearclip was ended when it had put it into another piece, and before it took it out of this one.
                if (!_where.TryAdd(idOf(thing), piece)) _changed.Add(piece);
                else Set(piece, thing);
            }
        }
        _last = pieces.Count > 0 && pieces[^1].Number == numbers[^1] ? pieces[^1] : new(numbers.LastOrDefault() + 1);
        // What is kept for years would be alone in its piece in the end.
        foreach (var piece in pieces.Where(p => p != _last && p.Things.Count < most / 4 && p.Bytes < MostBytes / 4))
            foreach (var thing in piece.Things.Values.ToList())
            {
                Remove(idOf(thing));
                Put(thing);
            }
        return !contents.Contains(null);
    }

    /// <summary>Adds a thing, or puts it in place of the one with its id.</summary>
    public void Put(T thing)
    {
        if (!_where.TryGetValue(idOf(thing), out var piece))
        {
            if (_last.Things.Count >= most || _last.Bytes >= MostBytes) _last = new(_last.Number + 1);
            _where[idOf(thing)] = piece = _last;
        }
        Set(piece, thing);
        _changed.Add(piece);
    }

    void Set(Piece piece, T thing)
    {
        piece.Bytes += sizeOf(thing) - (piece.Things.TryGetValue(idOf(thing), out var old) ? sizeOf(old) : 0);
        piece.Things[idOf(thing)] = thing;
    }

    public bool Remove(string id)
    {
        if (!_where.Remove(id, out var piece)) return false;
        piece.Bytes -= sizeOf(piece.Things[id]);
        piece.Things.Remove(id);
        _changed.Add(piece);
        return true;
    }

    /// <summary>What has to be written since the last time. The things themselves never change, so another thread can have them.</summary>
    public List<DiskChange> TakeChanges()
    {
        var changes = _changed.Select(piece =>
        {
            var (path, things) = (PathOf(piece), piece.Things.Values.ToArray());
            return new DiskChange(things.Length == 0, () =>
            {
                if (things.Length == 0) File.Delete(path);
                else vault.Write(path, write(things), lasting: true);
            }, () => _changed.Add(piece));
        }).ToList();
        _changed.Clear();
        return changes;
    }
}
