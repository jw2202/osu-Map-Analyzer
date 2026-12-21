using System;
using System.Globalization;

namespace OsuMapAnalyzer.Engine;

public enum IndicatorGroup
{
    Aim,
    Tapping,
    Sliders,
    Reading,
}

/// <summary>
/// What is measured about a beatmap. Every indicator is computed from where the objects are and when they
/// are hit, in physical units (seconds, circle diameters, degrees); none of them goes through the game's
/// star rating or performance formulas. Declaration order is display order.
/// </summary>
/// <remarks>
/// The set was chosen against two independent sources: the tags players vote onto beatmaps (does an
/// indicator pick out the maps people call "tech", "slider tech", "finger control", "overlaps" ...) and
/// leaderboards (do maps with more of it have fewer full combos than maps of the same star rating). It was
/// then checked against what mappoolers themselves say their maps test, on lower-rated tournament pools:
/// maps listed as stream, alt, tech or low approach rate stand out in the matching indicators.
/// Cursor speed and tap rate are the two things the star rating mainly rewards; they are listed so that
/// the rest can be read against them.
/// <para>
/// Spaced streams was added later, after a map made of wide streams showed nothing but its length and
/// its runs: among maps of one star rating the wide streams of one are outrun by the jumps of the others
/// in cursor speed, and nothing else looked at the spacing inside streams. Of several ways to measure it,
/// this one best picked out the maps players tag "spaced streams" (85 where the best earlier indicator
/// reached 77, and 82 when compared with other stream maps only). On the radar it shares the Spacing axis
/// with Cursor speed: how far apart things are, in jumps or in streams. The first version took any note
/// of a quick run that was far enough from the last, and so called a map of 1/2 jumps at 300 BPM a spaced
/// stream; requiring the step to carry on from the one before took that map from 59% to 4% and left the
/// tags as they were, since few maps have jumps that fast.
/// </para>
/// </remarks>
public enum Indicator
{
    /// <summary>
    /// Share of objects reached by a short, quick movement that turns: 0.5 to 2 circle diameters, in at
    /// most 130 ms, changing direction by at least 60 degrees.
    /// </summary>
    NarrowFastJumps,

    /// <summary>Share of turns whose angle is uncommon for that tempo and spacing among reference maps.</summary>
    UnusualAngles,

    /// <summary>How much the spacing varies within stretches of one steady rhythm (standard deviation relative to the mean).</summary>
    SpacingChanges,

    /// <summary>Share of turns in a steady rhythm whose angle differs from the previous turn's by more than 45 degrees.</summary>
    AngleChanges,

    /// <summary>Distance the cursor travels per second during the busiest part of the map, in circle diameters.</summary>
    CursorSpeed,

    /// <summary>
    /// Share of objects that are notes of a stream lying at least 0.8 circle diameters from the note before
    /// and reached without turning by more than 60 degrees. A stream is at least eight notes in a row, each
    /// at most 110 ms after the last (1/4 notes at 136 BPM or faster); in an ordinary one the notes are
    /// about half a diameter apart. The turn is what keeps very fast jumps out.
    /// </summary>
    SpacedStreams,

    /// <summary>Changes of rhythm per second between quick notes, during the busiest part of the map.</summary>
    RhythmChanges,

    /// <summary>Length in seconds of the longest run of objects hit at one constant fast rate.</summary>
    LongestRun,

    /// <summary>Hits per second during the busiest part of the map.</summary>
    TapRate,

    /// <summary>Number of objects to hit: how long the map has to be held together.</summary>
    ObjectCount,

    /// <summary>Speed of the map's faster sliders (90th percentile), in circle diameters per second.</summary>
    SliderSpeed,

    /// <summary>Distance travelled along sliders at least three circle diameters long, per second of the map.</summary>
    SliderTravel,

    /// <summary>Share of sliders whose speed differs from the previous slider's by more than a quarter.</summary>
    SliderSpeedChanges,

    /// <summary>Share of objects that are sliders shorter than one circle diameter.</summary>
    KickSliders,

    /// <summary>Share of objects that, while they are the next target, already have a later object waiting on the same spot.</summary>
    Overlaps,

    /// <summary>
    /// Average number of separate things on screen when an object is hit: upcoming objects, with a run of
    /// quick, closely spaced notes counted once.
    /// </summary>
    OnScreen,
}

public static class IndicatorInfo
{
    public static IndicatorGroup Group(this Indicator indicator) => indicator switch
    {
        Indicator.RhythmChanges or Indicator.LongestRun or Indicator.TapRate or Indicator.ObjectCount => IndicatorGroup.Tapping,
        Indicator.SliderSpeed or Indicator.SliderTravel or Indicator.SliderSpeedChanges or Indicator.KickSliders => IndicatorGroup.Sliders,
        Indicator.Overlaps or Indicator.OnScreen => IndicatorGroup.Reading,
        _ => IndicatorGroup.Aim,
    };

    public static string Label(this IndicatorGroup group) => group switch
    {
        IndicatorGroup.Tapping => "Tapping · stamina",
        _ => group.ToString(),
    };

    public static string Label(this Indicator indicator) => indicator switch
    {
        Indicator.NarrowFastJumps => "Narrow fast jumps",
        Indicator.UnusualAngles => "Unusual angles",
        Indicator.SpacingChanges => "Spacing changes",
        Indicator.AngleChanges => "Angle changes",
        Indicator.CursorSpeed => "Cursor speed",
        Indicator.SpacedStreams => "Spaced streams",
        Indicator.RhythmChanges => "Rhythm changes",
        Indicator.LongestRun => "Longest run",
        Indicator.TapRate => "Tap rate",
        Indicator.ObjectCount => "Objects",
        Indicator.SliderSpeed => "Slider speed",
        Indicator.SliderTravel => "Slider travel",
        Indicator.SliderSpeedChanges => "Speed changes",
        Indicator.KickSliders => "Kick sliders",
        Indicator.Overlaps => "Overlaps",
        Indicator.OnScreen => "On screen",
        _ => indicator.ToString(),
    };

    /// <summary>The value with its unit, as shown to the player. "D" is one circle diameter.</summary>
    public static string Format(this Indicator indicator, double value) => indicator switch
    {
        Indicator.TapRate or Indicator.RhythmChanges => number(value, "0.#") + "/s",
        Indicator.CursorSpeed or Indicator.SliderSpeed => number(value, "0") + " D/s",
        Indicator.SliderTravel => number(value, "0.0") + " D/s",
        Indicator.LongestRun => number(value, "0.0") + " s",
        Indicator.ObjectCount => number(value, "0"),
        Indicator.OnScreen => number(value, "0.0"),
        _ => number(value * 100, "0") + "%",
    };

    private static string number(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
}
