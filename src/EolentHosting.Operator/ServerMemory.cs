using System;
using System.Globalization;
using System.IO;

namespace EolentHosting.Operator;

/// <summary>The memory of the server, total and free, in bytes (PRD, T10).</summary>
public class ServerMemory
{
    /// <summary>Reads it: <c>/proc/meminfo</c> on Linux (what is available, not only what is unused); elsewhere what the runtime knows, which is enough for a development machine.</summary>
    public virtual (long Total, long Free) Read()
    {
        if (File.Exists("/proc/meminfo"))
        {
            long total = 0, available = 0;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                {
                    total = Kilobytes(line);
                }
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                {
                    available = Kilobytes(line);
                }
            }

            if (total > 0)
            {
                return (total, Math.Min(available, total));
            }
        }

        var info = GC.GetGCMemoryInfo();
        return (info.TotalAvailableMemoryBytes, Math.Max(0, info.TotalAvailableMemoryBytes - Environment.WorkingSet));
    }

    private static long Kilobytes(string line)
    {
        var digits = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
        return long.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture) * 1024;
    }
}
