using System.Security.Cryptography;
using System.Text;
using Armchro.Core.Logging;

namespace Armchro.Core.Privacy;

/// <summary>
/// Compiled copy of the filter engine on disk (FilterLists\engine.cache), so a normal start does not parse the
/// 20 MB of list text again. Measured in 0.3.0/0.4.0 development: parsing allocated ~360 MB during startup and the
/// resulting garbage collections paused the interface thread for ~250 ms before the window appeared.
/// <para>
/// The ~270,000 plain host and host+path rules are stored as their ready-made arrays; the remaining rules (options,
/// wildcards, element hiding) are stored as their original lines and parsed again, in their original order, so the
/// loaded engine is identical to a freshly built one (verified by tests and by the benchmark corpus).
/// </para>
/// <para>
/// The cache is used only when its key matches: the exact Armchro.Core build (module version id, so any parser or
/// engine change invalidates it), the cache format, and for every enabled list, in order, its name, category and a
/// SHA-256 of its exact text. The file ends with a SHA-256 of its own contents; a damaged, truncated or mismatching
/// file is ignored and the engine is built from the lists (and the cache written again).
/// </para>
/// </summary>
public static class EngineCache
{
    private const string Magic = "ARMCHRO-FILTER-ENGINE";
    private const int FormatVersion = 1;

    public sealed record ListSource(string Name, FilterCategory Category, string? BuiltInText, string? FilePath);

    /// <summary>Key of the inputs; null when a list file cannot be read (then nothing is cached).</summary>
    public static string? ComputeKey(IReadOnlyList<ListSource> lists)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\n"));
        Add(Magic);
        Add(FormatVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(typeof(EngineCache).Assembly.ManifestModule.ModuleVersionId.ToString());
        foreach (var list in lists)
        {
            Add(list.Name);
            Add(((int)list.Category).ToString(System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                // A list file is hashed as a stream (0.4.1): reading it whole allocated ~20 MB of large-object arrays at
                // every start. The hash is the same.
                byte[] digest;
                if (list.BuiltInText is { } text)
                {
                    digest = SHA256.HashData(Encoding.UTF8.GetBytes(text));
                }
                else
                {
                    using var stream = new FileStream(list.FilePath!, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
                    digest = SHA256.HashData(stream);
                }

                Add(Convert.ToHexString(digest));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static void Save(string path, string key, FilterEngine engine, FilterEngineBuilder.CacheData data)
    {
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write(key);
            writer.Write(data.ListNames.Count);
            for (var i = 0; i < data.ListNames.Count; i++)
            {
                writer.Write(data.ListNames[i]);
                writer.Write(data.ListStats[i].NetworkRules);
                writer.Write(data.ListStats[i].CosmeticRules);
                writer.Write(data.ListStats[i].Unsupported);
                writer.Write((byte)data.ListCategories[i]);
            }

            writer.Write(data.NetworkCount);
            writer.Write(data.CosmeticCount);
            writer.Write(data.UnsupportedCount);
            engine.WriteCompactSets(writer);
            writer.Write(data.Residual.Count);
            foreach (var (listIndex, line) in data.Residual)
            {
                writer.Write(listIndex);
                writer.Write(line);
            }

            writer.Flush();
            stream.Position = 0;
            var digest = SHA256.HashData(stream);
            stream.Position = stream.Length;
            stream.Write(digest);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// The cached engine when the file exists, is intact and matches <paramref name="key"/>.
    /// <para>
    /// 0.4.1: the file is read as a stream and hashed while it is read, instead of being loaded whole (19 MB in one
    /// large-object array at every start) and hashed before reading. Nothing read is used unless the SHA-256 of
    /// everything before the stored digest matches it; a header that names another format or key is rejected at once
    /// (after an Armchro update, without reading the rest). Every length read from the file is checked against the
    /// bytes that remain, so a damaged file cannot make it allocate more than its own size.
    /// </para>
    /// </summary>
    internal static FilterEngine? TryLoad(string path, string key, out IReadOnlyList<FilterEngineBuilder.ListStats> stats)
    {
        stats = Array.Empty<FilterEngineBuilder.ListStats>();
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
            if (file.Length < 64)
            {
                Log.Warn("The compiled filter cache is damaged; the lists are parsed again.");
                return null;
            }

            using var content = new HashingReadStream(file, file.Length - 32);
            using var reader = new BinaryReader(content, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadString() != Magic || reader.ReadInt32() != FormatVersion || reader.ReadString() != key)
            {
                return null; // lists, settings or Armchro changed
            }

            var listCount = CheckedCount(reader, 13); // name (at least 1 byte), three counts and a category per list
            var names = new List<string>(listCount);
            var categories = new List<FilterCategory>(listCount);
            var listStats = new List<FilterEngineBuilder.ListStats>(listCount);
            for (var i = 0; i < listCount; i++)
            {
                names.Add(reader.ReadString());
                listStats.Add(new FilterEngineBuilder.ListStats(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()));
                categories.Add((FilterCategory)reader.ReadByte());
            }

            var network = reader.ReadInt32();
            var cosmetic = reader.ReadInt32();
            var unsupported = reader.ReadInt32();
            var hosts = HostRuleSet.Read(reader);
            var paths = PathRuleSet.Read(reader);
            var residualCount = CheckedCount(reader, 5); // a list index and a string (at least its length byte)
            var residual = new List<(int, string)>(residualCount);
            for (var i = 0; i < residualCount; i++)
            {
                residual.Add((reader.ReadInt32(), reader.ReadString()));
            }

            if (content.Position != content.Length)
            {
                return null;
            }

            // Only now, with everything read: the file must end with the SHA-256 of all of it.
            var digest = content.Finish();
            Span<byte> stored = stackalloc byte[32];
            file.ReadExactly(stored);
            if (!digest.AsSpan().SequenceEqual(stored))
            {
                Log.Warn("The compiled filter cache is damaged; the lists are parsed again.");
                return null;
            }

            stats = listStats;
            return FilterEngineBuilder.FromCache(names, categories, residual, hosts, paths, network, cosmetic, unsupported);
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException or FormatException)
        {
            Log.Warn("The compiled filter cache could not be read; the lists are parsed again.", ex);
            return null;
        }
    }

    /// <summary>A count read from the file whose items (each at least <paramref name="minBytesPerItem"/>) still fit in it.</summary>
    private static int CheckedCount(BinaryReader reader, int minBytesPerItem)
    {
        var count = reader.ReadInt32();
        if (count < 0 || (long)count * minBytesPerItem > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException("Count out of range.");
        }

        return count;
    }

    /// <summary>
    /// Reads the cache file up to its stored digest in 64 KB blocks and hashes every block as it is read, so the
    /// whole content is hashed exactly once without holding it in memory. <see cref="Finish"/> hashes whatever was
    /// not read yet and returns the digest.
    /// </summary>
    private sealed class HashingReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _length;
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(64 * 1024);
        private int _bufferStart;
        private int _bufferEnd;
        private long _filled; // bytes taken from the file (and hashed)
        private long _position; // bytes handed to the reader

        public HashingReadStream(Stream inner, long length)
        {
            _inner = inner;
            _length = length;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> destination)
        {
            if (destination.IsEmpty)
            {
                return 0;
            }

            if (_bufferStart == _bufferEnd && !Fill())
            {
                return 0;
            }

            var n = Math.Min(destination.Length, _bufferEnd - _bufferStart);
            _buffer.AsSpan(_bufferStart, n).CopyTo(destination);
            _bufferStart += n;
            _position += n;
            return n;
        }

        /// <summary>The SHA-256 of all content bytes (the ones not read yet are read and hashed now).</summary>
        public byte[] Finish()
        {
            while (Fill())
            {
                _position += _bufferEnd - _bufferStart;
                _bufferStart = _bufferEnd;
            }

            return _hash.GetHashAndReset();
        }

        private bool Fill()
        {
            var wanted = (int)Math.Min(_buffer.Length, _length - _filled);
            if (wanted <= 0)
            {
                return false;
            }

            var read = _inner.ReadAtLeast(_buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: true);
            _hash.AppendData(_buffer, 0, read);
            _filled += read;
            _bufferStart = 0;
            _bufferEnd = read;
            return true;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
                System.Buffers.ArrayPool<byte>.Shared.Return(_buffer);
            }

            base.Dispose(disposing);
        }
    }
}
