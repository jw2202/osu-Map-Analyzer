using System;
using System.Collections.Generic;
using System.Globalization;
using osu.Game.Utils;

namespace OsuMapAnalyzer.Engine;

/// <summary>
/// The eight axes of the radar, ordered so that neighbours are related (the last meets the first). Each is
/// one thing a player would say about a map; where two indicators measure sides of the same thing they
/// share an axis, which shows whichever of them the map has more of.
/// </summary>
public enum RadarAxis
{
    /// <summary>Short, quick jumps that turn.</summary>
    Narrow,

    /// <summary>Angles that are unusual for their tempo and spacing.</summary>
    Angles,

    /// <summary>Aim control: within one steady rhythm the spacing or the angle keeps changing.</summary>
    Control,

    Sliders,
    Overlaps,
    Rhythm,

    /// <summary>What has to be kept up: a long run of quick notes, or simply a great many objects.</summary>
    Stamina,

    /// <summary>How far apart things are: fast cursor travel (wide jumps), or streams with spaced-out notes.</summary>
    Spacing,
}

/// <summary>A mod as selected in the game: its full type name plus the settings that change the analysis.</summary>
public sealed record ModSetting(string TypeName, double? SpeedChange = null);

/// <summary>
/// The result of analysing one beatmap with one set of mods.
/// </summary>
/// <param name="StarRating">The game's star rating with the given mods, shown for orientation and used to pick comparable maps.</param>
/// <param name="MaxCombo">The highest combo the map allows.</param>
/// <param name="Values">Each indicator's measured value, in its own unit (see <see cref="Indicator"/>).</param>
/// <param name="Percentiles">
/// For each indicator, the share (0 to 1) of similarly rated reference maps with a lower value. Around 0.5
/// the map has as much of it as its star rating suggests; near 1 it has far more.
/// </param>
/// <param name="Levels">
/// For each indicator, where the value stands (0 to 1) among all reference maps, easy and hard alike: the
/// scale on which a harder map comes out bigger than an easier one.
/// </param>
/// <param name="TypicalLevels">For each indicator, the level of a typical map of similar star rating.</param>
/// <param name="AxisLevels">For each radar axis, the level it shows.</param>
/// <param name="AxisTypicalLevels">For each radar axis, where a typical map of similar star rating is on it.</param>
/// <param name="ReferenceCount">How many reference maps the comparison is based on in total.</param>
public sealed record MapProfile(
    double StarRating,
    int MaxCombo,
    IReadOnlyDictionary<Indicator, double> Values,
    IReadOnlyDictionary<Indicator, double> Percentiles,
    IReadOnlyDictionary<Indicator, double> Levels,
    IReadOnlyDictionary<Indicator, double> TypicalLevels,
    IReadOnlyDictionary<RadarAxis, double> AxisLevels,
    IReadOnlyDictionary<RadarAxis, double> AxisTypicalLevels,
    double ClockRate,
    double CircleSize,
    double ApproachRate,
    double OverallDifficulty,
    int ObjectCount,
    double LengthSeconds,
    int ReferenceCount)
{
    /// <summary>The star rating as the game writes it (see <see cref="WriteStarRating"/>).</summary>
    public string StarRatingText => WriteStarRating(StarRating);

    /// <summary>
    /// Writes a star rating the way the game writes it: cut off after two decimals, not rounded (4.757 is
    /// "4.75" in lazer, in stable and on the website), so that the number is the one the player sees there.
    /// </summary>
    public static string WriteStarRating(double starRating) =>
        FormatUtils.FloorToDecimalDigits(starRating, 2).ToString("0.00", CultureInfo.InvariantCulture);

    public double this[Indicator indicator] => Values.TryGetValue(indicator, out double value) ? value : 0;

    public double Percentile(Indicator indicator) => Percentiles.TryGetValue(indicator, out double value) ? value : 0;

    public double Level(Indicator indicator) => Levels.TryGetValue(indicator, out double value) ? value : 0;

    public double TypicalLevel(Indicator indicator) => TypicalLevels.TryGetValue(indicator, out double value) ? value : 0;

    /// <summary>The level shown on a radar axis (see <see cref="Comparison.AxisLevels"/>).</summary>
    public double Axis(RadarAxis axis) => AxisLevels.TryGetValue(axis, out double value) ? value : 0;

    /// <summary>Where a typical map of similar star rating is on a radar axis.</summary>
    public double TypicalAxis(RadarAxis axis) => AxisTypicalLevels.TryGetValue(axis, out double value) ? value : 0;
}

public static class RadarAxisInfo
{
    private static readonly Indicator[] control = { Indicator.SpacingChanges, Indicator.AngleChanges };
    private static readonly Indicator[] stamina = { Indicator.LongestRun, Indicator.ObjectCount };
    private static readonly Indicator[] spacing = { Indicator.CursorSpeed, Indicator.SpacedStreams };

    /// <summary>
    /// The indicators an axis stands for. Where there are several, the axis shows whichever of them the
    /// map has most of (see <see cref="Comparison.AxisLevels"/>).
    /// </summary>
    public static IReadOnlyList<Indicator> Indicators(this RadarAxis axis) => axis switch
    {
        RadarAxis.Narrow => new[] { Indicator.NarrowFastJumps },
        RadarAxis.Angles => new[] { Indicator.UnusualAngles },
        RadarAxis.Control => control,
        RadarAxis.Sliders => new[] { Indicator.SliderSpeed },
        RadarAxis.Overlaps => new[] { Indicator.Overlaps },
        RadarAxis.Rhythm => new[] { Indicator.RhythmChanges },
        RadarAxis.Stamina => stamina,
        RadarAxis.Spacing => spacing,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public static string Label(this RadarAxis axis) => axis.ToString();
}
