using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OsuMapAnalyzer.Memory;

/// <summary>A running osu!stable process and the folder it is installed in.</summary>
public sealed record StableProcess(int ProcessId, string InstallDirectory)
{
    public static StableProcess? Find()
    {
        foreach (Process process in Process.GetProcessesByName("osu!"))
        {
            using (process)
            {
                string? directory = Path.GetDirectoryName(ImagePathOf(process.Id));

                // lazer uses the same process name; stable is the one with its own auth library and no CoreCLR.
                if (directory != null
                    && File.Exists(Path.Combine(directory, "osu!auth.dll"))
                    && !File.Exists(Path.Combine(directory, "coreclr.dll")))
                {
                    return new StableProcess(process.Id, directory);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The path of a process's executable. Asked of the system directly because stable is a 32-bit process,
    /// whose modules a 64-bit process cannot always enumerate.
    /// </summary>
    internal static string? ImagePathOf(int processId)
    {
        const uint process_query_limited_information = 0x1000;

        IntPtr handle = OpenProcess(process_query_limited_information, false, processId);

        if (handle == IntPtr.Zero)
            return null;

        try
        {
            var path = new StringBuilder(1024);
            int length = path.Capacity;

            return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString(0, length) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
