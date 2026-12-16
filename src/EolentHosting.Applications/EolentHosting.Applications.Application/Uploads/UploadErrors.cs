using System;
using System.Linq;
using Eolent.Kernel.Errors;

namespace EolentHosting.Applications.Application.Uploads;

/// <summary>Why an upload is refused. Each code has a text that says what to do, because the reader is often a coding agent.</summary>
public static class UploadErrors
{
    /// <summary>The archive is larger than allowed (U1).</summary>
    public const string TooLarge = "Applications.Uploads.TooLarge";

    /// <summary>The unpacked content is larger than allowed (U1, U2).</summary>
    public const string UnpackedTooLarge = "Applications.Uploads.UnpackedTooLarge";

    /// <summary>Too many files and folders (U2).</summary>
    public const string TooManyEntries = "Applications.Uploads.TooManyEntries";

    /// <summary>Not a complete <c>.tar.gz</c>.</summary>
    public const string NotAnArchive = "Applications.Uploads.NotAnArchive";

    /// <summary>A path that leaves the archive or is not one (U2).</summary>
    public const string UnsafePath = "Applications.Uploads.UnsafePath";

    /// <summary>A link, a device or anything else that is neither a file nor a folder (U2).</summary>
    public const string NotAFile = "Applications.Uploads.NotAFile";

    /// <summary>The same path twice, or a file where a folder is (U2).</summary>
    public const string DuplicatePath = "Applications.Uploads.DuplicatePath";

    /// <summary>Files that usually hold secrets (U4).</summary>
    public const string SecretFiles = "Applications.Uploads.SecretFiles";

    /// <summary>No <c>eolent.json</c> at the root (U3).</summary>
    public const string NoManifest = "Applications.Uploads.NoManifest";

    /// <summary>An <c>eolent.json</c> that is not JSON, is too large or has no usable name (U3).</summary>
    public const string ManifestInvalid = "Applications.Uploads.ManifestInvalid";

    /// <summary>Another stack or database than this version runs (U3).</summary>
    public const string NotSupported = "Applications.Uploads.NotSupported";

    /// <summary>An Eolent version outside the supported range (U3).</summary>
    public const string VersionNotSupported = "Applications.Uploads.VersionNotSupported";

    /// <summary>A file an Eolent application has is missing (U3).</summary>
    public const string FileMissing = "Applications.Uploads.FileMissing";

    /// <summary>No migration (U3).</summary>
    public const string NoMigration = "Applications.Uploads.NoMigration";

    /// <summary>Too many uploads at once (U8).</summary>
    public const string Busy = "Applications.Uploads.Busy";

    /// <summary>The disk is nearly full (U8).</summary>
    public const string StorageFull = "Applications.Uploads.StorageFull";

    /// <summary>The refusal of an archive for its content.</summary>
    public static EolentException Refused(string code, params (string Name, object? Value)[] arguments)
        => EolentException.Of(code, code is TooLarge or UnpackedTooLarge ? 413 : 400, arguments);

    /// <summary>A refusal that names something from the archive, which is the uploader's text: shortened, and without characters that could disturb a terminal or a log.</summary>
    public static EolentException RefusedAt(string code, string path) => Refused(code, ("path", Shown(path)));

    internal static string Shown(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = text.Length > 200 ? text[..200] + "..." : text;
        return string.Concat(start.Select(static c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format || char.IsSurrogate(c) ? '?' : c));
    }
}
