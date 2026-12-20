using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>Where the loaded sanctions lists come from. Null: there are no lists to screen against, so sign-up is closed.</summary>
public interface IScreeningLists
{
    /// <summary>The lists, or null when they are not loaded, not plausible, or older than the allowed age.</summary>
    LoadedLists? Current { get; }
}

/// <summary>No directory is configured: nothing to screen against.</summary>
internal sealed class NoScreeningLists : IScreeningLists
{
    public LoadedLists? Current => null;
}

/// <summary>
/// Loads the three lists from a directory and looks again every ten minutes (loading takes about a second): a changed file is a new version. Fails closed: a directory that cannot be loaded keeps the lists loaded before, and lists
/// whose oldest file is older than <c>maxAge</c> count as not there, so sign-up closes when the update job has stopped.
/// </summary>
internal sealed class FileScreeningLists(string directory, TimeSpan maxAge, ListLoader.Minimums? minimums, TimeProvider time) : IScreeningLists
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(10);
    private static readonly string[] Files = ["eu.xml", "uk.xml", "sdn.csv", "alt.csv", "add.csv"];
    private readonly Lock _gate = new();
    private LoadedLists? _loaded;
    private string _stamp = string.Empty;
    private DateTimeOffset _checked = DateTimeOffset.MinValue;

    public LoadedLists? Current
    {
        get
        {
            var now = time.GetUtcNow();
            if (now - _checked >= CheckEvery)
            {
                lock (_gate)
                {
                    if (now - _checked >= CheckEvery)
                    {
                        _checked = now;
                        Refresh();
                    }
                }
            }

            var loaded = _loaded;
            return loaded is not null && now - loaded.OldestFile <= maxAge ? loaded : null;
        }
    }

    private void Refresh()
    {
        try
        {
            var stamp = string.Join('|', Files.Select(n => File.GetLastWriteTimeUtc(Path.Combine(directory, n)).Ticks));
            if (stamp == _stamp && _loaded is not null)
            {
                return;
            }

            _loaded = ListLoader.Load(directory, minimums);
            _stamp = stamp;
        }
        catch (Exception exception) when (exception is ListLoadException or IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            // The previous lists stay (they count as stale once they are too old); the reason is not logged with any data.
        }
    }
}
