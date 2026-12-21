using System;
using OsuMapAnalyzer.Memory;

namespace OsuMapAnalyzer.Overlay;

/// <summary>
/// osu!stable: state from its memory, the panel placed in the gap between the score list and the song list
/// on song select, and between the players and the room's settings in a multiplayer room.
/// </summary>
/// <remarks>
/// stable lays its song select out in proportion to the window's height: the song info and the scores hang
/// off the left edge, the song list off the right edge. The numbers below are fractions of that height.
/// The cursor is the system's, which is where stable draws its own unless raw input moves it differently.
/// <para>
/// A multiplayer room is laid out differently: the player list on the left grows with the window's width,
/// while the room's name, beatmap and mods keep their size and hang off the right edge. On a wide window
/// that leaves a gap between the two, which at 16:9 is just wider than the panel (measured on 16:9 and 4:3
/// screenshots of the room, the latter with next to no gap).
/// </para>
/// <para>
/// As a window, the panel only shows while stable runs windowed or borderless. In fullscreen stable makes
/// its window topmost and exactly the size of the monitor (its borderless window is one pixel taller, 1081
/// on a 1080 monitor, precisely to avoid this), the graphics driver then presents it exclusively, and
/// Windows draws no other window over it. Checked on 2026-12-12: Windows reported exclusive fullscreen
/// (SHQueryUserNotificationState = 3), and neither this overlay raised above the game's window again nor
/// an ordinary topmost window appeared on screen. Showing anything there takes drawing inside the game's
/// own frame, which is what tosu's in-game overlay does by injecting a DLL and what
/// <see cref="InGameHost"/> does here when the overlay was started with --in-game.
/// </para>
/// </remarks>
internal sealed class StableSession : IGameSession
{
    // The panel is drawn as large as on lazer at the same window height.
    private const double units_per_window_height = 810;

    // The score list ends about this far from the left edge; the panel starts just right of it ...
    private const double panel_left = 0.50;

    // ... unless the window is so narrow that it would reach the song list, which starts about this far from
    // the right edge (the selected song sticks out furthest). Then it moves left, over the scores instead.
    private const double song_list_width = 0.82;

    // Just below the song info at the top.
    private const double panel_top = 0.125;

    // In a room the player list ends at this fraction of the window's width ...
    private const double room_players_width = 0.4263;

    // ... and the room's settings start this far from the right edge, as a fraction of the window's height.
    private const double room_settings_width = 0.698;

    // Kept free on either side of the panel there, as a fraction of the window's height.
    private const double room_margin = 0.008;

    // Up and down the gap reaches from the bar at the top (0.108 of the height) to the two buttons at the
    // bottom (0.597), a little less than the unfolded panel is tall. The panel starts right under the bar;
    // unfolded, its last lines lie over the upper edge of the buttons' inner ends. Making it smaller to
    // avoid that was tried and taken back: at 95% its text came out ragged (see roomAnchor).
    private const double room_panel_top = 0.115;

    // How many reads pass before missing signatures are looked for again: a few seconds on song select at
    // first, twice as long after every attempt that still leaves some missing, so that a signature an
    // update broke does not cost a scan of the game's code every few seconds for good.
    private const int first_locate_again_after = 300;
    private const int longest_locate_again_after = first_locate_again_after * 64;

    // The code that leads to the room is only there once the game has shown a room, so it is looked for on
    // entering one: at once, then a few times a second while the room appears, and only now and then after
    // that many attempts (an update may have changed the code for good).
    private const int room_quick_attempts = 40;
    private const long room_quick_interval = 250;
    private const long room_slow_interval = 60_000;

    // Now and then one read of the room comes back empty although nothing changed (seen once in twenty
    // seconds in a room: most likely the read caught the game while it was moving the room's object in
    // memory). So that the panel does not blink then, what the room says against a panel that is showing
    // only counts once this many reads in a row have said it. The first few such reads are logged.
    private const int room_reads_to_believe = 3;
    private const int room_odd_reads_logged = 5;

    private static readonly string[] mode_names = { "osu!", "osu!taiko", "osu!catch", "osu!mania" };

    private readonly StableReader reader;
    private readonly GameWindow window;
    private readonly Action<string> log;

    private string lastProblems = string.Empty;
    private int readsSinceLocate;
    private int locateAgainAfter = first_locate_again_after;
    private int roomAttempts;
    private long roomAttemptAt;
    private bool roomAgreed;
    private int roomDoubts;
    private int roomOddReads;

    private StableSession(StableProcess process, StableReader reader, Action<string> log)
    {
        this.reader = reader;
        this.log = log;
        ProcessId = process.ProcessId;
        window = new GameWindow(process.ProcessId);
    }

    public string Client => "stable";

    public int ProcessId { get; }

    /// <summary>Attaches to stable if it is running. Null if it is not; throws while it is still starting up.</summary>
    public static StableSession? TryAttach(Action<string> log)
    {
        StableProcess? process = StableProcess.Find();

        if (process == null)
            return null;

        StableReader reader = StableReader.Attach(process);
        log($"attached to stable (pid {process.ProcessId}); signatures found in {reader.ScanTime.TotalMilliseconds:F0} ms"
            + (reader.MissingSignatures.Count > 0 ? $", missing: {string.Join(", ", reader.MissingSignatures)}" : string.Empty));
        return new StableSession(process, reader, log);
    }

    public WatcherUpdate Read()
    {
        // A signature that was missing at first (the game compiles code as it first runs it) is looked for
        // again now and then.
        if (reader.MissingSignatures.Count > 0 && ++readsSinceLocate >= locateAgainAfter)
        {
            readsSinceLocate = 0;
            locateAgainAfter = Math.Min(locateAgainAfter * 2, longest_locate_again_after);

            int missingBefore = reader.MissingSignatures.Count;

            if (reader.LocateMissing())
                log("found the signatures that were missing");
            else if (reader.MissingSignatures.Count < missingBefore)
                log($"found some of the missing signatures; still missing: {string.Join(", ", reader.MissingSignatures)}");
        }

        StableSnapshot snapshot = reader.Read();

        // The screen number is the simplest thing there is to read; if even that fails the game has closed.
        if (snapshot.Status < 0)
            throw new InvalidOperationException("its memory can no longer be read");

        if (snapshot.IsRoom && !reader.RoomLocated && locateRoom())
            snapshot = reader.Read();

        if (!snapshot.IsRoom)
        {
            roomAgreed = false;
            roomDoubts = 0;
        }

        string problems = string.Join("; ", snapshot.Problems);

        if (problems != lastProblems)
        {
            if (problems.Length > 0)
                log($"could not read: {problems}");

            lastProblems = problems;
        }

        WindowPlacement? placement = window.Query();
        PanelAnchor? anchor = null;
        CursorPosition? cursor = null;
        string? hidden = reasonToHide(snapshot);

        if (placement is WindowPlacement w && w.ClientHeight > 0)
        {
            anchor = snapshot.IsRoom ? roomAnchor(w) : songSelectAnchor(w);

            if (anchor == null)
                hidden ??= "the window is too narrow for the gap between the players and the room's settings";

            if (Native.GetCursorPos(out Native.Point point))
                cursor = new CursorPosition(point.X - w.ClientX, point.Y - w.ClientY);
        }

        StableBeatmap? beatmap = snapshot.Beatmap;

        // Fullscreen: topmost and exactly the size of the monitor (see the remarks on this class).
        bool fullscreen = placement is WindowPlacement { IsTopmost: true, FillsMonitor: true };

        return new WatcherUpdate(
            Client,
            ProcessId,
            hidden,
            anchor,
            beatmap?.FilePath,
            OnlineBeatmap: null,
            beatmap?.FilePath == null ? null : beatmap.Md5,
            snapshot.Mods,
            cursor,
            placement,
            WindowCannotShow: fullscreen);
    }

    /// <summary>On song select: right of the scores, or over them where the window is too narrow for that.</summary>
    private static PanelAnchor songSelectAnchor(WindowPlacement w)
    {
        double height = w.ClientHeight;
        double unit = height / units_per_window_height;
        double width = SkillPanel.PanelWidth * unit;
        double left = Math.Max(0, Math.Min(panel_left * height, w.ClientWidth - song_list_width * height - width));

        return new PanelAnchor(left + width, panel_top * height, unit);
    }

    /// <summary>
    /// In a room: in the middle of the gap between the players and the room's settings, as large as on song
    /// select. Null where the gap is narrower than the panel (windows narrower than about 16:9).
    /// </summary>
    /// <remarks>
    /// The panel is not made smaller to fit. Its text is small to begin with, and drawn at another scale
    /// than song select's the lines of text no longer fall on the pixel rows the same way: at 95% on a 1080
    /// pixel high window, some rows came out visibly ragged next to the same panel on song select.
    /// </remarks>
    private static PanelAnchor? roomAnchor(WindowPlacement w)
    {
        double height = w.ClientHeight;
        double unit = height / units_per_window_height;
        double width = SkillPanel.PanelWidth * unit;
        double gapLeft = room_players_width * w.ClientWidth + room_margin * height;
        double gapRight = w.ClientWidth - (room_settings_width + room_margin) * height;

        if (gapRight - gapLeft < width)
            return null;

        return new PanelAnchor((gapLeft + gapRight + width) / 2, room_panel_top * height, unit);
    }

    /// <summary>Looks for the code that leads to the room, if it is time for another attempt. True if it was found.</summary>
    private bool locateRoom()
    {
        long now = Environment.TickCount64;

        if (roomAttempts > 0 && now - roomAttemptAt < (roomAttempts < room_quick_attempts ? room_quick_interval : room_slow_interval))
            return false;

        roomAttemptAt = now;
        roomAttempts++;

        if (reader.LocateRoom())
        {
            log("found the code that leads to the multiplayer room");
            return true;
        }

        if (roomAttempts == room_quick_attempts)
            log("the multiplayer room cannot be read (its signature was not found): the panel there goes by the game's current beatmap, without checking that it is the room's");

        return false;
    }

    private string? reasonToHide(StableSnapshot snapshot)
    {
        if (!snapshot.IsSongSelect && !snapshot.IsRoom)
            return $"not on song select or in a multiplayer room (screen {snapshot.Status})";

        // In the other game modes an osu! map is played as a conversion, which this analysis says nothing about.
        if (snapshot.GameMode != 0)
            return $"another game mode is selected ({(snapshot.GameMode > 0 && snapshot.GameMode < mode_names.Length ? mode_names[snapshot.GameMode] : snapshot.GameMode.ToString())})";

        // Mod selection, beatmap options and the like cover the whole screen; the radar would float on top.
        if (snapshot.DialogOpen)
            return "a dialog is open";

        if (snapshot.IsRoom)
            return reasonToHideInRoom(snapshot);

        return null;
    }

    /// <summary>
    /// What the room says against showing the panel, steadied: while the panel shows, a read that says
    /// otherwise is only believed once the reads after it agree (see <see cref="room_reads_to_believe"/>).
    /// </summary>
    private string? reasonToHideInRoom(StableSnapshot snapshot)
    {
        string? reason = roomReason(snapshot);

        if (reason == null)
        {
            if (roomDoubts > 0 && roomOddReads++ < room_odd_reads_logged)
                log($"the room read differently {roomDoubts} time(s) in a row and then as before; the panel was left as it was");

            roomAgreed = true;
            roomDoubts = 0;
            return null;
        }

        if (roomAgreed && ++roomDoubts < room_reads_to_believe)
            return null;

        roomAgreed = false;
        roomDoubts = 0;
        return reason;
    }

    /// <summary>
    /// In a room the game's current beatmap is the room's only if the player has that beatmap. If not, it
    /// can be whatever was selected before, and a panel about that would pass for the room's.
    /// </summary>
    private string? roomReason(StableSnapshot snapshot)
    {
        if (snapshot.Room is not StableRoom room)
        {
            // The room's screen is still up, but the room behind it is gone: the player is on the way out.
            if (reader.RoomLocated)
                return "the room is closing";

            // Not found yet, on the way into the first room since the game started: better nothing for a
            // moment than the wrong beatmap. Once the search has been given up the panel shows unchecked.
            return roomAttempts < room_quick_attempts ? "the room is not readable yet" : null;
        }

        if (room.BeatmapMd5.Length == 0)
            return "the room has no beatmap at the moment";

        if (snapshot.Beatmap?.Md5 != room.BeatmapMd5)
            return $"the room's beatmap is not in the library (id {room.BeatmapOnlineId})";

        return null;
    }

    public void Dispose() => reader.Dispose();
}
