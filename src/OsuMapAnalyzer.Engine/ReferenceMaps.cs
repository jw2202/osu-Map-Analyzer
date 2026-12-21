using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace OsuMapAnalyzer.Engine;

/// <summary>How one map's indicator values compare with the reference maps. All shares are 0 to 1.</summary>
/// <param name="Percentiles">
/// For each indicator, the share of reference maps of similar star rating with a lower value: how much more
/// of it the map has than its star rating suggests. 0.5 is what the rating would lead one to expect.
/// </param>
/// <param name="Levels">
/// For each indicator, the share of all reference maps with a lower value, every star level counting equally:
/// how much of it the map has, on one scale for easy and hard maps alike.
/// </param>
/// <param name="TypicalLevels">For each indicator, the level of a typical map of similar star rating.</param>
/// <param name="AxisLevels">
/// For each radar axis, the level it shows. An axis that stands for one indicator shows that indicator's
/// level. One that stands for several takes the highest of their levels and ranks it once more among all
/// reference maps, each of which is taken by its own highest: so that this axis, too, reads "more of it
/// than this share of maps" (the highest of several levels alone runs higher than that). An indicator
/// the map has none of counts as the lowest level there, not as the middle of all the maps that have none.
/// </param>
/// <param name="AxisTypicalLevels">For each radar axis, where a typical map of similar star rating is on it.</param>
public sealed record Comparison(
    IReadOnlyDictionary<Indicator, double> Percentiles,
    IReadOnlyDictionary<Indicator, double> Levels,
    IReadOnlyDictionary<Indicator, double> TypicalLevels,
    IReadOnlyDictionary<RadarAxis, double> AxisLevels,
    IReadOnlyDictionary<RadarAxis, double> AxisTypicalLevels);

/// <summary>
/// The maps a beatmap is compared with: tournament mappool maps (measured with the mod of their slot) and
/// ranked maps. The game's star rating is used here for two things only: to pick out maps of similar rating,
/// so that a percentile answers "how much more of this does the map have than its star rating would suggest",
/// and to give every star level the same say in the level scale.
/// </summary>
public sealed class ReferenceMaps
{
    private const string resource_name = "reference-maps.tsv";

    // How close in star rating a reference map has to be to count as "similar".
    private const double star_rating_bandwidth = 0.6;

    // With fewer similar maps than this (weighted), a percentile would be too coarse.
    private const double minimum_similar_maps = 25;

    // The level scale gives every star level between these two the same say. Maps rated lower or higher
    // count as the lowest or highest level: there are too few of them to tell their levels apart.
    private const double lowest_level_stars = 4;
    private const double highest_level_stars = 9.5;

    // How finely "the same star level" is resolved when the reference maps are levelled out.
    private const double level_bandwidth = 0.3;

    private static readonly Indicator[] indicators = Enum.GetValues<Indicator>();
    private static readonly RadarAxis[] axes = Enum.GetValues<RadarAxis>();

    private readonly double[] starRatings;
    private readonly double[][] valuesByIndicator;

    // For the level scale: a weight for every reference map, and per indicator the maps by rising value
    // and the scale read off them.
    private readonly double[] levelWeights;
    private readonly double totalLevelWeight;
    private readonly int[][] ascending;
    private readonly LevelScale[] levelScales;

    // For the axes that stand for several indicators: every reference map's highest level among them, and
    // the maps by that, rising.
    private readonly Dictionary<RadarAxis, (double[] Highest, int[] Ascending)> sharedAxes = new Dictionary<RadarAxis, (double[], int[])>();

    private ReferenceMaps(double[] starRatings, double[][] valuesByIndicator)
    {
        this.starRatings = starRatings;
        this.valuesByIndicator = valuesByIndicator;

        levelWeights = levelWeightsOf(starRatings);
        totalLevelWeight = levelWeights.Sum();

        ascending = valuesByIndicator.Select(orderOf).ToArray();
        levelScales = valuesByIndicator.Select((values, k) => new LevelScale(values, ascending[k], levelWeights, totalLevelWeight)).ToArray();

        foreach (RadarAxis axis in axes)
        {
            IReadOnlyList<Indicator> shared = axis.Indicators();

            if (shared.Count < 2 || Count == 0)
                continue;

            double[] highest = new double[Count];

            foreach (Indicator indicator in shared)
            {
                int k = Array.IndexOf(indicators, indicator);
                double[] levels = levelsOfAll(k);

                for (int i = 0; i < Count; i++)
                {
                    if (valuesByIndicator[k][i] > 0)
                        highest[i] = Math.Max(highest[i], levels[i]);
                }
            }

            sharedAxes[axis] = (highest, orderOf(highest));
        }
    }

    /// <summary>
    /// The maps by rising value. Maps with the same value keep the order they have in the file, so that
    /// whatever is summed in this order comes out the same wherever it is computed.
    /// </summary>
    private static int[] orderOf(double[] values)
    {
        int[] order = Enumerable.Range(0, values.Length).ToArray();
        Array.Sort(order, (a, b) => values[a] != values[b] ? values[a].CompareTo(values[b]) : a.CompareTo(b));
        return order;
    }

    /// <summary>The level of every reference map for one indicator.</summary>
    private double[] levelsOfAll(int indicatorIndex) => valuesByIndicator[indicatorIndex].Select(levelScales[indicatorIndex].LevelOf).ToArray();

    /// <summary>
    /// The level scale of one indicator: for each value a reference map has, the level of a map with
    /// exactly that value (the weighted share of reference maps below it, plus half of those level with
    /// it), and the weight of all reference maps up to and including it.
    /// </summary>
    /// <remarks>
    /// A map's level is looked up here rather than summed afresh so that two maps with the same value get
    /// the very same level, to the last digit. The axes that stand for several indicators rank maps by
    /// their levels, and "the same" has to mean the same there: summed twice in different orders, two
    /// equal levels differ in their last digit, and a map then counted as above or below the maps it is
    /// level with by chance. (It came to light when the browser extension's engine, which happened to
    /// sort equal values in another order, put such axes up to 0.002 away from this one.)
    /// </remarks>
    private sealed class LevelScale
    {
        private readonly double[] values;
        private readonly double[] levels;
        private readonly double[] through;
        private readonly double totalWeight;

        public LevelScale(double[] reference, int[] ascending, double[] weights, double totalWeight)
        {
            this.totalWeight = totalWeight;

            var distinct = new List<double>();
            var levelOfEach = new List<double>();
            var throughEach = new List<double>();
            double below = 0;

            for (int from = 0; from < ascending.Length;)
            {
                int to = from;
                double tied = 0;

                while (to < ascending.Length && reference[ascending[to]] == reference[ascending[from]])
                    tied += weights[ascending[to++]];

                distinct.Add(reference[ascending[from]]);
                levelOfEach.Add((below + tied / 2) / totalWeight);

                below += tied;
                throughEach.Add(below);
                from = to;
            }

            values = distinct.ToArray();
            levels = levelOfEach.ToArray();
            through = throughEach.ToArray();
        }

        public double LevelOf(double value)
        {
            int index = Array.BinarySearch(values, value);

            if (index >= 0)
                return levels[index];

            // Between two reference values, or beyond them all: everything smaller is below.
            int larger = ~index;
            return larger == 0 ? 0 : through[larger - 1] / totalWeight;
        }
    }

    public static ReferenceMaps Default { get; } = loadEmbedded();

    public int Count => starRatings.Length;

    /// <summary>Compares a map's indicator values with the reference maps.</summary>
    public Comparison Compare(double starRating, IReadOnlyDictionary<Indicator, double> values)
    {
        var percentiles = new Dictionary<Indicator, double>();
        var levels = new Dictionary<Indicator, double>();
        var typicalLevels = new Dictionary<Indicator, double>();
        var axisLevels = new Dictionary<RadarAxis, double>();
        var axisTypicalLevels = new Dictionary<RadarAxis, double>();

        if (Count == 0)
            return new Comparison(percentiles, levels, typicalLevels, axisLevels, axisTypicalLevels);

        double[] similar = new double[Count];
        double totalSimilar = 0;

        // Where reference maps are sparse (the very top and bottom of the scale), "similar" is widened
        // until enough of them count.
        for (double bandwidth = star_rating_bandwidth; totalSimilar < minimum_similar_maps && bandwidth < 20; bandwidth *= 1.5)
        {
            totalSimilar = 0;

            for (int i = 0; i < Count; i++)
            {
                double difference = (starRatings[i] - starRating) / bandwidth;
                similar[i] = Math.Exp(-0.5 * difference * difference);
                totalSimilar += similar[i];
            }
        }

        for (int k = 0; k < indicators.Length; k++)
        {
            double[] reference = valuesByIndicator[k];
            double typical = median(reference, ascending[k], similar, totalSimilar);

            typicalLevels[indicators[k]] = levelScales[k].LevelOf(typical);

            if (!values.TryGetValue(indicators[k], out double value))
                continue;

            percentiles[indicators[k]] = shareBelow(reference, similar, totalSimilar, value);
            levels[indicators[k]] = levelScales[k].LevelOf(value);
        }

        foreach (RadarAxis axis in axes)
        {
            IReadOnlyList<Indicator> shared = axis.Indicators();

            if (!sharedAxes.TryGetValue(axis, out var reference))
            {
                if (levels.TryGetValue(shared[0], out double level))
                    axisLevels[axis] = level;

                axisTypicalLevels[axis] = typicalLevels[shared[0]];
                continue;
            }

            // The typical map of this star rating, by the highest of its levels, like every other map.
            double typical = median(reference.Highest, reference.Ascending, similar, totalSimilar);
            axisTypicalLevels[axis] = shareBelow(reference.Highest, levelWeights, totalLevelWeight, typical);

            if (shared.All(levels.ContainsKey))
            {
                double highest = shared.Max(indicator => values[indicator] > 0 ? levels[indicator] : 0);
                axisLevels[axis] = shareBelow(reference.Highest, levelWeights, totalLevelWeight, highest);
            }
        }

        return new Comparison(percentiles, levels, typicalLevels, axisLevels, axisTypicalLevels);
    }

    public static void Write(TextWriter writer, IEnumerable<(double StarRating, IReadOnlyDictionary<Indicator, double> Values)> maps)
    {
        writer.WriteLine("StarRating\t" + string.Join("\t", indicators));

        foreach ((double starRating, IReadOnlyDictionary<Indicator, double> values) in maps)
        {
            writer.WriteLine(starRating.ToString("0.###", CultureInfo.InvariantCulture) + "\t"
                                                                                     + string.Join("\t", indicators.Select(k => values.TryGetValue(k, out double v) ? v.ToString("0.####", CultureInfo.InvariantCulture) : "0")));
        }
    }

    public static ReferenceMaps Read(TextReader reader)
    {
        var stars = new List<double>();
        var values = indicators.Select(_ => new List<double>()).ToArray();

        // Columns are matched by name so the file survives indicators being added or reordered.
        string[] columns = reader.ReadLine()?.Split('\t') ?? Array.Empty<string>();

        while (reader.ReadLine() is string line)
        {
            if (line.Length == 0)
                continue;

            string[] cells = line.Split('\t');
            double[] row = new double[indicators.Length];
            double starRating = 0;

            for (int c = 0; c < Math.Min(columns.Length, cells.Length); c++)
            {
                double value = double.Parse(cells[c], CultureInfo.InvariantCulture);

                if (columns[c] == "StarRating")
                    starRating = value;
                else if (Enum.TryParse(columns[c], out Indicator indicator))
                    row[(int)indicator] = value;
            }

            stars.Add(starRating);

            for (int k = 0; k < indicators.Length; k++)
                values[k].Add(row[(int)indicators[k]]);
        }

        return new ReferenceMaps(stars.ToArray(), values.Select(v => v.ToArray()).ToArray());
    }

    /// <summary>
    /// A weight for every reference map such that each star level carries the same total weight. Without it
    /// the level scale would be decided by whichever star ratings happen to be most common among the
    /// reference maps, and nearly every hard map would sit at its very top.
    /// </summary>
    private static double[] levelWeightsOf(double[] starRatings)
    {
        const double step = 0.05;
        int steps = (int)Math.Round((highest_level_stars - lowest_level_stars) / step) + 1;

        double[] count = new double[steps];

        foreach (double stars in starRatings)
            count[stepOf(stars)]++;

        // How many reference maps there are around each star level.
        double[] crowd = new double[steps];

        for (int a = 0; a < steps; a++)
        {
            for (int b = 0; b < steps; b++)
            {
                double difference = (a - b) * step / level_bandwidth;
                crowd[a] += count[b] * Math.Exp(-0.5 * difference * difference);
            }
        }

        return starRatings.Select(stars => 1 / crowd[stepOf(stars)]).ToArray();

        static int stepOf(double stars) => (int)Math.Round((Math.Clamp(stars, lowest_level_stars, highest_level_stars) - lowest_level_stars) / step);
    }

    /// <summary>The weighted share of reference values below <paramref name="value"/>. Equal values count half.</summary>
    private static double shareBelow(double[] reference, double[] weights, double totalWeight, double value)
    {
        double below = 0;

        for (int i = 0; i < reference.Length; i++)
        {
            if (reference[i] < value)
                below += weights[i];
            else if (reference[i] == value)
                below += weights[i] / 2;
        }

        return below / totalWeight;
    }

    /// <summary>The weighted median of the reference values, which are visited in rising order.</summary>
    private static double median(double[] reference, int[] ascending, double[] weights, double totalWeight)
    {
        double passed = 0;

        foreach (int i in ascending)
        {
            passed += weights[i];

            if (passed >= totalWeight / 2)
                return reference[i];
        }

        return reference[ascending[^1]];
    }

    private static ReferenceMaps loadEmbedded()
    {
        using Stream? stream = typeof(ReferenceMaps).Assembly.GetManifestResourceStream(resource_name);

        if (stream == null)
            return Read(TextReader.Null);

        using var reader = new StreamReader(stream);
        return Read(reader);
    }
}
