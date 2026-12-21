using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace OsuMapAnalyzer.Engine;

/// <summary>
/// How often each turning angle occurs in reference maps, separately for every combination of tempo and
/// spacing. This is what makes "an unusual angle" a statement of fact: an angle is unusual when mappers
/// rarely use it for movements of that speed and size.
/// </summary>
public sealed class AngleFrequency
{
    public const int AngleClasses = 6;

    private const string resource_name = "angle-frequency.tsv";
    private const int spacing_classes = 7;
    private const int contexts = 8 * spacing_classes;

    // An angle class counts as unusual when fewer than 15% of comparable turns use it. With six classes an
    // evenly used one would hold 17%, so this means "used less than its even share".
    private const double rare_below = 0.15;

    // With fewer observations than this, nothing can be said about what is usual in a context.
    private const double minimum_observations = 300;

    // The most one map may add to one cell. Without it a single map that repeats one pattern hundreds of
    // times would decide by itself what counts as usual at its tempo and spacing.
    private const int maximum_per_map = 40;

    private readonly double[,] counts = new double[contexts, AngleClasses];

    public static AngleFrequency Default { get; } = loadEmbedded();

    /// <summary>
    /// Classifies a movement by the time since the previous object (ms) and its length in osu! pixels.
    /// </summary>
    /// <remarks>
    /// Pixels rather than circle diameters: which angles a hand is used to depends on how far it travels, not
    /// on how big the target is. Measured in diameters, a map with small circles is compared with far wider
    /// jumps than it has, and Hard Rock would make the very same pattern count as more unusual.
    /// </remarks>
    public static int ContextOf(double intervalMs, double distancePixels) =>
        bin(intervalMs, 70, 90, 110, 140, 180, 250, 400) * spacing_classes + bin(distancePixels, 22, 51, 88, 146, 219, 329);

    /// <summary>Adds the turns of one reference map.</summary>
    public void Add(IEnumerable<TurnKind> turnsOfOneMap)
    {
        foreach (var kind in turnsOfOneMap.GroupBy(t => t))
            counts[kind.Key.Context, kind.Key.AngleClass] += Math.Min(kind.Count(), maximum_per_map);
    }

    public bool IsRare(TurnKind turn)
    {
        double total = 0;

        for (int a = 0; a < AngleClasses; a++)
            total += counts[turn.Context, a];

        return total >= minimum_observations && counts[turn.Context, turn.AngleClass] / total < rare_below;
    }

    /// <summary>The share of a map's turns that use an angle that is rare for their tempo and spacing.</summary>
    public double RareShare(IReadOnlyList<TurnKind> turns) => turns.Count < 30 ? 0 : turns.Count(IsRare) / (double)turns.Count;

    public void Write(TextWriter writer)
    {
        for (int c = 0; c < contexts; c++)
            writer.WriteLine(string.Join("\t", Enumerable.Range(0, AngleClasses).Select(a => counts[c, a].ToString("0", CultureInfo.InvariantCulture))));
    }

    public static AngleFrequency Read(TextReader reader)
    {
        var frequency = new AngleFrequency();

        for (int c = 0; c < contexts && reader.ReadLine() is string line; c++)
        {
            string[] cells = line.Split('\t');

            for (int a = 0; a < Math.Min(AngleClasses, cells.Length); a++)
                frequency.counts[c, a] = double.Parse(cells[a], CultureInfo.InvariantCulture);
        }

        return frequency;
    }

    private static AngleFrequency loadEmbedded()
    {
        using Stream? stream = typeof(AngleFrequency).Assembly.GetManifestResourceStream(resource_name);

        if (stream == null)
            return new AngleFrequency();

        using var reader = new StreamReader(stream);
        return Read(reader);
    }

    private static int bin(double value, params double[] edges)
    {
        int index = 0;

        while (index < edges.Length && value >= edges[index])
            index++;

        return index;
    }
}
