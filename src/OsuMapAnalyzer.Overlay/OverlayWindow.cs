using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OsuMapAnalyzer.Engine;
using OsuMapAnalyzer.Memory;

namespace OsuMapAnalyzer.Overlay;

/// <summary>
/// A transparent, always-on-top window that floats over the game's song select. Mouse input passes straight
/// through it and it never takes focus; hovering is detected from the cursor position the game session
/// reports instead.
/// </summary>
/// <remarks>
/// Where no window can be shown over the game, and the overlay was started with --in-game, the same panel is
/// handed to the game as a picture instead (see <see cref="InGameHost"/>). The window stays up then as well,
/// fully see-through, because it is what lays the panel out.
/// </remarks>
internal sealed class OverlayWindow : Window
{
    // While the panel moves inside the game, pictures are made to this beat. The updates from the game are
    // too far apart for that and unevenly spaced (they come when the game has been read, which also takes
    // its time): at their pace alone an unfolding was some seven pictures, on a screen that shows 180 a second.
    private const double transition_pictures_per_second = 120;
    private const double transition_picture_milliseconds = 1000 / transition_pictures_per_second;

    // A transition that was drawn unevenly is worth a line in the log, and so are the first few of a run.
    private const double uneven_gap_milliseconds = 3 * transition_picture_milliseconds;
    private const int transitions_always_logged = 3;

    // After the helper could not get into the game it is tried again a few times, some while apart.
    private const int in_game_attempts = 3;
    private static readonly TimeSpan in_game_retry_delay = TimeSpan.FromSeconds(30);

    private readonly SkillPanel panel = new SkillPanel();
    private readonly Grid root;
    private readonly ScaleTransform panelScale = new ScaleTransform(1, 1);
    private readonly AnalysisWorker analysis;
    private readonly bool requireForeground;
    private readonly InGameMode inGame;
    private readonly Action<string> log;
    private readonly IntPtr handle;

    private WatcherUpdate? pendingUpdate;
    private bool shown;
    private bool expanded;
    private string hiddenBecause = string.Empty;
    private string requestedKey = string.Empty;
    private IReadOnlyList<ModState> requestedMods = Array.Empty<ModState>();
    private (int X, int Y, int Width, int Height) placement;

    // Drawing inside the game: the helper, how often it failed for which game, and what the game shows now.
    private InGameHost? host;
    private int hostGame;
    private int hostFailures;
    private DateTime hostRetryAfter = DateTime.MinValue;
    private bool drawingInGame;
    private bool inGameOnShow;
    private bool inGameStale = true;
    private (int X, int Y, int Width, int Height) inGamePlacement;

    // The game is handed whole pictures, so there the transition between collapsed (0) and expanded (1) is
    // drawn step by step: how far open the panel in the last picture was, and the move it is in the middle of.
    private double inGameExpansion;
    private double inGameMoveFrom;
    private double inGameMoveTo;
    private long inGameMoveStart;
    private (int ProcessId, double Left, double Top, double Unit) inGameWhere;
    private readonly FrameClock transitionClock;
    private int transitionTickQueued;

    // How the move in progress has been drawn so far, for the log.
    private int movePictures;
    private long moveLastPicture;
    private double moveLongestGap;
    private int movesLogged;
    private RenderTargetBitmap? renderTarget;
    private byte[] renderedPixels = Array.Empty<byte>();

    public OverlayWindow(bool requireForeground, InGameMode inGame, Action<string> log)
    {
        this.requireForeground = requireForeground;
        this.inGame = inGame;
        this.log = log;

        Title = "osu! map analyzer overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;

        panel.LayoutTransform = panelScale;
        panel.HorizontalAlignment = HorizontalAlignment.Left;
        panel.VerticalAlignment = VerticalAlignment.Top;
        Content = root = new Grid { Children = { panel } };

        // Create the native window now (still hidden) so its styles are in place before it is first shown.
        handle = new WindowInteropHelper(this).EnsureHandle();
        long style = Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE).ToInt64();
        style |= Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
        Native.SetWindowLongPtr(handle, Native.GWL_EXSTYLE, new IntPtr(style));

        analysis = new AnalysisWorker(onAnalysed, log);
        transitionClock = new FrameClock(TimeSpan.FromMilliseconds(transition_picture_milliseconds), onTransitionTick);
    }

    /// <summary>Hands over the latest game state. Safe to call from any thread; stale updates are dropped.</summary>
    public void Post(WatcherUpdate update)
    {
        // If an update is already waiting, the queued callback will pick this newer one up instead.
        if (Interlocked.Exchange(ref pendingUpdate, update) == null)
            Dispatcher.BeginInvoke(new Action(applyPending));
    }

    protected override void OnClosed(EventArgs e)
    {
        analysis.Dispose();
        transitionClock.Dispose();
        dropHost();
        base.OnClosed(e);
    }

    private void applyPending()
    {
        WatcherUpdate? update = Interlocked.Exchange(ref pendingUpdate, null);

        if (update != null)
            apply(update);
    }

    private void apply(WatcherUpdate update)
    {
        // The helper belongs to one run of the game.
        if (update.Client == null || (host != null && update.ProcessId != host.GameProcessId))
            dropHost();

        string? reason = reasonToHide(update);

        if (reason != null)
        {
            hide(reason);
            return;
        }

        PanelAnchor anchor = update.Anchor!.Value;
        WindowPlacement window = update.Window!.Value;
        double unit = anchor.PixelsPerUnit;

        // The collapsed box, in pixels from the top-left of the game's client area.
        double width = SkillPanel.PanelWidth * unit;
        double left = anchor.Right - width;
        double top = anchor.Top;

        setDrawingInGame(inGame == InGameMode.Always || (inGame == InGameMode.Fullscreen && update.WindowCannotShow));

        place(window.ClientX + left, window.ClientY + top, width, SkillPanel.ExpandedHeight * unit, unit);
        requestAnalysis(update);

        double hoverHeight = (expanded ? SkillPanel.ExpandedHeight : SkillPanel.CollapsedHeight) * unit;
        bool hovered = update.Cursor is CursorPosition cursor
                       && cursor.X >= left && cursor.X <= left + width
                       && cursor.Y >= top && cursor.Y <= top + hoverHeight;

        if (hovered != expanded)
        {
            expanded = hovered;

            // In the window the panel fades by itself; for the game the fade is stepped below.
            if (!drawingInGame)
                panel.SetExpanded(expanded, animate: true);
        }

        show(update.Client!, window, left, top, width, unit);

        if (drawingInGame)
        {
            inGameWhere = (update.ProcessId, left, top, unit);
            stepInGameFade();
            presentInGame(update.ProcessId, left, top, unit);
        }
    }

    // On the clock's thread: have the window's thread draw the next picture, unless it still owes the last one.
    private void onTransitionTick()
    {
        if (Interlocked.Exchange(ref transitionTickQueued, 1) == 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(drawTransitionPicture));
    }

    private void drawTransitionPicture()
    {
        Volatile.Write(ref transitionTickQueued, 0);

        if (!shown || !drawingInGame)
        {
            transitionClock.Stop();
            return;
        }

        stepInGameFade();
        presentInGame(inGameWhere.ProcessId, inGameWhere.Left, inGameWhere.Top, inGameWhere.Unit);
    }

    /// <summary>Switches between showing the panel in this window and handing it to the game as a picture.</summary>
    private void setDrawingInGame(bool value)
    {
        if (value == drawingInGame)
            return;

        drawingInGame = value;
        Opacity = value ? 0 : 1;

        // Either way the panel starts out as it should end up, without a transition.
        transitionClock.Stop();
        inGameExpansion = inGameMoveTo = expanded ? 1 : 0;
        panel.SetExpansion(inGameExpansion);

        if (value)
        {
            inGameStale = true;
            log("no window can be shown over the game as it is now: drawing the panel inside the game instead");
        }
        else
        {
            clearInGame();
            log("back to showing the panel in the overlay's own window");
        }
    }

    /// <summary>
    /// Moves the panel to where it should be by now on its way open or shut, along the same curve and in
    /// the same time the window's own animation takes. Called with every update from the game and, while
    /// the panel is on its way, to the beat of <see cref="transitionClock"/>; each call that changes
    /// anything becomes one picture.
    /// </summary>
    private void stepInGameFade()
    {
        long now = Stopwatch.GetTimestamp();
        double target = expanded ? 1 : 0;

        if (target != inGameMoveTo)
        {
            // A new move, from wherever the last one got to. It counts as begun one picture ago, so that
            // this first call already shows some of it.
            inGameMoveFrom = inGameExpansion;
            inGameMoveTo = target;
            inGameMoveStart = now - (long)(Stopwatch.Frequency * transition_picture_milliseconds / 1000);

            movePictures = 0;
            moveLastPicture = now;
            moveLongestGap = 0;
            transitionClock.Start();
        }

        if (inGameExpansion == target)
            return;

        double length = SkillPanel.TransitionMilliseconds * Math.Abs(target - inGameMoveFrom);
        double time = length <= 0 ? 1 : (now - inGameMoveStart) * 1000.0 / Stopwatch.Frequency / length;

        inGameExpansion = time >= 1
            ? target
            : inGameMoveFrom + (target - inGameMoveFrom) * SkillPanel.Ease(time, opening: target > inGameMoveFrom);

        panel.SetExpansion(inGameExpansion);
        inGameStale = true;

        movePictures++;
        moveLongestGap = Math.Max(moveLongestGap, (now - moveLastPicture) * 1000.0 / Stopwatch.Frequency);
        moveLastPicture = now;

        if (inGameExpansion == target)
        {
            transitionClock.Stop();

            if (movesLogged < transitions_always_logged || moveLongestGap > uneven_gap_milliseconds)
            {
                movesLogged++;
                log($"drawing inside the game: {(target > inGameMoveFrom ? "unfolded" : "folded")} in "
                    + $"{(now - inGameMoveStart) * 1000.0 / Stopwatch.Frequency:F0} ms with {movePictures} pictures, longest gap {moveLongestGap:F1} ms");
            }
        }
    }

    private void presentInGame(int processId, double left, double top, double unit)
    {
        InGameHost? current = hostFor(processId);

        if (current == null)
            return;

        // Fully collapsed, only the radar's box is sent; the rest of the panel is empty then.
        var target = (
            (int)Math.Round(left),
            (int)Math.Round(top),
            (int)Math.Ceiling(SkillPanel.PanelWidth * unit),
            (int)Math.Ceiling((inGameExpansion > 0 ? SkillPanel.ExpandedHeight : SkillPanel.CollapsedHeight) * unit));

        if (inGameOnShow && !inGameStale && target == inGamePlacement)
            return;

        current.Present(target.Item1, target.Item2, target.Item3, target.Item4, renderPanel(target.Item3, target.Item4));

        inGamePlacement = target;
        inGameOnShow = true;
        inGameStale = false;
    }

    /// <summary>
    /// For checking without a game: the picture the game would be handed for a result, made the way the
    /// running overlay makes it (from this window, see-through and laid out for the given scale).
    /// </summary>
    /// <param name="expansion">How far open: 0 collapsed, 1 expanded, between them a step of the transition.</param>
    public (byte[] Pixels, int Width, int Height) RenderForGame(MapProfile? profile, IReadOnlyList<ModState> mods, string? problem, double unit, double expansion)
    {
        setDrawingInGame(true);
        place(0, 0, SkillPanel.PanelWidth * unit, SkillPanel.ExpandedHeight * unit, unit);
        panel.SetProfile(profile, mods, problem);

        if (!shown)
        {
            shown = true;
            Show();
        }

        return RenderStepForGame(unit, expansion);
    }

    /// <summary>
    /// For checking without a game: one more picture of what <see cref="RenderForGame"/> set up, the panel
    /// open by another amount. This is all the work one picture of a transition takes.
    /// </summary>
    public (byte[] Pixels, int Width, int Height) RenderStepForGame(double unit, double expansion)
    {
        panel.SetExpansion(expansion);
        inGameExpansion = inGameMoveTo = expansion;
        expanded = expansion > 0;

        int width = (int)Math.Ceiling(SkillPanel.PanelWidth * unit);
        int height = (int)Math.Ceiling((expansion > 0 ? SkillPanel.ExpandedHeight : SkillPanel.CollapsedHeight) * unit);

        // A copy: the buffer the pictures are rendered into is reused for the next one.
        return ((byte[])renderPanel(width, height).Clone(), width, height);
    }

    /// <summary>
    /// For checking without a game: starts the transition a hover would start, drawn and handed on the way
    /// it is in a game. It runs on this window's dispatcher; <see cref="TransitionRunning"/> tells when it is over.
    /// </summary>
    public void StartTransitionForGame(int processId, double unit, bool open)
    {
        inGameWhere = (processId, 30, 24, unit);
        expanded = open;

        stepInGameFade();
        presentInGame(processId, 30, 24, unit);
    }

    public bool TransitionRunning => transitionClock.IsRunning;

    /// <summary>The panel as the window would show it, as rows of BGRA with straight alpha.</summary>
    private byte[] renderPanel(int width, int height)
    {
        root.UpdateLayout();

        // At the window's own DPI the picture has exactly the pixels the window would put on screen.
        double dpi = 96 * VisualTreeHelper.GetDpi(this).DpiScaleX;

        // A fade is a handful of pictures of one size in a row: the same target and buffer serve them all.
        if (renderTarget == null || renderTarget.PixelWidth != width || renderTarget.PixelHeight != height || Math.Abs(renderTarget.DpiX - dpi) > 0.01)
            renderTarget = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
        else
            renderTarget.Clear();

        renderTarget.Render(root);

        // WPF renders with the colour multiplied by alpha; the library in the game blends with straight alpha.
        var straight = new FormatConvertedBitmap(renderTarget, PixelFormats.Bgra32, null, 0);

        if (renderedPixels.Length != width * height * 4)
            renderedPixels = new byte[width * height * 4];

        straight.CopyPixels(renderedPixels, width * 4, 0);
        return renderedPixels;
    }

    private InGameHost? hostFor(int processId)
    {
        if (processId != hostGame)
        {
            hostGame = processId;
            hostFailures = 0;
            hostRetryAfter = DateTime.MinValue;
        }

        if (host != null && host.HasExited)
        {
            hostFailures++;
            hostRetryAfter = DateTime.UtcNow + in_game_retry_delay;
            log(hostFailures >= in_game_attempts
                ? "drawing inside the game: the helper stopped again; not trying any more for this run of the game"
                : $"drawing inside the game: the helper stopped; trying again in {in_game_retry_delay.TotalSeconds:F0} s");
            dropHost();
        }

        if (host == null)
        {
            if (hostFailures >= in_game_attempts || DateTime.UtcNow < hostRetryAfter)
                return null;

            host = InGameHost.Start(processId, log);

            // If it cannot even be started (no Node.js, files missing), trying again changes nothing.
            if (host == null)
                hostFailures = in_game_attempts;

            inGameOnShow = false;
            inGameStale = true;
        }

        return host;
    }

    private void clearInGame()
    {
        if (!inGameOnShow)
            return;

        inGameOnShow = false;

        if (host != null && !host.HasExited)
            host.Clear();
    }

    private void dropHost()
    {
        host?.Dispose();
        host = null;
        inGameOnShow = false;
    }

    private string? reasonToHide(WatcherUpdate update)
    {
        if (update.Client == null)
            return "no game is running";

        if (update.HiddenBecause != null)
            return $"{update.Client}: {update.HiddenBecause}";

        if (update.Anchor == null)
            return $"{update.Client}: the song select layout is not known yet";

        if (update.Window == null)
            return $"{update.Client} has no window";

        if (update.Window.Value.IsMinimized)
            return $"{update.Client} is minimised";

        if (requireForeground && !update.Window.Value.IsForeground)
            return $"{update.Client} is not the foreground window";

        return null;
    }

    private void place(double x, double y, double width, double height, double unit)
    {
        var target = ((int)Math.Round(x), (int)Math.Round(y), (int)Math.Ceiling(width), (int)Math.Ceiling(height));

        if (target != placement)
        {
            placement = target;
            Native.SetWindowPos(handle, Native.HWND_TOPMOST, target.Item1, target.Item2, target.Item3, target.Item4,
                Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }

        // WPF lays out in 1/96 inch units; the panel is designed in lazer UI units.
        double pixelsPerWpfUnit = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double scale = unit / pixelsPerWpfUnit;

        if (Math.Abs(panelScale.ScaleX - scale) > 0.0001)
        {
            panelScale.ScaleX = scale;
            panelScale.ScaleY = scale;
            inGameStale = true;
        }

        // The panel fits its text to the pixels, for which it has to know the scale it really gets.
        if (panel.SetTextScale(panelScale.ScaleX, pixelsPerWpfUnit))
            inGameStale = true;
    }

    /// <summary>Starts an analysis whenever the selected beatmap or the selected mods change.</summary>
    private void requestAnalysis(WatcherUpdate update)
    {
        bool hasBeatmap = update.BeatmapKey != null && (update.BeatmapPath != null || update.OnlineBeatmap != null);
        string key = hasBeatmap ? AnalysisWorker.KeyFor(update.BeatmapKey!, update.Mods) : string.Empty;

        if (key == requestedKey)
            return;

        requestedKey = key;
        requestedMods = update.Mods;

        inGameStale = true;

        if (key.Length == 0)
        {
            panel.SetProfile(null, update.Mods, "no beatmap");
            return;
        }

        // Keep the previous numbers off screen while the new ones are computed; they belong to another map.
        panel.SetProfile(null, update.Mods, "analysing…");
        analysis.Request(key, update.BeatmapPath, update.OnlineBeatmap, update.Mods);
    }

    // Called on the analysis thread.
    private void onAnalysed(AnalysisResult result)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            // The player may have moved on to another map while this one was being analysed.
            if (result.Key != requestedKey)
                return;

            panel.SetProfile(result.Profile, requestedMods, result.Problem);
            inGameStale = true;

            if (result.Profile is MapProfile profile)
            {
                string standingOut = string.Join(", ", Enum.GetValues<Indicator>()
                                                           .OrderByDescending(profile.Percentile)
                                                           .Take(3)
                                                           .Select(i => $"{i.Label()} {i.Format(profile[i])} (P{(profile.Percentile(i) * 100).ToString("0", CultureInfo.InvariantCulture)})"));
                log($"analysed: {profile.StarRatingText}* with {requestedMods.Count} mod(s); stands out in {standingOut}");
            }
            else
                log($"not analysed: {result.Problem}");
        }));
    }

    private void show(string client, WindowPlacement window, double left, double top, double width, double unit)
    {
        if (shown)
            return;

        shown = true;
        hiddenBecause = string.Empty;
        Show();
        Native.SetWindowPos(handle, Native.HWND_TOPMOST, placement.X, placement.Y, placement.Width, placement.Height,
            Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);

        log($"overlay shown over {client} at screen ({placement.X}, {placement.Y}), {placement.Width}x{placement.Height} px; "
            + $"collapsed box at game ({left:F0}, {top:F0}) size {width:F0}x{SkillPanel.CollapsedHeight * unit:F0}; "
            + $"game window {window.ClientWidth}x{window.ClientHeight}, {unit:F3} px per panel unit");
    }

    private void hide(string reason)
    {
        if (shown)
        {
            shown = false;
            Hide();

            // Whatever state a transition was in, the panel comes back collapsed.
            transitionClock.Stop();
            expanded = false;
            inGameExpansion = inGameMoveTo = 0;
            panel.SetExpanded(false, animate: false);
        }

        clearInGame();

        if (reason != hiddenBecause)
        {
            hiddenBecause = reason;
            log($"overlay hidden: {reason}");
        }
    }
}
