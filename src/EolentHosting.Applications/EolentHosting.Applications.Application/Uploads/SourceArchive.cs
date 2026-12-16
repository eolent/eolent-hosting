using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;

namespace EolentHosting.Applications.Application.Uploads;

/// <summary>What an archive may hold.</summary>
/// <param name="UnpackedBytes">The most bytes it may unpack to, headers included.</param>
/// <param name="Entries">The most files and folders.</param>
public sealed record ArchiveLimits(long UnpackedBytes, int Entries = ArchiveLimits.DefaultEntries)
{
    /// <summary>The limit of U2.</summary>
    public const int DefaultEntries = 50_000;
}

/// <summary>One file of an archive.</summary>
/// <param name="Path">The path from the root of the archive: relative, with <c>/</c>, without <c>.</c> or <c>..</c>.</param>
/// <param name="Length">The size.</param>
/// <param name="Content">The content; readable until the next file is asked for.</param>
public sealed record ArchiveFile(string Path, long Length, Stream Content);

/// <summary>
/// Reads a <c>.tar.gz</c> as hostile data (U2). Every file it returns has a safe path, and everything else is a refusal: the reader has no mode without the checks.
/// What unpacks an upload for a build must use this reader too, so that the two can never see a different archive.
/// </summary>
/// <remarks>
/// Not <c>System.Formats.Tar</c>: that reader allocates what the header of an extended attribute asks for, up to 2 GB, before any limit of ours could apply.
/// This one knows only what a source archive needs (files, folders, and the long names of the PAX and GNU formats).
/// </remarks>
public static class SourceArchive
{
    private const int Block = 512;
    private const int MaxNameData = 1024 * 1024;
    private const int MaxPath = 1024;
    private const int MaxSegmentBytes = 255;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>The files, in the order of the archive.</summary>
    public static async IAsyncEnumerable<ArchiveFile> ReadAsync(Stream compressed, ArchiveLimits limits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(compressed);
        ArgumentNullException.ThrowIfNull(limits);
        await using var unpacked = new Unpacked(compressed, limits.UnpackedBytes);
        var header = new byte[Block];
        var paths = new Paths();
        var entries = 0;
        string? longName = null;
        long? longSize = null;
        while (true)
        {
            await unpacked.FillAsync(header, cancellationToken).ConfigureAwait(false);
            if (header.All(static b => b == 0))
            {
                // The end mark. An archive that was cut off has none.
                if (longName is not null || longSize is not null)
                {
                    throw Broken();
                }

                yield break;
            }

            // Every header counts, also those that only describe the next one: an archive of nothing but them is as much work.
            if (++entries > limits.Entries * 2)
            {
                throw UploadErrors.Refused(UploadErrors.TooManyEntries, ("max", limits.Entries));
            }

            CheckSum(header);
            var type = (char)header[156];
            var size = Number(header.AsSpan(124, 12));
            switch (type)
            {
                case 'x':
                    var attributes = Attributes(await NameDataAsync(unpacked, size, cancellationToken).ConfigureAwait(false));
                    longName = attributes.GetValueOrDefault("path") ?? longName;
                    longSize = attributes.TryGetValue("size", out var text) ? Decimal(text) : longSize;
                    continue;
                case 'g':
                    // Applies to all that follows. `git archive` writes a comment; a name or size for every file makes no sense.
                    if (Attributes(await NameDataAsync(unpacked, size, cancellationToken).ConfigureAwait(false)).Keys.Any(static k => k is "path" or "size"))
                    {
                        throw Broken();
                    }

                    continue;
                case 'L':
                    longName = Text(await NameDataAsync(unpacked, size, cancellationToken).ConfigureAwait(false));
                    continue;
            }

            var name = longName ?? Name(header);
            size = longSize ?? size;
            (longName, longSize) = (null, null);
            if (type is not ('0' or '\0' or '5'))
            {
                throw UploadErrors.RefusedAt(UploadErrors.NotAFile, name);
            }

            if (++paths.Entries > limits.Entries)
            {
                throw UploadErrors.Refused(UploadErrors.TooManyEntries, ("max", limits.Entries));
            }

            // Old archives mark a folder only by the slash at the end of its name.
            var folder = type == '5' || name.EndsWith('/');
            var path = Safe(name, folder);
            if (folder)
            {
                if (size != 0)
                {
                    throw Broken();
                }

                if (path.Length > 0)
                {
                    paths.AddFolder(path);
                }

                continue;
            }

            paths.AddFile(path);
            var content = new Content(unpacked, size);
            yield return new ArchiveFile(path, size, content);
            await content.SkipAsync(cancellationToken).ConfigureAwait(false);
            await unpacked.SkipAsync((Block - (size % Block)) % Block, cancellationToken).ConfigureAwait(false);
        }
    }

    private static EolentException Broken() => UploadErrors.Refused(UploadErrors.NotAnArchive);

    private static void CheckSum(byte[] header)
    {
        var sum = 0;
        for (var i = 0; i < Block; i++)
        {
            sum += i is >= 148 and < 156 ? ' ' : header[i];
        }

        if (Number(header.AsSpan(148, 8)) != sum)
        {
            throw Broken();
        }
    }

    // Octal digits, or (GNU, for large values) a number in binary marked by the first bit.
    private static long Number(ReadOnlySpan<byte> field)
    {
        if (field[0] == 0x80)
        {
            return BinaryPrimitives.ReadInt64BigEndian(field[^8..]) is var big && big >= 0 && field[1..^8].IndexOfAnyExcept((byte)0) < 0 ? big : throw Broken();
        }

        var digits = field.Trim(" \0"u8);
        long value = 0;
        foreach (var digit in digits)
        {
            value = digit is >= (byte)'0' and <= (byte)'7' ? (value * 8) + (digit - '0') : throw Broken();
        }

        return value;
    }

    private static long Decimal(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : throw Broken();

    private static string Name(byte[] header)
    {
        var name = Text(header.AsSpan(0, 100));
        // Only the POSIX format has a prefix; GNU keeps other things in that place.
        var prefix = header.AsSpan(257, 6).SequenceEqual("ustar\0"u8) ? Text(header.AsSpan(345, 155)) : string.Empty;
        return prefix.Length == 0 ? name : prefix + "/" + name;
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        try
        {
            return Utf8.GetString(end < 0 ? bytes : bytes[..end]);
        }
        catch (DecoderFallbackException)
        {
            throw UploadErrors.RefusedAt(UploadErrors.UnsafePath, Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]));
        }
    }

    private static async Task<byte[]> NameDataAsync(Unpacked unpacked, long size, CancellationToken cancellationToken)
    {
        if (size > MaxNameData)
        {
            throw Broken();
        }

        var data = new byte[size];
        await unpacked.FillAsync(data, cancellationToken).ConfigureAwait(false);
        await unpacked.SkipAsync((Block - (size % Block)) % Block, cancellationToken).ConfigureAwait(false);
        return data;
    }

    // Records of the form "<length> <key>=<value>\n", the length being that of the whole record. Only the keys that matter are decoded; the others may hold anything.
    private static Dictionary<string, string> Attributes(byte[] data)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var rest = data.AsSpan(); rest.Length > 0;)
        {
            var space = rest.IndexOf((byte)' ');
            if (space is < 1 or > 9)
            {
                throw Broken();
            }

            var length = Decimal(Encoding.ASCII.GetString(rest[..space]));
            if (length <= space + 1 || length > rest.Length || rest[(int)length - 1] != '\n')
            {
                throw Broken();
            }

            var record = rest[(space + 1)..((int)length - 1)];
            var equals = record.IndexOf((byte)'=');
            if (equals < 1)
            {
                throw Broken();
            }

            var key = Encoding.ASCII.GetString(record[..equals]);
            if (key.StartsWith("GNU.sparse.", StringComparison.Ordinal))
            {
                // Such a file's size and content are not what its header says.
                throw Broken();
            }

            if (key is "path" or "size")
            {
                var value = record[(equals + 1)..];
                // Text() stops at a zero byte as a name in a header does; here the name goes on after it.
                found[key] = value.Contains((byte)0) ? throw UploadErrors.RefusedAt(UploadErrors.UnsafePath, Encoding.Latin1.GetString(value)) : Text(value);
            }

            rest = rest[(int)length..];
        }

        return found;
    }

    private static string Safe(string name, bool folder)
    {
        var path = name;
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        if (folder)
        {
            path = path.TrimEnd('/');
            if (path is "" or ".")
            {
                // The root itself, which `tar .` writes first; "/" is not it.
                return name.StartsWith('/') ? throw UploadErrors.RefusedAt(UploadErrors.UnsafePath, name) : string.Empty;
            }
        }

        // A backslash and a colon mean something on Windows, where a developer may unpack an exported source.
        var safe = path.Length is > 0 and <= MaxPath
            && !path.Any(static c => char.IsControl(c) || c is '\\' or ':')
            && path.Split('/').All(static s => s is not ("" or "." or "..") && Encoding.UTF8.GetByteCount(s) <= MaxSegmentBytes);
        return safe ? path : throw UploadErrors.RefusedAt(UploadErrors.UnsafePath, name);
    }

    // Which paths there are, without regard to case, because two files that differ only in case become one on a developer's Mac or Windows: a file twice, or a file that is a folder elsewhere, would mean something different to each program that unpacks it.
    private sealed class Paths
    {
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);

        public int Entries { get; set; }

        public void AddFile(string path)
        {
            AddParents(path);
            if (_folders.Contains(path) || !_files.Add(path))
            {
                throw UploadErrors.RefusedAt(UploadErrors.DuplicatePath, path);
            }
        }

        public void AddFolder(string path)
        {
            AddParents(path);
            if (_files.Contains(path))
            {
                throw UploadErrors.RefusedAt(UploadErrors.DuplicatePath, path);
            }

            _folders.Add(path);
        }

        private void AddParents(string path)
        {
            for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            {
                var parent = path[..slash];
                if (_files.Contains(parent))
                {
                    throw UploadErrors.RefusedAt(UploadErrors.DuplicatePath, parent);
                }

                // Known folders have their parents already.
                if (!_folders.Add(parent))
                {
                    return;
                }
            }
        }
    }

    // The unpacked bytes, counted as they come: what the archive says about its size does not matter.
    private sealed class Unpacked(Stream compressed, long limit) : IAsyncDisposable
    {
        private readonly GZipStream _gzip = new(compressed, CompressionMode.Decompress, leaveOpen: true);
        private readonly byte[] _skipped = new byte[81_920];
        private long _read;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            int count;
            try
            {
                count = await _gzip.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                throw Broken();
            }

            if (count == 0 && buffer.Length > 0)
            {
                throw Broken();
            }

            _read += count;
            return _read <= limit ? count : throw UploadErrors.Refused(UploadErrors.UnpackedTooLarge, ("maxMegabytes", limit / (1024 * 1024)));
        }

        public async Task FillAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            while (buffer.Length > 0)
            {
                buffer = buffer[await ReadAsync(buffer, cancellationToken).ConfigureAwait(false)..];
            }
        }

        public async Task SkipAsync(long count, CancellationToken cancellationToken)
        {
            while (count > 0)
            {
                count -= await ReadAsync(_skipped.AsMemory(0, (int)Math.Min(count, _skipped.Length)), cancellationToken).ConfigureAwait(false);
            }
        }

        public ValueTask DisposeAsync() => _gzip.DisposeAsync();
    }

    // One file's part of the unpacked bytes.
    private sealed class Content(Unpacked unpacked, long length) : Stream
    {
        private readonly long _length = length;
        private long _left = length;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position
        {
            get => _length - _left;
            set => throw new NotSupportedException();
        }

        public async Task SkipAsync(CancellationToken cancellationToken)
        {
            var left = _left;
            _left = 0;
            await unpacked.SkipAsync(left, cancellationToken).ConfigureAwait(false);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_left == 0 || buffer.Length == 0)
            {
                return 0;
            }

            var count = await unpacked.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _left)], cancellationToken).ConfigureAwait(false);
            _left -= count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read it asynchronously.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
