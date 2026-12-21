using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace OsuMapAnalyzer.Memory;

/// <summary>The beatmap selected in osu!stable.</summary>
/// <param name="FilePath">The .osu file, or null if it could not be found on disk.</param>
public sealed record StableBeatmap(string Md5, string Folder, string FileName, int OnlineId, string? Artist, string? Title, string? DifficultyName, string? FilePath);

/// <summary>The multiplayer room the player is in, as far as the analysis needs it.</summary>
/// <param name="BeatmapMd5">The checksum of the room's beatmap; empty while the room has none (the host is choosing).</param>
/// <param name="BeatmapOnlineId">That beatmap's online id.</param>
public sealed record StableRoom(string BeatmapMd5, int BeatmapOnlineId);

/// <summary>
/// One read of osu!stable's state. Each part is read independently; a part that could not be read is left
/// at its default and explained in <see cref="Problems"/>.
/// </summary>
/// <param name="Status">The game's own screen number (see <see cref="StableReader"/>'s constants).</param>
/// <param name="IsRoom">The screen is a multiplayer room: the player list next to the room's settings.</param>
/// <param name="GameMode">The selected game mode: 0 osu!, 1 osu!taiko, 2 osu!catch, 3 osu!mania.</param>
/// <param name="ModBits">
/// The mods selected on song select, as the game's bit field. In a room the game sets them to the room's
/// mods plus the player's own free mods.
/// </param>
/// <param name="Mods">The same mods under lazer's names, which is what the analysis takes.</param>
/// <param name="Beatmap">
/// The game's current beatmap. In a room that is the room's beatmap only if the player has it: see
/// <paramref name="Room"/>.
/// </param>
/// <param name="Room">
/// The room, while <paramref name="IsRoom"/>. Null also when it cannot be read: see
/// <see cref="StableReader.RoomLocated"/>.
/// </param>
/// <param name="DialogOpen">A dialog covers the screen: mod selection, beatmap options and the like.</param>
public sealed record StableSnapshot(
    int Status,
    bool IsSongSelect,
    bool IsRoom,
    int GameMode,
    int ModBits,
    IReadOnlyList<ModState> Mods,
    StableBeatmap? Beatmap,
    StableRoom? Room,
    bool ChatOpen,
    bool DialogOpen,
    IReadOnlyList<string> Problems);

/// <summary>Thrown when stable's memory does not (yet) contain what the reader looks for.</summary>
public sealed class StableNotReadyException : Exception
{
    public StableNotReadyException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reads the state of a running osu!stable. Passive like the lazer reader: the process is opened for
/// reading only, nothing is written, injected or suspended.
/// </summary>
/// <remarks>
/// stable is an obfuscated 32-bit .NET Framework program, so its fields cannot be found by name the way
/// lazer's are. Instead the reader looks for fixed pieces of the game's compiled code ("signatures") that
/// mention the addresses of the values wanted, and follows pointers from there. The signatures and offsets
/// below are the ones the tosu project (https://github.com/tosuapp/tosu, LGPL-3.0) maintains for stable,
/// re-implemented here; when a stable update breaks one, tosu's packages/tosu/src/memory/stable.ts is the
/// place to look for the new value.
/// </remarks>
public sealed class StableReader : IDisposable
{
    // The game's screen numbers that show the song list: picking a map to edit, to play, or for a multiplayer room.
    private const int status_select_edit = 4;
    private const int status_select_play = 5;
    private const int status_select_multi = 13;

    // The screen number of a multiplayer room ("match setup"): the players on the left, the room's name,
    // beatmap and mods on the right.
    private const int status_room = 12;

    // Signatures: name, bytes, and how far from the match the wanted operand sits.
    private static readonly (string Name, string Pattern, int Offset)[] signatures =
    {
        ("base", "F8 01 74 04 83 65", 0),
        ("status", "48 83 F8 04 73 1E", -0x4),
        ("menu mods", "C8 FF ?? ?? ?? ?? ?? 81 0D ?? ?? ?? ?? ?? 08 00 00", 0x9),
        ("settings", "83 E0 20 85 C0 7E 2F", 0),
        ("chat", "8B CE 83 3D ?? ?? ?? ?? 00 75 ?? 80", 0x4),

        // Not from tosu: the dialog the game currently shows on top of the screen (mod selection, beatmap
        // options ...), null when there is none. Found by comparing memory with mod selection open and
        // closed, then cutting this signature from a function that tests it (lazer-probe stable --dump,
        // --references and --signature are the tools for redoing that).
        ("dialog", "55 8B EC 83 3D ?? ?? ?? ?? 00 75 ?? A1 ?? ?? ?? ?? 80 B8 ?? ?? 00 00 00 75 ?? A1 ?? ?? ?? ?? 83 F8 0B", 0x5),
    };

    // Not from tosu either: the multiplayer room the player is in, null outside one. The signature is the
    // end of the function that works out the player's mods in a room (the room's mods, plus the player's
    // own masked to those free mod allows); the operand is the room. Unlike the others it is kept out of
    // the list above, because the game only compiles this code when the player first enters a room: it is
    // looked for through LocateRoom and does not count as missing before.
    // Found by searching the game's memory for the checksum of a room's beatmap, taking the object that
    // holds it next to the room's name, then the static that points at that object and the code that
    // mentions the static (lazer-probe stable --references and --signature for the last two steps).
    private static readonly (string Name, string Pattern, int Offset) room_signature =
        ("room", "25 BB B4 1F 5F 89 45 F0 EB 06 46 83 FE 10 7C C5 A1 ?? ?? ?? ?? 8B 40 38 0B 45 F0 A3", 0x11);

    // In the room object: the checksum of its beatmap (a string) and the beatmap's online id.
    private const uint room_beatmap_md5 = 0x24;
    private const uint room_beatmap_id = 0x34;

    // Without these nothing useful can be read; the others only add detail.
    private static readonly string[] required = { "base", "status", "menu mods" };

    // The game's mod bits and the lazer mod each stands for. Later entries that imply an earlier one
    // (Nightcore sets Double Time's bit too, Perfect sets Sudden Death's, Cinema sets Autoplay's) replace it.
    private static readonly (int Bit, string Name, int Replaces)[] mod_bits =
    {
        (1 << 0, "NoFail", 0),
        (1 << 1, "Easy", 0),
        (1 << 2, "TouchDevice", 0),
        (1 << 3, "Hidden", 0),
        (1 << 4, "HardRock", 0),
        (1 << 5, "SuddenDeath", 0),
        (1 << 6, "DoubleTime", 0),
        (1 << 7, "Relax", 0),
        (1 << 8, "HalfTime", 0),
        (1 << 9, "Nightcore", 1 << 6),
        (1 << 10, "Flashlight", 0),
        (1 << 11, "Autoplay", 0),
        (1 << 12, "SpunOut", 0),
        (1 << 13, "Autopilot", 0),
        (1 << 14, "Perfect", 1 << 5),
        (1 << 22, "Cinema", 1 << 11),
        (1 << 23, "TargetPractice", 0),
    };

    private readonly ProcessMemory memory;
    private readonly StableProcess process;
    private readonly Dictionary<string, uint> addresses = new Dictionary<string, uint>();

    private string? songsDirectory;

    private StableReader(StableProcess process, ProcessMemory memory)
    {
        this.process = process;
        this.memory = memory;
    }

    /// <summary>Where each signature was found (after its offset), for diagnostics.</summary>
    public IReadOnlyDictionary<string, uint> Addresses => addresses;

    /// <summary>Signatures that were not found. Only optional ones can be listed here.</summary>
    public IReadOnlyList<string> MissingSignatures { get; private set; } = Array.Empty<string>();

    /// <summary>How long the last search for signatures took.</summary>
    public TimeSpan ScanTime { get; private set; }

    public long ScannedBytes { get; private set; }

    /// <summary>The folder beatmaps are kept in, once it has been read.</summary>
    public string? SongsDirectory => songsDirectory;

    /// <summary>
    /// Whether the multiplayer room can be read. It cannot before the player has been in a room since the
    /// game started (see <see cref="LocateRoom"/>), nor if an update changed the code that leads to it.
    /// </summary>
    public bool RoomLocated => addresses.ContainsKey(room_signature.Name);

    /// <exception cref="StableNotReadyException">
    /// The signatures are not in memory: the game is still starting up (code is compiled as it is first run),
    /// or an update changed the code they match.
    /// </exception>
    public static StableReader Attach(StableProcess process)
    {
        var memory = new ProcessMemory(process.ProcessId);

        try
        {
            var reader = new StableReader(process, memory);
            reader.locate();
            return reader;
        }
        catch
        {
            memory.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Looks again for signatures that were missing. The game compiles its code as it first runs it, so a
    /// piece that was not there when the reader attached can turn up later.
    /// </summary>
    /// <returns>True if nothing is missing any more.</returns>
    public bool LocateMissing()
    {
        if (MissingSignatures.Count == 0)
            return true;

        // Only what is missing is looked for. What was found stays as it is: compiled code does not move,
        // whereas code compiled since could happen to match one of the shorter signatures as well.
        find(signatures.Where(s => MissingSignatures.Contains(s.Name)).ToList());

        return MissingSignatures.Count == 0;
    }

    /// <summary>
    /// Looks for the code that leads to the multiplayer room, which the game compiles when the player first
    /// enters one. Only compiled code is looked through, so this is cheap enough to repeat while the player
    /// is in a room and it has not turned up.
    /// </summary>
    /// <returns>True if the room can be read (now).</returns>
    public bool LocateRoom()
    {
        if (RoomLocated)
            return true;

        (string name, string pattern, int offset) = room_signature;
        Dictionary<string, ulong> found = memory.FindPatterns(new[] { new BytePattern(name, pattern) }, codeOnly: true);

        if (!found.TryGetValue(name, out ulong address))
            return false;

        addresses[name] = (uint)((long)address + offset);
        return true;
    }

    private void locate()
    {
        find(signatures);

        string[] missingRequired = required.Where(name => !addresses.ContainsKey(name)).ToArray();

        if (missingRequired.Length > 0)
            throw new StableNotReadyException($"signature(s) not found: {string.Join(", ", missingRequired)}");

        // Already there if the player has been in a room before the reader attached.
        LocateRoom();
    }

    private void find(IReadOnlyList<(string Name, string Pattern, int Offset)> wanted)
    {
        var timer = Stopwatch.StartNew();
        Dictionary<string, ulong> found = memory.FindPatterns(wanted.Select(s => new BytePattern(s.Name, s.Pattern)).ToList());

        ScanTime = timer.Elapsed;
        ScannedBytes = memory.LastScanBytes;

        foreach ((string name, _, int offset) in wanted)
        {
            if (found.TryGetValue(name, out ulong address))
                addresses[name] = (uint)((long)address + offset);
        }

        MissingSignatures = signatures.Select(s => s.Name).Where(name => !addresses.ContainsKey(name)).ToArray();
    }

    public StableSnapshot Read()
    {
        var problems = new List<string>();

        int status = -1;

        if (tryReadStatic(addresses["status"], out uint rawStatus))
            status = (int)rawStatus;
        else
            problems.Add("status");

        int modBits = 0;

        if (tryReadStatic(addresses["menu mods"], out uint rawMods))
            modBits = (int)rawMods;
        else
            problems.Add("mods");

        // The mode sits a fixed distance before the same piece of code that leads to the beatmap.
        int gameMode = 0;

        if (tryReadStatic(addresses["base"] - 0x33, out uint rawMode))
            gameMode = (int)rawMode;
        else
            problems.Add("game mode");

        bool chatOpen = false;

        if (addresses.TryGetValue("chat", out uint chat) && tryRead(chat, out uint chatFlagAddress) && memory.TryRead(chatFlagAddress, out byte chatFlag))
            chatOpen = chatFlag != 0;

        bool dialogOpen = addresses.TryGetValue("dialog", out uint dialog) && tryReadStatic(dialog, out uint activeDialog) && activeDialog != 0;

        StableBeatmap? beatmap = readBeatmap(problems);
        bool isRoom = status == status_room;

        return new StableSnapshot(
            status,
            status is status_select_play or status_select_edit or status_select_multi,
            isRoom,
            gameMode,
            modBits,
            modsOf(modBits),
            beatmap,
            isRoom ? readRoom(problems) : null,
            chatOpen,
            dialogOpen,
            problems);
    }

    private StableRoom? readRoom(List<string> problems)
    {
        if (!addresses.TryGetValue(room_signature.Name, out uint operand))
            return null;

        if (!tryReadStatic(operand, out uint room))
        {
            problems.Add("room");
            return null;
        }

        // Still on the room's screen, but the room itself is gone already (the player is leaving).
        if (room == 0)
            return null;

        string? md5 = readStringField(room + room_beatmap_md5);

        if (md5 == null || !memory.TryRead(room + room_beatmap_id, out int onlineId))
        {
            problems.Add("room beatmap");
            return null;
        }

        return new StableRoom(md5, onlineId);
    }

    private StableBeatmap? readBeatmap(List<string> problems)
    {
        if (!tryReadStatic(addresses["base"] - 0xC, out uint beatmap))
        {
            problems.Add("beatmap");
            return null;
        }

        // No beatmap is selected (an empty library, or the game has not got that far yet).
        if (beatmap == 0)
            return null;

        string? md5 = readStringField(beatmap + 0x6C);
        string? folder = readStringField(beatmap + 0x78);
        string? fileName = readStringField(beatmap + 0x90);

        if (md5 == null || folder == null || fileName == null)
        {
            problems.Add("beatmap strings");
            return null;
        }

        memory.TryRead(beatmap + 0xC8, out int onlineId);

        string? path = null;

        if (fileName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) && folder.Length > 0)
        {
            string candidate = Path.Combine(songsFolder(), folder, fileName);

            if (File.Exists(candidate))
                path = candidate;
            else
                problems.Add($"beatmap file not found: {candidate}");
        }

        return new StableBeatmap(
            md5,
            folder,
            fileName,
            onlineId,
            readStringField(beatmap + 0x18),
            readStringField(beatmap + 0x24),
            readStringField(beatmap + 0xAC),
            path);
    }

    /// <summary>
    /// The folder beatmaps are kept in: the game's "BeatmapDirectory" setting, which is "Songs" inside the
    /// install folder unless the player moved it.
    /// </summary>
    private string songsFolder()
    {
        if (songsDirectory != null)
            return songsDirectory;

        string? setting = null;

        // [[[settings + 0x8] + 0xB8] + 0x4] is the setting's string.
        if (addresses.TryGetValue("settings", out uint settings)
            && tryRead(settings + 0x8, out uint settingsObject)
            && tryRead(settingsObject + 0xB8, out uint entry)
            && tryRead(entry + 0x4, out uint value))
        {
            setting = readString(value);
        }

        // Not readable (yet): fall back on the default, without remembering it.
        if (string.IsNullOrWhiteSpace(setting))
            return Path.Combine(process.InstallDirectory, "Songs");

        songsDirectory = Path.IsPathRooted(setting) ? setting : Path.Combine(process.InstallDirectory, setting);
        return songsDirectory;
    }

    private static IReadOnlyList<ModState> modsOf(int bits)
    {
        if (bits == 0)
            return Array.Empty<ModState>();

        int replaced = 0;

        foreach ((int bit, _, int replaces) in mod_bits)
        {
            if ((bits & bit) != 0)
                replaced |= replaces;
        }

        var mods = new List<ModState>();

        foreach ((int bit, string name, _) in mod_bits)
        {
            if ((bits & bit) != 0 && (replaced & bit) == 0)
                mods.Add(new ModState("osu.Game.Rulesets.Osu.Mods.OsuMod" + name, null));
        }

        return mods;
    }

    private bool tryRead(uint address, out uint value) => memory.TryRead(address, out value);

    /// <summary>
    /// Reads a static value through the code that uses it: <paramref name="operandAddress"/> is where an
    /// instruction holds the value's address.
    /// </summary>
    private bool tryReadStatic(uint operandAddress, out uint value)
    {
        value = 0;
        return memory.TryRead(operandAddress, out uint address) && memory.TryRead(address, out value);
    }

    /// <summary>Reads the string a field points to. Null if it cannot be read; empty for a null reference.</summary>
    private string? readStringField(uint fieldAddress) => tryRead(fieldAddress, out uint address) ? readString(address) : null;

    /// <summary>A .NET Framework string in a 32-bit process: the length at +4, UTF-16 text from +8.</summary>
    private string? readString(uint address)
    {
        if (address == 0)
            return string.Empty;

        if (!memory.TryRead(address + 4, out int length))
            return null;

        if (length <= 0 || length > 4096)
            return string.Empty;

        byte[] text = new byte[length * 2];
        return memory.TryRead(address + 8, text) ? Encoding.Unicode.GetString(text) : null;
    }

    /// <summary>
    /// For diagnostics: where the values behind the signatures live (the screen number, the slot holding the
    /// current beatmap), so that the memory around them can be looked at when hunting for a new value.
    /// </summary>
    public IReadOnlyDictionary<string, uint> ValueAddresses()
    {
        var values = new Dictionary<string, uint>();

        if (tryRead(addresses["status"], out uint status))
            values["status"] = status;

        if (tryRead(addresses["base"] - 0xC, out uint beatmapSlot))
            values["beatmap slot"] = beatmapSlot;

        if (tryRead(addresses["menu mods"], out uint mods))
            values["menu mods"] = mods;

        return values;
    }

    /// <summary>For diagnostics: where compiled code mentions an address, i.e. the places a signature could be cut from.</summary>
    public IReadOnlyList<uint> FindCodeReferences(uint address)
    {
        byte[] bytes = BitConverter.GetBytes(address);
        var pattern = new BytePattern("reference", string.Join(" ", bytes.Select(b => b.ToString("X2"))));

        return memory.FindAll(pattern).Select(found => (uint)found).ToList();
    }

    /// <summary>For diagnostics: every place in compiled code a candidate signature matches (it should be exactly one).</summary>
    public IReadOnlyList<uint> FindSignature(string pattern) =>
        memory.FindAll(new BytePattern("candidate", pattern)).Select(found => (uint)found).ToList();

    /// <summary>For diagnostics: reads raw memory page by page; pages that cannot be read stay zero.</summary>
    public byte[] ReadRaw(uint address, int length)
    {
        const int page = 4096;

        byte[] result = new byte[length];

        for (int offset = 0; offset < length; offset += page)
            memory.TryRead(address + (uint)offset, result.AsSpan(offset, Math.Min(page, length - offset)));

        return result;
    }

    public void Dispose() => memory.Dispose();
}
