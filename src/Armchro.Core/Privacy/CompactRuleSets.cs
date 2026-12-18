using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Armchro.Core.Privacy;

/// <summary>Array helpers for the compiled filter cache (raw little-endian arrays with a length).</summary>
internal static class CacheArrays
{
    public static void Write<T>(BinaryWriter writer, T[] values)
        where T : unmanaged
    {
        writer.Write(values.Length);
        writer.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    public static T[] Read<T>(BinaryReader reader, int max)
        where T : unmanaged
    {
        var length = reader.ReadInt32();
        var stream = reader.BaseStream;
        if (length < 0 || length > max || (long)length * Unsafe.SizeOf<T>() > stream.Length - stream.Position)
        {
            throw new InvalidDataException("Array length out of range."); // never allocate more than the file holds
        }

        var values = new T[length];
        stream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan())); // BinaryReader reads nothing ahead
        return values;
    }

    /// <summary>Checks that item ends are increasing and inside the character array.</summary>
    public static void CheckEnds(int[] ends, int charCount)
    {
        var previous = 0;
        foreach (var end in ends)
        {
            if (end < previous || end > charCount)
            {
                throw new InvalidDataException("Damaged rule offsets.");
            }

            previous = end;
        }

        if (ends.Length > 0 && ends[^1] != charCount)
        {
            throw new InvalidDataException("Damaged rule offsets.");
        }
    }
}

/// <summary>
/// Plain "||host^" rules and hosts-file entries (about 100,000 with the default lists), stored compactly: host names
/// as one ASCII byte array with an open-addressing hash table instead of a dictionary of strings. Looked up once per
/// host label of every request. Hosts with non-ASCII characters (rare) are kept in an ordinary dictionary.
/// </summary>
internal sealed class HostRuleSet
{
    private readonly byte[] _chars;
    private readonly int[] _ends;
    private readonly byte[] _flags; // bits 0-2: category, bit 3: also blocks documents
    private readonly int[] _lists;
    private readonly int[] _slots; // entry index + 1; 0 = empty
    private readonly int _mask;
    private readonly Dictionary<string, FilterEngine.HostEntry> _nonAscii;
    private readonly Dictionary<string, FilterEngine.HostEntry>.AlternateLookup<ReadOnlySpan<char>> _nonAsciiLookup;

    public HostRuleSet(Dictionary<string, FilterEngine.HostEntry> hosts)
    {
        _nonAscii = new Dictionary<string, FilterEngine.HostEntry>(StringComparer.Ordinal);
        var ascii = new List<KeyValuePair<string, FilterEngine.HostEntry>>(hosts.Count);
        var totalChars = 0;
        foreach (var pair in hosts)
        {
            if (Ascii.IsValid(pair.Key))
            {
                ascii.Add(pair);
                totalChars += pair.Key.Length;
            }
            else
            {
                _nonAscii[pair.Key] = pair.Value;
            }
        }

        _nonAsciiLookup = _nonAscii.GetAlternateLookup<ReadOnlySpan<char>>();
        _chars = new byte[totalChars];
        _ends = new int[ascii.Count];
        _flags = new byte[ascii.Count];
        _lists = new int[ascii.Count];
        var offset = 0;
        for (var i = 0; i < ascii.Count; i++)
        {
            var (host, entry) = (ascii[i].Key, ascii[i].Value);
            Encoding.ASCII.GetBytes(host, _chars.AsSpan(offset));
            offset += host.Length;
            _ends[i] = offset;
            _flags[i] = (byte)((byte)entry.Category | (entry.IncludesDocument ? 8 : 0));
            _lists[i] = entry.ListIndex;
        }

        (_slots, _mask) = BuildSlots(_chars, _ends);
    }

    private HostRuleSet(byte[] chars, int[] ends, byte[] flags, int[] lists, Dictionary<string, FilterEngine.HostEntry> nonAscii)
    {
        _chars = chars;
        _ends = ends;
        _flags = flags;
        _lists = lists;
        _nonAscii = nonAscii;
        _nonAsciiLookup = _nonAscii.GetAlternateLookup<ReadOnlySpan<char>>();
        (_slots, _mask) = BuildSlots(_chars, _ends);
    }

    /// <summary>Hash table over the stored hosts (string hash codes differ per process, so it is always built in memory).</summary>
    private static (int[] Slots, int Mask) BuildSlots(byte[] chars, int[] ends)
    {
        var capacity = 16;
        while (capacity < ends.Length * 2)
        {
            capacity <<= 1;
        }

        var slots = new int[capacity];
        var mask = capacity - 1;
        Span<char> buffer = stackalloc char[512];
        for (var i = 0; i < ends.Length; i++)
        {
            var start = i == 0 ? 0 : ends[i - 1];
            var length = ends[i] - start;
            var host = length <= buffer.Length ? buffer[..length] : new char[length];
            for (var k = 0; k < length; k++)
            {
                host[k] = (char)chars[start + k];
            }

            var slot = string.GetHashCode(host) & mask;
            while (slots[slot] != 0)
            {
                slot = (slot + 1) & mask;
            }

            slots[slot] = i + 1;
        }

        return (slots, mask);
    }

    public void Write(BinaryWriter writer)
    {
        CacheArrays.Write(writer, _chars);
        CacheArrays.Write(writer, _ends);
        CacheArrays.Write(writer, _flags);
        CacheArrays.Write(writer, _lists);
        writer.Write(_nonAscii.Count);
        foreach (var (host, entry) in _nonAscii)
        {
            writer.Write(host);
            writer.Write((byte)entry.Category);
            writer.Write(entry.ListIndex);
            writer.Write(entry.IncludesDocument);
        }
    }

    public static HostRuleSet Read(BinaryReader reader)
    {
        var chars = CacheArrays.Read<byte>(reader, 1 << 28);
        var ends = CacheArrays.Read<int>(reader, 1 << 24);
        var flags = CacheArrays.Read<byte>(reader, ends.Length);
        var lists = CacheArrays.Read<int>(reader, ends.Length);
        if (flags.Length != ends.Length || lists.Length != ends.Length || flags.Any(f => (f & 7) > (int)FilterCategory.Custom || f > 15))
        {
            throw new InvalidDataException("Damaged host rules.");
        }

        CacheArrays.CheckEnds(ends, chars.Length);
        var nonAscii = new Dictionary<string, FilterEngine.HostEntry>(StringComparer.Ordinal);
        var count = reader.ReadInt32();
        for (var i = 0; i < count; i++)
        {
            nonAscii[reader.ReadString()] = new FilterEngine.HostEntry((FilterCategory)reader.ReadByte(), reader.ReadInt32(), reader.ReadBoolean());
        }

        return new HostRuleSet(chars, ends, flags, lists, nonAscii);
    }

    public int Count => _ends.Length + _nonAscii.Count;

    /// <summary>Approximate memory used by the arrays (diagnostics).</summary>
    public long Bytes => _chars.Length + (_ends.Length * 9L) + (_slots.Length * 4L);

    /// <summary>
    /// Collects host rules straight into the arrays of a <see cref="HostRuleSet"/>, without a string or dictionary entry
    /// per host (0.4.1: the parse without a compiled cache allocated ~380 MB, much of it for such intermediate objects).
    /// Entries keep the order in which their host was first added, and setting an existing host replaces its entry in
    /// place, exactly like the dictionary it replaces. Hosts must already be lower case.
    /// </summary>
    internal sealed class Builder
    {
        private byte[] _chars = new byte[1 << 16];
        private int _charCount;
        private int[] _ends = new int[4096];
        private byte[] _flags = new byte[4096];
        private int[] _lists = new int[4096];
        private int[] _hashes = new int[4096];
        private int _count;
        private int[] _slots = new int[8192]; // entry index + 1; 0 = empty
        private readonly Dictionary<string, FilterEngine.HostEntry> _nonAscii = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FilterEngine.HostEntry>.AlternateLookup<ReadOnlySpan<char>> _nonAsciiLookup;

        public Builder()
        {
            _nonAsciiLookup = _nonAscii.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        public int Count => _count + _nonAscii.Count;

        public bool TryGet(ReadOnlySpan<char> host, out FilterEngine.HostEntry entry)
        {
            if (!Ascii.IsValid(host))
            {
                return _nonAsciiLookup.TryGetValue(host, out entry);
            }

            var index = Find(host, string.GetHashCode(host), out _);
            if (index < 0)
            {
                entry = default;
                return false;
            }

            entry = new FilterEngine.HostEntry((FilterCategory)(_flags[index] & 7), _lists[index], (_flags[index] & 8) != 0);
            return true;
        }

        public void Set(ReadOnlySpan<char> host, FilterEngine.HostEntry entry)
        {
            if (!Ascii.IsValid(host))
            {
                    _nonAsciiLookup[host] = entry; // replaces in place, or adds (the only string this builder creates)
                return;
            }

            var flags = (byte)((byte)entry.Category | (entry.IncludesDocument ? 8 : 0));
            var hash = string.GetHashCode(host);
            var index = Find(host, hash, out var slot);
            if (index >= 0)
            {
                _flags[index] = flags;
                _lists[index] = entry.ListIndex;
                return;
            }

            if (_count == _ends.Length)
            {
                var capacity = _ends.Length * 2;
                Array.Resize(ref _ends, capacity);
                Array.Resize(ref _flags, capacity);
                Array.Resize(ref _lists, capacity);
                Array.Resize(ref _hashes, capacity);
            }

            if (_charCount + host.Length > _chars.Length)
            {
                Array.Resize(ref _chars, Math.Max(_chars.Length * 2, _charCount + host.Length));
            }

            for (var i = 0; i < host.Length; i++)
            {
                _chars[_charCount + i] = (byte)host[i];
            }

            _charCount += host.Length;
            _ends[_count] = _charCount;
            _flags[_count] = flags;
            _lists[_count] = entry.ListIndex;
            _hashes[_count] = hash;
            _slots[slot] = ++_count;
            if (_count * 2 > _slots.Length)
            {
                Rehash();
            }
        }

        /// <summary>Creates the rule set; the builder must not be used afterwards.</summary>
        public HostRuleSet ToSet()
            => new(_chars.AsSpan(0, _charCount).ToArray(), _ends.AsSpan(0, _count).ToArray(), _flags.AsSpan(0, _count).ToArray(),
                _lists.AsSpan(0, _count).ToArray(), _nonAscii);

        /// <returns>The entry index, or -1 with the free slot where it would go.</returns>
        private int Find(ReadOnlySpan<char> host, int hash, out int slot)
        {
            var mask = _slots.Length - 1;
            slot = hash & mask;
            while (true)
            {
                var index = _slots[slot] - 1;
                if (index < 0)
                {
                    return -1;
                }

                var start = index == 0 ? 0 : _ends[index - 1];
                if (_hashes[index] == hash && _ends[index] - start == host.Length && EqualsAscii(_chars.AsSpan(start, host.Length), host))
                {
                    return index;
                }

                slot = (slot + 1) & mask;
            }
        }

        private void Rehash()
        {
            _slots = new int[_slots.Length * 2];
            var mask = _slots.Length - 1;
            for (var i = 0; i < _count; i++)
            {
                var slot = _hashes[i] & mask;
                while (_slots[slot] != 0)
                {
                    slot = (slot + 1) & mask;
                }

                _slots[slot] = i + 1;
            }
        }
    }

    public bool TryGet(ReadOnlySpan<char> host, out FilterEngine.HostEntry entry)
    {
        if (!Ascii.IsValid(host))
        {
            return _nonAsciiLookup.TryGetValue(host, out entry);
        }

        var slot = string.GetHashCode(host) & _mask;
        while (true)
        {
            var index = _slots[slot] - 1;
            if (index < 0)
            {
                entry = default;
                return false;
            }

            var start = index == 0 ? 0 : _ends[index - 1];
            if (_ends[index] - start == host.Length && EqualsAscii(_chars.AsSpan(start, host.Length), host))
            {
                var flags = _flags[index];
                entry = new FilterEngine.HostEntry((FilterCategory)(flags & 7), _lists[index], (flags & 8) != 0);
                return true;
            }

            slot = (slot + 1) & _mask;
        }
    }

    internal static bool EqualsAscii(ReadOnlySpan<byte> stored, ReadOnlySpan<char> value)
    {
        for (var i = 0; i < stored.Length; i++)
        {
            if (stored[i] != value[i])
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Plain "||host/path" rules without options (most of the URLhaus malware list: 160,000 rules, 68,000 of them under
/// raw.githubusercontent.com and 58,000 under github.com). The rules of a host are sorted by path, so the rules whose
/// path is a prefix of a request's path are found by binary search instead of comparing every rule of the host
/// (0.3.0 compared up to 68,000 rules for each request to GitHub). Paths are stored as one ASCII byte array.
/// When several rules match, the one added first wins, exactly as before (same list, category and rule text).
/// </summary>
internal sealed class PathRuleSet
{
    private const byte DocumentFlag = 8;
    private const byte TrailingSeparatorFlag = 16;
    private const byte EndAnchorFlag = 32;

    private readonly byte[] _chars;
    private readonly int[] _ends;
    private readonly int[] _order; // order in which the rules were added (the first matching rule wins)
    private readonly byte[] _flags; // bits 0-2: category, 3: document, 4: trailing separator, 5: end anchor
    private readonly int[] _lists;
    private readonly Dictionary<string, (int First, int Count)> _hosts;
    private readonly Dictionary<string, (int First, int Count)>.AlternateLookup<ReadOnlySpan<char>> _hostLookup;

    public readonly record struct Rule(string Host, string Path, FilterCategory Category, int ListIndex, bool IncludesDocument, bool TrailingSeparator, bool EndAnchor, int Order);

    /// <param name="rules">Rules with ASCII paths, in the order they were added.</param>
    public PathRuleSet(List<Rule> rules)
    {
        var sorted = rules
            .OrderBy(r => r.Host, StringComparer.Ordinal)
            .ThenBy(r => r.Path, StringComparer.Ordinal)
            .ThenBy(r => r.Order)
            .ToList();
        _chars = new byte[sorted.Sum(r => r.Path.Length)];
        _ends = new int[sorted.Count];
        _order = new int[sorted.Count];
        _flags = new byte[sorted.Count];
        _lists = new int[sorted.Count];
        _hosts = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var offset = 0;
        for (var i = 0; i < sorted.Count; i++)
        {
            var r = sorted[i];
            Encoding.ASCII.GetBytes(r.Path, _chars.AsSpan(offset));
            offset += r.Path.Length;
            _ends[i] = offset;
            _order[i] = r.Order;
            _lists[i] = r.ListIndex;
            _flags[i] = (byte)((byte)r.Category | (r.IncludesDocument ? DocumentFlag : 0) | (r.TrailingSeparator ? TrailingSeparatorFlag : 0) | (r.EndAnchor ? EndAnchorFlag : 0));
            if (_hosts.TryGetValue(r.Host, out var range))
            {
                _hosts[r.Host] = (range.First, range.Count + 1);
            }
            else
            {
                _hosts[r.Host] = (i, 1);
            }
        }

        _hostLookup = _hosts.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>
    /// Collects host+path rules straight into byte arrays, with one string per host instead of a host string, a path
    /// string and a rule record per rule (0.4.1). <see cref="ToSet"/> sorts them exactly like the
    /// <see cref="PathRuleSet(List{Rule})"/> constructor: by host and path (ordinal) and then by the order of adding.
    /// </summary>
    internal sealed class Builder
    {
        private readonly Dictionary<string, int> _hostIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _hostLookup;
        private readonly List<string> _hostNames = new();
        private byte[] _chars = new byte[1 << 16];
        private int _charCount;
        private int[] _hosts = new int[4096];
        private int[] _ends = new int[4096];
        private byte[] _flags = new byte[4096];
        private int[] _lists = new int[4096];
        private int _count;

        public Builder()
        {
            _hostLookup = _hostIds.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        public int Count => _count;

        /// <summary>Adds a rule; <paramref name="host"/> and <paramref name="path"/> are ASCII and are stored in lower case.</summary>
        public void Add(ReadOnlySpan<char> host, ReadOnlySpan<char> path, FilterCategory category, int listIndex, bool includesDocument, bool trailingSeparator, bool endAnchor)
        {
            Span<char> lower = host.Length <= 256 ? stackalloc char[host.Length] : new char[host.Length];
            host.ToLowerInvariant(lower); // ASCII: the same as the lower-casing of the rule text it replaces
            if (!_hostLookup.TryGetValue(lower, out var hostId))
            {
                hostId = _hostNames.Count;
                var name = lower.ToString();
                _hostNames.Add(name);
                _hostIds.Add(name, hostId);
            }

            if (_count == _ends.Length)
            {
                var capacity = _ends.Length * 2;
                Array.Resize(ref _hosts, capacity);
                Array.Resize(ref _ends, capacity);
                Array.Resize(ref _flags, capacity);
                Array.Resize(ref _lists, capacity);
            }

            if (_charCount + path.Length > _chars.Length)
            {
                Array.Resize(ref _chars, Math.Max(_chars.Length * 2, _charCount + path.Length));
            }

            for (var i = 0; i < path.Length; i++)
            {
                var c = path[i];
                _chars[_charCount + i] = (byte)(c is >= 'A' and <= 'Z' ? c + 32 : c);
            }

            _charCount += path.Length;
            _hosts[_count] = hostId;
            _ends[_count] = _charCount;
            _flags[_count] = (byte)((byte)category | (includesDocument ? DocumentFlag : 0) | (trailingSeparator ? TrailingSeparatorFlag : 0) | (endAnchor ? EndAnchorFlag : 0));
            _lists[_count] = listIndex;
            _count++;
        }

        /// <summary>Creates the rule set; the builder must not be used afterwards.</summary>
        public PathRuleSet ToSet()
        {
            // Host order: ordinal, like OrderBy(r => r.Host, StringComparer.Ordinal).
            var names = _hostNames.ToArray();
            var byName = new int[names.Length];
            for (var i = 0; i < byName.Length; i++)
            {
                byName[i] = i;
            }

            Array.Sort(names, byName, StringComparer.Ordinal);
            var rank = new int[names.Length];
            for (var i = 0; i < byName.Length; i++)
            {
                rank[byName[i]] = i;
            }

            // Rule order: host, then path (ordinal; the same as string ordinal order for ASCII), then the order of adding.
            var sorted = new int[_count];
            for (var i = 0; i < sorted.Length; i++)
            {
                sorted[i] = i;
            }

            var hosts = _hosts;
            var chars = _chars;
            var ends = _ends;
            Array.Sort(sorted, (a, b) =>
            {
                var byHost = rank[hosts[a]].CompareTo(rank[hosts[b]]);
                if (byHost != 0)
                {
                    return byHost;
                }

                var startA = a == 0 ? 0 : ends[a - 1];
                var startB = b == 0 ? 0 : ends[b - 1];
                var byPath = chars.AsSpan(startA, ends[a] - startA).SequenceCompareTo(chars.AsSpan(startB, ends[b] - startB));
                return byPath != 0 ? byPath : a.CompareTo(b);
            });

            var outChars = new byte[_charCount];
            var outEnds = new int[_count];
            var outOrder = new int[_count];
            var outFlags = new byte[_count];
            var outLists = new int[_count];
            var outHosts = new Dictionary<string, (int First, int Count)>(names.Length, StringComparer.Ordinal);
            var offset = 0;
            for (var i = 0; i < sorted.Length; i++)
            {
                var rule = sorted[i];
                var start = rule == 0 ? 0 : ends[rule - 1];
                var length = ends[rule] - start;
                chars.AsSpan(start, length).CopyTo(outChars.AsSpan(offset));
                offset += length;
                outEnds[i] = offset;
                outOrder[i] = rule;
                outFlags[i] = _flags[rule];
                outLists[i] = _lists[rule];
                var host = _hostNames[hosts[rule]];
                outHosts[host] = outHosts.TryGetValue(host, out var range) ? (range.First, range.Count + 1) : (i, 1);
            }

            return new PathRuleSet(outChars, outEnds, outOrder, outFlags, outLists, outHosts);
        }
    }

    private PathRuleSet(byte[] chars, int[] ends, int[] order, byte[] flags, int[] lists, Dictionary<string, (int First, int Count)> hosts)
    {
        _chars = chars;
        _ends = ends;
        _order = order;
        _flags = flags;
        _lists = lists;
        _hosts = hosts;
        _hostLookup = _hosts.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public void Write(BinaryWriter writer)
    {
        CacheArrays.Write(writer, _chars);
        CacheArrays.Write(writer, _ends);
        CacheArrays.Write(writer, _order);
        CacheArrays.Write(writer, _flags);
        CacheArrays.Write(writer, _lists);
        writer.Write(_hosts.Count);
        foreach (var (host, (first, count)) in _hosts)
        {
            writer.Write(host);
            writer.Write(first);
            writer.Write(count);
        }
    }

    public static PathRuleSet Read(BinaryReader reader)
    {
        var chars = CacheArrays.Read<byte>(reader, 1 << 28);
        var ends = CacheArrays.Read<int>(reader, 1 << 24);
        var order = CacheArrays.Read<int>(reader, ends.Length);
        var flags = CacheArrays.Read<byte>(reader, ends.Length);
        var lists = CacheArrays.Read<int>(reader, ends.Length);
        if (order.Length != ends.Length || flags.Length != ends.Length || lists.Length != ends.Length || flags.Any(f => (f & 7) > (int)FilterCategory.Custom || f > 63))
        {
            throw new InvalidDataException("Damaged path rules.");
        }

        CacheArrays.CheckEnds(ends, chars.Length);
        var hosts = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var count = reader.ReadInt32();
        for (var i = 0; i < count; i++)
        {
            var host = reader.ReadString();
            var first = reader.ReadInt32();
            var length = reader.ReadInt32();
            if (first < 0 || length <= 0 || first + length > ends.Length)
            {
                throw new InvalidDataException("Damaged path rule hosts.");
            }

            hosts[host] = (first, length);
        }

        return new PathRuleSet(chars, ends, order, flags, lists, hosts);
    }

    public int Count => _ends.Length;

    public int HostCount => _hosts.Count;

    public long Bytes => _chars.Length + (_ends.Length * 13L);

    public bool HasHost(ReadOnlySpan<char> host) => _hostLookup.ContainsKey(host);

    /// <summary>The first-added rule of <paramref name="host"/> that matches; -1 when none does.</summary>
    public int Find(ReadOnlySpan<char> host, string lowerUrl, int hostEnd, CategoryMask enabled, ResourceType type)
    {
        if (!_hostLookup.TryGetValue(host, out var range))
        {
            return -1;
        }

        var query = lowerUrl.AsSpan(hostEnd);
        var end = range.First + range.Count;
        var best = -1;
        var length = query.Length;
        while (length > 0)
        {
            var q = query[..length];
            var index = UpperBound(range.First, end, q) - 1; // last rule whose path is <= q
            if (index < range.First)
            {
                break;
            }

            var path = Path(index);
            var common = CommonPrefix(path, q);
            if (common < path.Length)
            {
                // Every rule whose path is a prefix of q sorts between that path and q, so it is also a prefix of
                // both: only paths no longer than the common part are left.
                length = common;
                continue;
            }

            // The path is a prefix of the request: check it and the other rules with the same path.
            for (var i = index; i >= range.First && (i == index || SamePath(i, index)); i--)
            {
                if (Matches(i, lowerUrl, hostEnd, enabled, type) && (best < 0 || _order[i] < _order[best]))
                {
                    best = i;
                }
            }

            length = path.Length - 1;
        }

        return best;
    }

    public FilterCategory Category(int rule) => (FilterCategory)(_flags[rule] & 7);

    public int ListIndex(int rule) => _lists[rule];

    /// <summary>The position in which the rule was added (tests).</summary>
    public int Order(int rule) => _order[rule];

    public string Describe(int rule, ReadOnlySpan<char> host)
        => "||" + host.ToString() + Encoding.ASCII.GetString(Path(rule)) + ((_flags[rule] & TrailingSeparatorFlag) != 0 ? "^" : string.Empty)
           + ((_flags[rule] & EndAnchorFlag) != 0 ? "|" : string.Empty);

    private ReadOnlySpan<byte> Path(int rule)
    {
        var start = rule == 0 ? 0 : _ends[rule - 1];
        return _chars.AsSpan(start, _ends[rule] - start);
    }

    private bool SamePath(int a, int b) => Path(a).SequenceEqual(Path(b));

    /// <summary>Same conditions as before: category enabled, documents only for document rules, separator and end anchor.</summary>
    private bool Matches(int rule, string lowerUrl, int hostEnd, CategoryMask enabled, ResourceType type)
    {
        var flags = _flags[rule];
        if ((enabled & ((FilterCategory)(flags & 7)).ToMask()) == 0 || (type == ResourceType.Document && (flags & DocumentFlag) == 0))
        {
            return false;
        }

        var end = hostEnd + Path(rule).Length; // the path itself is a prefix of the request (checked by the caller)
        var trailing = (flags & TrailingSeparatorFlag) != 0;
        if ((flags & EndAnchorFlag) != 0)
        {
            return end == lowerUrl.Length || (trailing && end == lowerUrl.Length - 1 && PatternMatcher.IsSeparator(lowerUrl[end]));
        }

        return !trailing || end == lowerUrl.Length || PatternMatcher.IsSeparator(lowerUrl[end]);
    }

    private int UpperBound(int low, int high, ReadOnlySpan<char> q)
    {
        while (low < high)
        {
            var mid = (low + high) >>> 1;
            if (Compare(Path(mid), q) <= 0)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    /// <summary>Ordinal comparison of an ASCII path with request characters (UTF-16 code units, like string.CompareOrdinal).</summary>
    private static int Compare(ReadOnlySpan<byte> path, ReadOnlySpan<char> q)
    {
        var n = Math.Min(path.Length, q.Length);
        for (var i = 0; i < n; i++)
        {
            var diff = path[i] - q[i];
            if (diff != 0)
            {
                return diff;
            }
        }

        return path.Length - q.Length;
    }

    private static int CommonPrefix(ReadOnlySpan<byte> path, ReadOnlySpan<char> q)
    {
        var n = Math.Min(path.Length, q.Length);
        var i = 0;
        while (i < n && path[i] == q[i])
        {
            i++;
        }

        return i;
    }
}
