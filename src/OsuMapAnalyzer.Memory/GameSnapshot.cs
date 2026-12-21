using System.Collections.Generic;
using System.IO;

namespace OsuMapAnalyzer.Memory;

public sealed record ScreenState(string TypeName, bool IsSongSelect)
{
    /// <summary>"SoloSongSelect" for "osu.Game.Screens.Select.SoloSongSelect".</summary>
    public string ShortName => TypeName.Substring(TypeName.LastIndexOf('.') + 1);
}

public sealed record BeatmapState(
    string? Md5,
    string? FileHash,
    int OnlineId,
    string? Artist,
    string? Title,
    string? DifficultyName,
    string? Ruleset,
    double StarRating);

public sealed record ModState(string TypeName, double? SpeedChange)
{
    /// <summary>"OsuModDoubleTime" for "osu.Game.Rulesets.Osu.Mods.OsuModDoubleTime".</summary>
    public string ShortName => TypeName.Substring(TypeName.LastIndexOf('.') + 1);
}

/// <summary>The in-game cursor, in pixels from the top-left of the game window's client area.</summary>
public readonly record struct CursorPosition(float X, float Y);

/// <summary>
/// Where a piece of lazer's UI currently is. The edges are in pixels from the top-left of the game window's
/// client area; <see cref="PixelsPerUnit"/> converts lazer's own UI units (which follow window size and the
/// UI scaling setting) to pixels.
/// </summary>
public readonly record struct ScreenRegion(float Left, float Top, float Right, float Bottom, float PixelsPerUnit)
{
    public float Width => Right - Left;
    public float Height => Bottom - Top;
}

/// <summary>
/// The beatmap shown in lazer's beatmap info overlay: what opens when a beatmap is picked in the beatmap
/// listing or from a link. It comes from the website and need not be in the player's library.
/// </summary>
/// <param name="OnlineId">The selected difficulty's online id; 0 while the overlay has nothing loaded.</param>
/// <param name="Checksum">The MD5 of that difficulty's .osu file as the website has it.</param>
/// <param name="RulesetId">0 osu!, 1 osu!taiko, 2 osu!catch, 3 osu!mania.</param>
/// <param name="Overlay">Where the whole overlay is on screen; null for any region not laid out yet.</param>
/// <param name="Header">Where the header's picture is, which scrolls with the overlay's content.</param>
/// <param name="Text">Where the column with title, mapper and difficulties is, inside the header.</param>
/// <param name="CoveredBy">The type name of an overlay drawn on top of this one (a dialog ...), or null.</param>
public sealed record OnlineBeatmapView(
    int OnlineId,
    string? Checksum,
    string? DifficultyName,
    double StarRating,
    int RulesetId,
    ScreenRegion? Overlay,
    ScreenRegion? Header,
    ScreenRegion? Text,
    string? CoveredBy);

/// <summary>
/// One read of the game's state. Each part is read independently; a part that could not be read is null/empty
/// and explained in <see cref="Problems"/>.
/// </summary>
/// <param name="SelectedRuleset">The game mode selected in the toolbar: "osu", "taiko", "fruits" or "mania".</param>
/// <param name="OpenOverlay">
/// The type name of an overlay that is open on top of the screen (mod select, settings, chat ...), or null.
/// Overlays that stay in the top-right corner are not reported.
/// </param>
/// <param name="OnlineBeatmap">What the beatmap info overlay shows, or null while that overlay is closed.</param>
public sealed record GameSnapshot(
    ScreenState? Screen,
    BeatmapState? Beatmap,
    IReadOnlyList<ModState> Mods,
    CursorPosition? Cursor,
    ScreenRegion? TitleWedge,
    string? SelectedRuleset,
    string? OpenOverlay,
    OnlineBeatmapView? OnlineBeatmap,
    IReadOnlyList<string> Problems);

/// <summary>One score on the leaderboard the game has loaded.</summary>
/// <param name="Misses">Missed objects, or -1 if the score carries no hit statistics.</param>
public sealed record LeaderboardScore(long TotalScore, int MaxCombo, double Accuracy, int Misses, string? ModsJson, bool IsLegacy, double? PerformancePoints);

/// <summary>
/// The online leaderboard lazer has loaded for song select. Not needed to analyse a map; it is how the
/// analysis can be checked against how players actually fare on a map.
/// </summary>
/// <param name="BeatmapOnlineId">The beatmap the scores belong to, which lags behind the selection while loading.</param>
/// <param name="TotalScores">How many scores exist online, of which only the top ones are loaded.</param>
/// <param name="Loading">A request for another beatmap's scores is still under way.</param>
public sealed record LeaderboardState(int BeatmapOnlineId, int TotalScores, bool Loading, IReadOnlyList<LeaderboardScore> TopScores);

/// <summary>lazer keeps every imported file under "files", named by its SHA-256 and fanned out by prefix.</summary>
public static class LazerFileStore
{
    public static string PathFor(string dataDirectory, string fileHash) =>
        Path.Combine(dataDirectory, "files", fileHash.Substring(0, 1), fileHash.Substring(0, 2), fileHash);
}
