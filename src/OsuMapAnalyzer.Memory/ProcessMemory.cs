using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OsuMapAnalyzer.Memory;

/// <summary>
/// Read-only view of another process's memory. Only a query + read handle is opened: nothing is written,
/// injected or suspended.
/// </summary>
internal sealed class ProcessMemory : IDisposable
{
    private const uint process_vm_read = 0x0010;
    private const uint process_query_information = 0x0400;
    private const uint mem_commit = 0x1000;
    private const uint mem_private = 0x20000;
    private const uint page_readwrite = 0x04;
    private const uint page_execute_readwrite = 0x40;

    private const ulong user_space_start = 0x10000;
    private const ulong user_space_end = 0x7FFF_FFFF_0000;
    private const int scan_chunk_size = 4 * 1024 * 1024;

    private IntPtr handle;

    public ProcessMemory(int processId)
    {
        handle = OpenProcess(process_vm_read | process_query_information, false, processId);

        if (handle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not open process {processId} for reading.");
    }

    /// <summary>Bytes covered by the most recent <see cref="FindPointerValues"/> or <see cref="FindPatterns"/> call.</summary>
    public long LastScanBytes { get; private set; }

    public bool TryRead(ulong address, Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return true;

        return ReadProcessMemory(handle, (IntPtr)(long)address, ref MemoryMarshal.GetReference(buffer), (nuint)buffer.Length, out nuint read)
               && read == (nuint)buffer.Length;
    }

    public bool TryRead<T>(ulong address, out T value)
        where T : unmanaged
    {
        value = default;
        return TryRead(address, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1)));
    }

    /// <summary>
    /// Finds pointer-aligned addresses in committed, private, read/write memory that hold <paramref name="value"/>.
    /// Every managed object starts with a pointer to its method table, so searching for a type's method table
    /// finds its instances without walking the GC heap.
    /// </summary>
    public List<ulong> FindPointerValues(ulong value, int maxResults = 64)
    {
        var results = new List<ulong>();
        byte[] buffer = new byte[scan_chunk_size];
        ulong address = user_space_start;
        nuint infoSize = (nuint)Marshal.SizeOf<MemoryBasicInformation>();

        LastScanBytes = 0;

        while (address < user_space_end && VirtualQueryEx(handle, (IntPtr)(long)address, out MemoryBasicInformation info, infoSize) != 0)
        {
            ulong regionStart = (ulong)(long)info.BaseAddress;
            ulong regionSize = (ulong)(long)info.RegionSize;

            if (regionSize == 0)
                break;

            if (info.State == mem_commit && info.Type == mem_private && info.Protect == page_readwrite)
            {
                for (ulong offset = 0; offset < regionSize; offset += scan_chunk_size)
                {
                    int length = (int)Math.Min(scan_chunk_size, regionSize - offset);
                    Span<byte> chunk = buffer.AsSpan(0, length);

                    if (!TryRead(regionStart + offset, chunk))
                        continue;

                    LastScanBytes += length;

                    ReadOnlySpan<ulong> words = MemoryMarshal.Cast<byte, ulong>(chunk);
                    int from = 0;

                    while (from < words.Length)
                    {
                        int index = words.Slice(from).IndexOf(value);

                        if (index < 0)
                            break;

                        results.Add(regionStart + offset + (ulong)(from + index) * sizeof(ulong));

                        if (results.Count >= maxResults)
                            return results;

                        from += index + 1;
                    }
                }
            }

            address = regionStart + regionSize;
        }

        return results;
    }

    /// <summary>
    /// Finds the first occurrence of each byte pattern, looking through executable memory first (compiled code
    /// is where such patterns live) and then through plain read/write memory for whatever is still missing.
    /// </summary>
    /// <param name="codeOnly">
    /// Leaves the second part out. For a pattern that is expected to be missing for a while (code the game
    /// has not compiled yet), which would otherwise cost a pass over all of the game's data every time.
    /// </param>
    /// <returns>The address of each pattern that was found, by pattern name.</returns>
    public Dictionary<string, ulong> FindPatterns(IReadOnlyList<BytePattern> patterns, bool codeOnly = false)
    {
        var found = new Dictionary<string, ulong>();

        LastScanBytes = 0;
        findPatterns(patterns, page_execute_readwrite, found);

        if (found.Count < patterns.Count && !codeOnly)
            findPatterns(patterns, page_readwrite, found);

        return found;
    }

    /// <summary>Every occurrence of a pattern in executable memory, for diagnostics.</summary>
    public List<ulong> FindAll(BytePattern pattern, int maxResults = 256)
    {
        var results = new List<ulong>();
        byte[] buffer = new byte[scan_chunk_size + pattern.Length];
        ulong address = user_space_start;
        nuint infoSize = (nuint)Marshal.SizeOf<MemoryBasicInformation>();

        while (results.Count < maxResults
               && address < user_space_end
               && VirtualQueryEx(handle, (IntPtr)(long)address, out MemoryBasicInformation info, infoSize) != 0)
        {
            ulong regionStart = (ulong)(long)info.BaseAddress;
            ulong regionSize = (ulong)(long)info.RegionSize;

            if (regionSize == 0)
                break;

            if (info.State == mem_commit && info.Protect == page_execute_readwrite)
            {
                for (ulong offset = 0; offset < regionSize && results.Count < maxResults; offset += scan_chunk_size)
                {
                    int length = (int)Math.Min((ulong)buffer.Length, regionSize - offset);
                    Span<byte> chunk = buffer.AsSpan(0, length);

                    if (!TryRead(regionStart + offset, chunk))
                        continue;

                    int from = 0;

                    while (from < length && results.Count < maxResults)
                    {
                        int index = pattern.FindIn(chunk.Slice(from));

                        // A match that starts in the overlap belongs to the next chunk.
                        if (index < 0 || from + index >= scan_chunk_size)
                            break;

                        results.Add(regionStart + offset + (ulong)(from + index));
                        from += index + 1;
                    }
                }
            }

            address = regionStart + regionSize;
        }

        return results;
    }

    private void findPatterns(IReadOnlyList<BytePattern> patterns, uint protection, Dictionary<string, ulong> found)
    {
        int longest = 0;

        foreach (BytePattern pattern in patterns)
            longest = Math.Max(longest, pattern.Length);

        // Each chunk is read a little past its end so that a pattern lying across two chunks is still seen.
        byte[] buffer = new byte[scan_chunk_size + longest];
        ulong address = user_space_start;
        nuint infoSize = (nuint)Marshal.SizeOf<MemoryBasicInformation>();

        while (found.Count < patterns.Count
               && address < user_space_end
               && VirtualQueryEx(handle, (IntPtr)(long)address, out MemoryBasicInformation info, infoSize) != 0)
        {
            ulong regionStart = (ulong)(long)info.BaseAddress;
            ulong regionSize = (ulong)(long)info.RegionSize;

            if (regionSize == 0)
                break;

            if (info.State == mem_commit && info.Protect == protection)
            {
                for (ulong offset = 0; offset < regionSize && found.Count < patterns.Count; offset += scan_chunk_size)
                {
                    int length = (int)Math.Min((ulong)buffer.Length, regionSize - offset);
                    Span<byte> chunk = buffer.AsSpan(0, length);

                    if (!TryRead(regionStart + offset, chunk))
                        continue;

                    LastScanBytes += Math.Min(length, scan_chunk_size);

                    foreach (BytePattern pattern in patterns)
                    {
                        if (found.ContainsKey(pattern.Name))
                            continue;

                        int index = pattern.FindIn(chunk);

                        if (index >= 0)
                            found[pattern.Name] = regionStart + offset + (ulong)index;
                    }
                }
            }

            address = regionStart + regionSize;
        }
    }

    public void Dispose()
    {
        if (handle != IntPtr.Zero)
        {
            CloseHandle(handle);
            handle = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, ref byte buffer, nuint size, out nuint read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(IntPtr process, IntPtr address, out MemoryBasicInformation info, nuint length);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
