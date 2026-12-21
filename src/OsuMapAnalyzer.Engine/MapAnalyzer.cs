using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu;
using osu.Game.Utils;

namespace OsuMapAnalyzer.Engine;

/// <summary>Thrown when a beatmap cannot be analysed, e.g. because it is not an osu! standard map.</summary>
public sealed class AnalysisException : Exception
{
    public AnalysisException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>A beatmap's measurements before they are compared with reference maps.</summary>
public sealed record MeasuredMap(double StarRating, int MaxCombo, PatternMeasurement Measurement, double ClockRate, double CircleSize, double ApproachRate, double OverallDifficulty);

public static class MapAnalyzer
{
    /// <summary>Analyses a .osu file with the given mods and compares it with the reference maps.</summary>
    /// <exception cref="AnalysisException">The file is not an analysable osu! standard beatmap.</exception>
    public static MapProfile Analyze(string osuFilePath, IEnumerable<ModSetting>? mods = null)
    {
        MeasuredMap measured = Measure(osuFilePath, mods);
        IReadOnlyDictionary<Indicator, double> values = ValuesOf(measured, AngleFrequency.Default);
        Comparison comparison = ReferenceMaps.Default.Compare(measured.StarRating, values);

        return new MapProfile(
            measured.StarRating,
            measured.MaxCombo,
            values,
            comparison.Percentiles,
            comparison.Levels,
            comparison.TypicalLevels,
            comparison.AxisLevels,
            comparison.AxisTypicalLevels,
            measured.ClockRate,
            measured.CircleSize,
            measured.ApproachRate,
            measured.OverallDifficulty,
            measured.Measurement.ObjectCount,
            measured.Measurement.LengthSeconds,
            ReferenceMaps.Default.Count);
    }

    /// <summary>All indicator values of a measured map, including the one that depends on how common its angles are.</summary>
    public static IReadOnlyDictionary<Indicator, double> ValuesOf(MeasuredMap measured, AngleFrequency frequency) =>
        new Dictionary<Indicator, double>(measured.Measurement.Values)
        {
            [Indicator.UnusualAngles] = frequency.RareShare(measured.Measurement.Turns),
        };

    /// <summary>Measures a .osu file without comparing it to anything. Used to build the reference data.</summary>
    /// <exception cref="AnalysisException">The file is not an analysable osu! standard beatmap.</exception>
    public static MeasuredMap Measure(string osuFilePath, IEnumerable<ModSetting>? mods = null)
    {
        // The decoder would happily read a taiko, catch or mania map as if it were osu! standard and produce
        // meaningless numbers, so the mode is checked up front.
        int mode = readMode(osuFilePath);

        if (mode != 0)
            throw new AnalysisException($"Not an osu! standard map ({modeName(mode)})");

        var ruleset = new OsuRuleset();
        Mod[] modInstances = createMods(mods ?? Array.Empty<ModSetting>());

        try
        {
            // lazer's code reads the file and applies the mods (circle size, flips, stacking, slider paths).
            var working = new FlatWorkingBeatmap(osuFilePath);
            IBeatmap playable = working.GetPlayableBeatmap(ruleset.RulesetInfo, modInstances);
            double clockRate = ModUtils.CalculateRateWithMods(modInstances);

            PatternMeasurement measurement = PatternMeasurement.Of(playable, clockRate)
                                             ?? throw new AnalysisException("Too few objects to analyse");

            // The star rating is only a label here: it is displayed, and it selects the maps to compare with.
            var attributes = ruleset.CreateDifficultyCalculator(working).Calculate(modInstances);

            return new MeasuredMap(attributes.StarRating, attributes.MaxCombo, measurement, clockRate, playable.Difficulty.CircleSize, playable.Difficulty.ApproachRate, playable.Difficulty.OverallDifficulty);
        }
        catch (AnalysisException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new AnalysisException($"Could not read the beatmap: {e.Message}", e);
        }
    }

    /// <summary>The "Mode" value from the file's [General] section: 0 osu!, 1 taiko, 2 catch, 3 mania.</summary>
    private static int readMode(string osuFilePath)
    {
        try
        {
            bool inGeneral = false;

            foreach (string raw in File.ReadLines(osuFilePath))
            {
                string line = raw.Trim();

                if (line.Length > 0 && line[0] == '[')
                {
                    if (inGeneral)
                        break;

                    inGeneral = line == "[General]";
                    continue;
                }

                if (inGeneral && line.StartsWith("Mode", StringComparison.Ordinal))
                {
                    int colon = line.IndexOf(':');

                    if (colon > 0 && int.TryParse(line.AsSpan(colon + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mode))
                        return mode;
                }
            }

            // Files from before other modes existed have no Mode line.
            return 0;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            throw new AnalysisException($"Could not read the beatmap: {e.Message}", e);
        }
    }

    private static string modeName(int mode) => mode switch
    {
        1 => "osu!taiko",
        2 => "osu!catch",
        3 => "osu!mania",
        _ => $"mode {mode}",
    };

    private static Mod[] createMods(IEnumerable<ModSetting> settings)
    {
        var mods = new List<Mod>();

        foreach (ModSetting setting in settings)
        {
            // Mods of other rulesets (the player has another mode selected) have no meaning for this analysis.
            Type? type = typeof(OsuRuleset).Assembly.GetType(setting.TypeName);

            if (type == null || !typeof(Mod).IsAssignableFrom(type) || type.IsAbstract)
                continue;

            var mod = (Mod)Activator.CreateInstance(type)!;

            if (mod is ModRateAdjust rateAdjust && setting.SpeedChange is double rate)
                rateAdjust.SpeedChange.Value = rate;

            mods.Add(mod);
        }

        return mods.ToArray();
    }
}
