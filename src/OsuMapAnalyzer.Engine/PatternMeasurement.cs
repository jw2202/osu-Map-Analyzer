using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu.Objects;
using osuTK;

namespace OsuMapAnalyzer.Engine;

/// <summary>A turn of the cursor, classified for comparison with how often such turns occur in reference maps.</summary>
/// <param name="Context">The tempo and spacing class of the movement leaving the turn.</param>
/// <param name="AngleClass">The angle of the turn in 30 degree steps: 0 = doubling back, 5 = nearly straight on.</param>
public readonly record struct TurnKind(int Context, int AngleClass);

/// <summary>
/// The raw measurements of one beatmap: everything that can be said from the objects' positions and times
/// alone. lazer's own code is used only to read the beatmap (positions with stacking and mods applied, slider
/// paths); no difficulty or performance formula takes part.
/// </summary>
public sealed class PatternMeasurement
{
    // Notes at most this far apart in time count as "quick": 1/4 notes at 115 BPM or faster, 1/2 notes at
    // 230 BPM or faster.
    private const double quick_interval_ms = 130;

    // Movements shorter than this are not aimed movements (stacks, sliders ending under the next object).
    private const double minimum_aimed_distance = 0.4;

    // Two intervals within this share of each other are the same rhythm.
    private const double same_rhythm_tolerance = 0.12;

    // A stream: at least this many notes in a row, each at most this long after the one before. 110 ms is
    // 1/4 notes at 136 BPM; with a longer limit the 1/2 jumps of very fast maps start to count as streams,
    // which they are not to anyone who plays them.
    private const double stream_interval_ms = 110;
    private const int stream_minimum_notes = 8;

    // From this distance on the notes of a stream are "spaced": the circles overlap by a fifth at most,
    // where those of an ordinary stream overlap by half.
    private const double spaced_stream_distance = 0.8;

    // A stream flows: each step carries on from the one before, turning by no more than this. It is what
    // tells a spaced stream from jumps played just as fast (1/2 notes at 300 BPM are 100 ms apart, like
    // 1/4 notes at 150): in one such jump map three steps in four turned by more than 90 degrees, in a
    // spaced stream map nine in ten by less than 60. Narrow fast jumps draws its line at the same angle
    // from the other side.
    private const double stream_longest_turn = 60;

    private PatternMeasurement(Dictionary<Indicator, double> values, List<TurnKind> turns, int objectCount, double lengthSeconds)
    {
        Values = values;
        Turns = turns;
        ObjectCount = objectCount;
        LengthSeconds = lengthSeconds;
    }

    /// <summary>Every indicator except <see cref="Indicator.UnusualAngles"/>, which needs reference data.</summary>
    public IReadOnlyDictionary<Indicator, double> Values { get; }

    public IReadOnlyList<TurnKind> Turns { get; }

    public int ObjectCount { get; }

    public double LengthSeconds { get; }

    /// <param name="beatmap">The beatmap as played, i.e. with mods applied.</param>
    /// <param name="clockRate">Playback rate (1.5 with Double Time). All durations are divided by it.</param>
    /// <returns>Null if the map has too few objects to say anything about.</returns>
    public static PatternMeasurement? Of(IBeatmap beatmap, double clockRate)
    {
        var objects = beatmap.HitObjects.OfType<OsuHitObject>().Where(o => o is not Spinner).ToList();
        int n = objects.Count;

        if (n < 30)
            return null;

        // Lengths are in circle diameters from here on, times in real milliseconds.
        float diameter = (float)(objects[0].Radius * 2);

        double[] start = objects.Select(o => o.StartTime / clockRate).ToArray();
        double[] end = objects.Select(o => o.GetEndTime() / clockRate).ToArray();
        Vector2[] head = objects.Select(o => o.StackedPosition / diameter).ToArray();
        Vector2[] tail = objects.Select(o => o.StackedEndPosition / diameter).ToArray();

        // Movement i takes the cursor from the end of object i-1 to the start of object i.
        var movement = new Vector2[n];
        double[] distance = new double[n];
        double[] interval = new double[n];
        double[] travelTime = new double[n];

        // No movement leads to the first object; an interval this long keeps it out of every rhythm test.
        interval[0] = double.MaxValue;

        for (int i = 1; i < n; i++)
        {
            movement[i] = head[i] - tail[i - 1];
            distance[i] = movement[i].Length;
            interval[i] = Math.Max(1, start[i] - start[i - 1]);
            travelTime[i] = Math.Max(1, start[i] - end[i - 1]);
        }

        // The turn at object i lies between arriving (movement i) and leaving (movement i+1).
        // interior: 0 = doubling straight back, 180 = carrying straight on.
        double[] interior = new double[n];
        bool[] turns = new bool[n];

        for (int i = 1; i < n - 1; i++)
        {
            if (distance[i] < minimum_aimed_distance || distance[i + 1] < minimum_aimed_distance || interval[i] > 500 || interval[i + 1] > 500)
                continue;

            Vector2 back = -movement[i];
            Vector2 onward = movement[i + 1];
            double cosine = Math.Clamp(Vector2.Dot(back, onward) / (back.Length * onward.Length), -1, 1);

            interior[i] = Math.Acos(cosine) * 180 / Math.PI;
            turns[i] = true;
        }

        var sliders = objects.Select(o => o as Slider).ToArray();
        double[] sliderLength = sliders.Select(s => s == null ? 0 : s.Path.Distance * (s.RepeatCount + 1) / diameter).ToArray();
        double[] sliderSpeed = sliders.Select(s => s == null ? 0 : s.Velocity * 1000 * clockRate / diameter).ToArray();

        double lengthSeconds = Math.Max(1, (end[n - 1] - start[0]) / 1000);
        var values = new Dictionary<Indicator, double>();

        // ---- aim ----

        values[Indicator.NarrowFastJumps] = Enumerable.Range(2, n - 2).Count(i =>
            turns[i - 1] && interior[i - 1] <= 120 && distance[i] >= 0.5 && distance[i] <= 2 && travelTime[i] <= quick_interval_ms) / (double)n;

        values[Indicator.SpacedStreams] = spacedStreamNotes(n, interval, distance, movement) / (double)n;
        values[Indicator.SpacingChanges] = spacingVariation(n, interval, distance);
        values[Indicator.AngleChanges] = angleChanges(n, interval, interior, turns);
        values[Indicator.CursorSpeed] = busiest(perSecond(start, Enumerable.Range(0, n).Select(i => distance[i] + sliderLength[i]).ToArray()));

        // ---- tapping and stamina ----

        double[] quickRhythmChange = new double[n];

        for (int i = 2; i < n; i++)
        {
            double shorter = Math.Min(interval[i], interval[i - 1]);
            double longer = Math.Max(interval[i], interval[i - 1]);

            // A change of rhythm in which at least one of the two notes follows quickly: the fingers have to
            // switch pace at speed. (Going from one slow rhythm to another is no test of them.)
            if (shorter <= quick_interval_ms && longer <= 400 && Math.Abs(interval[i] / interval[i - 1] - 1) > 0.15)
                quickRhythmChange[i] = 1;
        }

        values[Indicator.RhythmChanges] = busiest(perSecond(start, quickRhythmChange));
        values[Indicator.LongestRun] = longestRunSeconds(n, start, interval);
        values[Indicator.TapRate] = busiest(perSecond(start, Enumerable.Repeat(1.0, n).ToArray()));
        values[Indicator.ObjectCount] = n;

        // ---- sliders ----

        double[] speeds = Enumerable.Range(0, n).Where(i => sliders[i] != null).Select(i => sliderSpeed[i]).ToArray();
        int speedChanges = 0;

        for (int k = 1; k < speeds.Length; k++)
        {
            if (speeds[k] > 0 && speeds[k - 1] > 0 && Math.Abs(Math.Log(speeds[k] / speeds[k - 1])) > Math.Log(1.25))
                speedChanges++;
        }

        values[Indicator.SliderSpeed] = speeds.Length > 0 ? quantile(speeds, 0.9) : 0;
        values[Indicator.SliderTravel] = sliderLength.Where(length => length >= 3).Sum() / lengthSeconds;
        values[Indicator.SliderSpeedChanges] = speeds.Length >= 10 ? speedChanges / (double)(speeds.Length - 1) : 0;
        values[Indicator.KickSliders] = Enumerable.Range(0, n).Count(i => sliders[i] != null && sliderLength[i] < 1) / (double)n;

        // ---- reading ----

        // A run of quick, closely spaced notes reads as one shape; unit[i] numbers the shapes.
        int[] unit = new int[n];

        for (int i = 1; i < n; i++)
            unit[i] = unit[i - 1] + (interval[i] <= quick_interval_ms && distance[i] < 0.7 ? 0 : 1);

        double unitsOnScreen = 0;
        int covered = 0;
        int upper = 0;

        for (int i = 0; i < n; i++)
        {
            // An object is on screen from its approach time; both sides of this comparison are in map time.
            while (upper < n && objects[upper].StartTime - objects[upper].TimePreempt <= objects[i].StartTime)
                upper++;

            unitsOnScreen += unit[upper - 1] - unit[i];

            // Does the next target already have a later object sitting on the same spot? (Not its direct
            // successor, and late enough that it is not simply the next note of a stack being tapped.)
            for (int j = i + 3; j < upper; j++)
            {
                if (start[j] - start[i + 1] >= 200 && (head[j] - head[i + 1]).Length <= 0.15)
                {
                    covered++;
                    break;
                }
            }
        }

        values[Indicator.OnScreen] = unitsOnScreen / n;
        values[Indicator.Overlaps] = covered / (double)n;

        // ---- turns, classified by tempo and spacing, for the comparison of their angles ----
        // (the spacing goes back to pixels here, see AngleFrequency.ContextOf)

        var turnKinds = new List<TurnKind>();

        for (int i = 1; i < n - 1; i++)
        {
            if (turns[i])
                turnKinds.Add(new TurnKind(AngleFrequency.ContextOf(interval[i + 1], distance[i + 1] * diameter), Math.Min(AngleFrequency.AngleClasses - 1, (int)(interior[i] / 30))));
        }

        return new PatternMeasurement(values, turnKinds, n, lengthSeconds);
    }

    /// <summary>
    /// How many notes lie inside a stream, at least <see cref="spaced_stream_distance"/> from the note
    /// before, and are reached by carrying on from the step before rather than by turning away from it.
    /// </summary>
    private static int spacedStreamNotes(int n, double[] interval, double[] distance, Vector2[] movement)
    {
        int spaced = 0;
        int first = -1; // index of the first movement of the current stream, or -1 when not in one

        for (int i = 1; i <= n; i++)
        {
            if (i < n && interval[i] <= stream_interval_ms)
            {
                if (first < 0)
                    first = i;

                continue;
            }

            // Movements first .. i-1 join i - first + 1 notes.
            if (first >= 0 && i - first + 1 >= stream_minimum_notes)
            {
                for (int k = first; k < i; k++)
                {
                    if (distance[k] >= spaced_stream_distance && carriesOn(k))
                        spaced++;
                }
            }

            first = -1;
        }

        return spaced;

        // Does step k continue in about the direction of the step before it?
        bool carriesOn(int k)
        {
            // After a stack, or at the very start, there is no direction to turn away from.
            if (k < 2 || distance[k - 1] < 0.1)
                return true;

            double cosine = Math.Clamp(Vector2.Dot(movement[k - 1], movement[k]) / (distance[k - 1] * distance[k]), -1, 1);
            return Math.Acos(cosine) * 180 / Math.PI <= stream_longest_turn;
        }
    }

    /// <summary>
    /// Within stretches of at least six quick movements in one steady rhythm, how much the spacing varies:
    /// the standard deviation of the distances relative to their mean, averaged over the stretches by length.
    /// </summary>
    private static double spacingVariation(int n, double[] interval, double[] distance)
    {
        double weighted = 0;
        int total = 0;
        var run = new List<double>();

        for (int i = 1; i <= n; i++)
        {
            bool qualifies = i < n && interval[i] <= 200 && distance[i] >= 0.2;

            if (qualifies && (run.Count == 0 || Math.Abs(interval[i] / interval[i - 1] - 1) <= same_rhythm_tolerance))
            {
                run.Add(distance[i]);
                continue;
            }

            if (run.Count >= 6)
            {
                double mean = run.Average();
                double deviation = Math.Sqrt(run.Sum(d => (d - mean) * (d - mean)) / run.Count);

                weighted += deviation / mean * run.Count;
                total += run.Count;
            }

            run.Clear();

            if (qualifies)
                run.Add(distance[i]);
        }

        return total > 0 ? weighted / total : 0;
    }

    /// <summary>
    /// Among turns taken in a steady rhythm, the share whose angle differs from that of the turn before by
    /// more than 45 degrees.
    /// </summary>
    private static double angleChanges(int n, double[] interval, double[] interior, bool[] turns)
    {
        int steady = 0, changed = 0;

        for (int i = 2; i < n - 1; i++)
        {
            if (!turns[i] || !turns[i - 1] || interval[i] > 300
                || Math.Abs(interval[i + 1] / interval[i] - 1) > same_rhythm_tolerance || Math.Abs(interval[i] / interval[i - 1] - 1) > same_rhythm_tolerance)
                continue;

            steady++;

            if (Math.Abs(interior[i] - interior[i - 1]) > 45)
                changed++;
        }

        // Too few steady turns to speak of consistency at all.
        return steady >= 20 ? changed / (double)steady : 0;
    }

    /// <summary>The longest stretch of objects that follow each other quickly and at an unchanging rate.</summary>
    private static double longestRunSeconds(int n, double[] start, double[] interval)
    {
        double longest = 0;
        int runStart = -1; // index of the first object of the current run, or -1 when not in one

        for (int i = 1; i < n; i++)
        {
            if (interval[i] > quick_interval_ms)
            {
                runStart = -1;
                continue;
            }

            // A change of rate ends the run and starts a new one with this pair of objects.
            if (runStart < 0 || Math.Abs(interval[i] / interval[i - 1] - 1) > same_rhythm_tolerance)
                runStart = i - 1;

            longest = Math.Max(longest, (start[i] - start[runStart]) / 1000);
        }

        return longest;
    }

    /// <summary>For each object, the sum of the weights of all objects in the second leading up to it.</summary>
    private static double[] perSecond(double[] times, double[] weights)
    {
        double[] result = new double[times.Length];
        double sum = 0;
        int lower = 0;

        for (int i = 0; i < times.Length; i++)
        {
            sum += weights[i];

            while (times[lower] <= times[i] - 1000)
                sum -= weights[lower++];

            result[i] = sum;
        }

        return result;
    }

    /// <summary>The level reached or exceeded during the busiest twentieth of the map.</summary>
    private static double busiest(double[] perSecondValues) => quantile(perSecondValues, 0.95);

    private static double quantile(double[] values, double fraction)
    {
        double[] sorted = values.OrderBy(x => x).ToArray();
        return sorted.Length == 0 ? 0 : sorted[(int)Math.Round((sorted.Length - 1) * fraction)];
    }
}
