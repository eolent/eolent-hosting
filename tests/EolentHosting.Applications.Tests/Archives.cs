using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using EolentHosting.Applications.Application.Uploads;

namespace EolentHosting.Applications.Tests;

/// <summary>Builds archives for the tests: good ones, and every kind of bad one. The entries are written by hand where a normal library would refuse to.</summary>
internal static class Archives
{
    public static string Manifest(string name = "Tickets", string stack = "dotnet", string database = "postgresql", string? version = null)
        => $$"""{ "stack": "{{stack}}", "eolentVersion": "{{version ?? UploadCheck.SupportedVersion}}", "name": "{{name}}", "database": "{{database}}" }""";

    /// <summary>What an accepted application has at least.</summary>
    public static Dictionary<string, string> Application() => new(StringComparer.Ordinal)
    {
        ["eolent.json"] = Manifest(),
        ["src/Tickets.Host/Tickets.Host.csproj"] = "<Project />",
        ["src/Tickets.Host/Migrations/PostgreSql/20261215101720_Initial.cs"] = "// migration",
    };

    /// <summary>The application with files added, or (null) left out.</summary>
    public static byte[] With(params (string Path, string? Content)[] changes)
    {
        var files = Application();
        foreach (var (path, content) in changes)
        {
            if (content is null)
            {
                files.Remove(path);
            }
            else
            {
                files[path] = content;
            }
        }

        return Pack([.. files.SelectMany(static f => Entry(f.Key, f.Value))]);
    }

    /// <summary>The application followed by entries in raw form.</summary>
    public static byte[] Then(params byte[][] entries) => Pack([.. Application().SelectMany(static f => Entry(f.Key, f.Value)), .. entries.SelectMany(static e => e)]);

    /// <summary>An archive as .NET's own library writes it, in one of its formats.</summary>
    public static byte[] ByLibrary(TarEntryFormat format, IReadOnlyDictionary<string, string> files)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, format))
        {
            foreach (var (path, content) in files)
            {
                TarEntry entry = format switch
                {
                    TarEntryFormat.Pax => new PaxTarEntry(TarEntryType.RegularFile, path),
                    TarEntryFormat.Gnu => new GnuTarEntry(TarEntryType.RegularFile, path),
                    _ => new UstarTarEntry(TarEntryType.RegularFile, path),
                };
                entry.DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content));
                tar.WriteEntry(entry);
            }
        }

        return packed.ToArray();
    }

    /// <summary>One entry: a header with a correct checksum, and the content.</summary>
    public static byte[] Entry(string name, string content = "", char type = '0', long? size = null) => Entry(name, Encoding.UTF8.GetBytes(content), type, size);

    public static byte[] Entry(string name, byte[] content, char type = '0', long? size = null)
    {
        var header = new byte[512];
        Encoding.UTF8.GetBytes(name).CopyTo(header, 0);
        Encoding.ASCII.GetBytes(Convert.ToString(size ?? content.Length, 8).PadLeft(11, '0')).CopyTo(header, 124);
        header[156] = (byte)type;
        "ustar\000"u8.CopyTo(header.AsSpan(257));
        header.AsSpan(148, 8).Fill((byte)' ');
        Encoding.ASCII.GetBytes(Convert.ToString(header.Sum(static b => b), 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
        return [.. header, .. content, .. new byte[(512 - (content.Length % 512)) % 512]];
    }

    /// <summary>Extended attributes for the next entry.</summary>
    public static byte[] Attributes(string key, string value, char type = 'x')
    {
        var rest = Encoding.UTF8.GetByteCount(key) + Encoding.UTF8.GetByteCount(value) + 3;
        var length = rest + 1;
        while (length != rest + length.ToString(System.Globalization.CultureInfo.InvariantCulture).Length)
        {
            length++;
        }

        return Entry("attributes", $"{length} {key}={value}\n", type);
    }

    public static byte[] Pack(byte[] entries, bool end = true)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(entries);
            gzip.Write(new byte[end ? 1024 : 0]);
        }

        return packed.ToArray();
    }
}
