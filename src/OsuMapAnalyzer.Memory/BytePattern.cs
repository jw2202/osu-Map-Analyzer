using System;
using System.Globalization;
using System.Linq;

namespace OsuMapAnalyzer.Memory;

/// <summary>
/// A sequence of bytes to look for in a process, written the usual way: "8B 0D ?? ?? ?? ?? 85 C0", where
/// "??" matches any byte. Compiled code keeps its shape between runs while the addresses inside it change,
/// so a piece of code with its addresses wildcarded finds the same place every time.
/// </summary>
internal sealed class BytePattern
{
    private readonly byte[] bytes;
    private readonly bool[] wildcard;
    private readonly int fixedPrefix;

    public BytePattern(string name, string pattern)
    {
        string[] parts = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Name = name;
        wildcard = parts.Select(p => p == "??").ToArray();
        bytes = parts.Select(p => p == "??" ? (byte)0 : byte.Parse(p, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        fixedPrefix = Array.IndexOf(wildcard, true) is int first and >= 0 ? first : bytes.Length;

        if (fixedPrefix == 0)
            throw new ArgumentException("A pattern has to start with a fixed byte.", nameof(pattern));
    }

    public string Name { get; }

    public int Length => bytes.Length;

    /// <summary>The offset of the first match in <paramref name="data"/>, or -1.</summary>
    public int FindIn(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> prefix = bytes.AsSpan(0, fixedPrefix);
        int lastStart = data.Length - bytes.Length;
        int from = 0;

        while (from <= lastStart)
        {
            // Only positions that leave room for the whole pattern are worth looking at.
            int index = data.Slice(from, lastStart - from + fixedPrefix).IndexOf(prefix);

            if (index < 0)
                return -1;

            int at = from + index;

            if (matchesAt(data, at))
                return at;

            from = at + 1;
        }

        return -1;
    }

    private bool matchesAt(ReadOnlySpan<byte> data, int at)
    {
        for (int i = fixedPrefix; i < bytes.Length; i++)
        {
            if (!wildcard[i] && data[at + i] != bytes[i])
                return false;
        }

        return true;
    }
}
