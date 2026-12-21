using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace OsuMapAnalyzer.Memory;

/// <summary>A running osu!lazer process and the files that sit next to its executable.</summary>
public sealed record LazerProcess(int ProcessId, string InstallDirectory, DateTime? StartTime = null)
{
    /// <summary>How long the game has been running, or null if that could not be found out.</summary>
    public TimeSpan? RunningFor => StartTime is DateTime started ? DateTime.Now - started : null;

    /// <summary>
    /// The data access component (DAC) that matches lazer's bundled runtime. lazer is self-contained, so the
    /// DAC ships next to the executable and nothing has to be downloaded.
    /// </summary>
    public string DacPath => Path.Combine(InstallDirectory, "mscordaccore.dll");

    public static LazerProcess? Find()
    {
        foreach (Process process in Process.GetProcessesByName("osu!"))
        {
            using (process)
            {
                try
                {
                    string? directory = Path.GetDirectoryName(process.MainModule?.FileName);

                    // osu!stable uses the same process name; lazer is the one that ships CoreCLR beside its exe.
                    if (directory != null
                        && File.Exists(Path.Combine(directory, "coreclr.dll"))
                        && File.Exists(Path.Combine(directory, "osu.Game.dll")))
                    {
                        return new LazerProcess(process.Id, directory, startTimeOf(process));
                    }
                }
                catch (Win32Exception)
                {
                    // No access to this process (elevated, or a different bitness); it cannot be read anyway.
                }
                catch (InvalidOperationException)
                {
                    // The process exited while we were looking at it.
                }
            }
        }

        return null;
    }

    private static DateTime? startTimeOf(Process process)
    {
        try
        {
            return process.StartTime;
        }
        catch (Exception e) when (e is Win32Exception || e is InvalidOperationException || e is NotSupportedException)
        {
            return null;
        }
    }
}
