using System;
using OsuMapAnalyzer.Memory;

namespace OsuMapAnalyzer.Overlay;

/// <summary>
/// osu!lazer: state from its memory. On song select the panel sits in the empty right part of the title
/// wedge; while the beatmap info overlay is open (a beatmap picked in the beatmap listing) it sits on that
/// overlay's header instead and is about the difficulty selected there.
/// </summary>
internal sealed class LazerSession : IGameSession
{
    // Where the collapsed box sits, measured from the top-right corner of lazer's title wedge in lazer UI
    // units: the usually empty area to the right of the song title.
    private const double right_inset = 39.3;
    private const double top_inset = 22;

    // On the beatmap info overlay: against the right edge of the column with title, mapper and difficulties
    // (the statistics start right of it), a little below the top of the header's picture.
    private const double online_right_inset = 8;
    private const double online_top_inset = 10;

    private static readonly string[] ruleset_names = { "osu!", "osu!taiko", "osu!catch", "osu!mania" };

    // How long lazer is left alone after it has started. A game that has only just started is busy creating
    // itself, and describing its objects from outside meanwhile can go wrong in a way that never returns: on
    // 2026-12-16 a read begun two or three seconds into lazer's start-up was still going round in circles
    // inside the game's own runtime library ten minutes later, the game long closed (see GameWatcher for
    // what is done when it happens all the same). There is nothing to show a panel for in that time anyway.
    private static readonly TimeSpan startup_grace = TimeSpan.FromSeconds(15);

    private static int announcedStarting;

    private readonly LazerReader reader;
    private readonly GameWindow window;
    private readonly Action<string> log;

    private string lastProblems = string.Empty;

    private LazerSession(LazerProcess process, LazerReader reader, Action<string> log)
    {
        this.reader = reader;
        this.log = log;
        ProcessId = process.ProcessId;
        window = new GameWindow(process.ProcessId);
    }

    public string Client => "lazer";

    public int ProcessId { get; }

    /// <summary>Attaches to lazer if it is running. Null if it is not; throws while it is still starting up.</summary>
    public static LazerSession? TryAttach(Action<string> log)
    {
        LazerProcess? process = LazerProcess.Find();

        if (process == null)
            return null;

        if (process.RunningFor is TimeSpan running && running < startup_grace)
        {
            if (announcedStarting != process.ProcessId)
            {
                announcedStarting = process.ProcessId;
                log($"lazer has just started (pid {process.ProcessId}); attaching once it has been running for {startup_grace.TotalSeconds:F0} s");
            }

            return null;
        }

        LazerReader reader = LazerReader.Attach(process);
        log($"attached to lazer (pid {process.ProcessId}); game object located via {reader.GameLocatedVia}");
        return new LazerSession(process, reader, log);
    }

    public WatcherUpdate Read()
    {
        GameSnapshot snapshot = reader.Read();

        if (snapshot.Screen == null && snapshot.Beatmap == null && snapshot.Problems.Count > 0)
        {
            // Everything failed at once: a compacting GC moved the game object, or lazer is closing (in
            // which case locating it again throws and the session ends).
            reader.LocateGame();
            log($"game object moved; located it again via {reader.GameLocatedVia}");
            snapshot = reader.Read();
        }

        string problems = string.Join("; ", snapshot.Problems);

        if (problems != lastProblems)
        {
            if (problems.Length > 0)
                log($"could not read: {problems}");

            lastProblems = problems;
        }

        // The beatmap info overlay covers whatever screen is under it, song select included.
        if (snapshot.OnlineBeatmap is OnlineBeatmapView view)
            return readOnline(snapshot, view);

        PanelAnchor? anchor = null;

        if (snapshot.TitleWedge is ScreenRegion wedge)
            anchor = new PanelAnchor(wedge.Right - right_inset * wedge.PixelsPerUnit, wedge.Top + top_inset * wedge.PixelsPerUnit, wedge.PixelsPerUnit);

        string? fileHash = snapshot.Beatmap?.FileHash;
        bool hasFile = !string.IsNullOrEmpty(fileHash) && reader.DataDirectory != null;

        // lazer's fullscreen still lets other windows show (the overlay's own was seen over it), so the window
        // is always enough here.
        return new WatcherUpdate(
            Client,
            ProcessId,
            reasonToHide(snapshot),
            anchor,
            hasFile ? LazerFileStore.PathFor(reader.DataDirectory!, fileHash!) : null,
            OnlineBeatmap: null,
            hasFile ? fileHash : null,
            snapshot.Mods,
            snapshot.Cursor,
            window.Query(),
            WindowCannotShow: false);
    }

    /// <summary>The panel on the beatmap info overlay, for the difficulty selected there and without mods.</summary>
    private WatcherUpdate readOnline(GameSnapshot snapshot, OnlineBeatmapView view)
    {
        PanelAnchor? anchor = null;

        if (view.Header is ScreenRegion header && view.Text is ScreenRegion text)
            anchor = new PanelAnchor(text.Right - online_right_inset * header.PixelsPerUnit, header.Top + online_top_inset * header.PixelsPerUnit, header.PixelsPerUnit);

        string? hidden = null;

        if (view.CoveredBy is string above)
            hidden = $"the beatmap info overlay is covered ({above.Substring(above.LastIndexOf('.') + 1)})";
        else if (view.OnlineId <= 0)
            hidden = "the beatmap info overlay shows no beatmap yet";
        else if (view.RulesetId != 0)
            hidden = $"the beatmap info overlay shows another game mode ({(view.RulesetId > 0 && view.RulesetId < ruleset_names.Length ? ruleset_names[view.RulesetId] : view.RulesetId.ToString())})";
        else if (anchor == null)
            hidden = "the beatmap info overlay is not laid out yet";
        else if (view.Overlay is ScreenRegion overlay && anchor.Value.Top < overlay.Top)
            hidden = "the beatmap info overlay's header is scrolled out of view";

        bool known = view.OnlineId > 0;

        return new WatcherUpdate(
            Client,
            ProcessId,
            hidden,
            anchor,
            BeatmapPath: null,
            known ? new OnlineBeatmap(view.OnlineId, view.Checksum) : null,
            known ? $"online:{view.OnlineId}:{view.Checksum}" : null,
            Array.Empty<ModState>(),
            snapshot.Cursor,
            window.Query(),
            WindowCannotShow: false);
    }

    private static string? reasonToHide(GameSnapshot snapshot)
    {
        if (snapshot.Screen?.IsSongSelect != true)
            return $"not on song select ({snapshot.Screen?.ShortName ?? "no screen"})";

        if (snapshot.TitleWedge == null)
            return "the title wedge is not laid out yet";

        // In the other game modes an osu! map is played as a conversion, which this analysis says nothing about.
        if (snapshot.SelectedRuleset is string ruleset && ruleset != "osu")
            return $"another game mode is selected ({ruleset})";

        // Mod select, settings and the like slide over the title wedge; the radar would float on top of them.
        if (snapshot.OpenOverlay is string overlay)
            return $"an overlay is open ({overlay.Substring(overlay.LastIndexOf('.') + 1)})";

        return null;
    }

    public void Dispose() => reader.Dispose();
}
