using System;
using System.Collections.Generic;
using OsuMapAnalyzer.Memory;

namespace OsuMapAnalyzer.Overlay;

/// <summary>
/// Where the panel goes on the game's song select: the top-right corner of its collapsed box, in pixels from
/// the top-left of the game window's client area, and how many pixels one panel unit is.
/// </summary>
internal readonly record struct PanelAnchor(double Right, double Top, double PixelsPerUnit);

/// <summary>
/// What the overlay needs to know about the game right now, whichever client it is.
/// </summary>
/// <param name="Client">"lazer" or "stable"; null while no game can be read.</param>
/// <param name="ProcessId">The game's process, or 0 while no game can be read.</param>
/// <param name="HiddenBecause">Why the panel must not show (not on song select, another game mode ...), or null.</param>
/// <param name="BeatmapPath">The selected beatmap's .osu file, or null if there is none on disk.</param>
/// <param name="OnlineBeatmap">A beatmap looked at online, whose file has to be fetched; null otherwise.</param>
/// <param name="BeatmapKey">Something that changes whenever the beatmap's content does (a hash of the file).</param>
/// <param name="Cursor">The cursor, in pixels from the top-left of the game window's client area.</param>
/// <param name="WindowCannotShow">
/// The game owns the screen in a way that keeps every other window off it (osu!stable in fullscreen): the
/// panel can then only be shown by drawing it inside the game's own frame.
/// </param>
internal sealed record WatcherUpdate(
    string? Client,
    int ProcessId,
    string? HiddenBecause,
    PanelAnchor? Anchor,
    string? BeatmapPath,
    OnlineBeatmap? OnlineBeatmap,
    string? BeatmapKey,
    IReadOnlyList<ModState> Mods,
    CursorPosition? Cursor,
    WindowPlacement? Window,
    bool WindowCannotShow)
{
    public static readonly WatcherUpdate NoGame = new WatcherUpdate(null, 0, null, null, null, null, null, Array.Empty<ModState>(), null, null, false);
}

/// <summary>One running game the overlay is attached to.</summary>
internal interface IGameSession : IDisposable
{
    /// <summary>"lazer" or "stable".</summary>
    string Client { get; }

    int ProcessId { get; }

    /// <summary>Reads the game's current state.</summary>
    /// <exception cref="Exception">The game can no longer be read (it closed).</exception>
    WatcherUpdate Read();
}
