using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.Objects;
using OsuMapAnalyzer.Engine;
using OsuMapAnalyzer.Memory;

// Command-line front end for the analysis engine: analyse files, the map selected in lazer, or a random
// sample of the local library, and rebuild the reference data the engine compares maps with.

const string usage = """
    usage:
      map-analyze <file.osu>... [--mods DoubleTime,HardRock] [--rate 1.5]
      map-analyze --selected
      map-analyze --sample <count> [--seed N]
      map-analyze --table <list.tsv>
      map-analyze --exact <list.tsv> [--objects <directory>]
      map-analyze --build-reference <output directory> --pools <pools.tsv> --pool-files <directory>
                  [--library <count>] [--seed N] [--rows <file.tsv>] [--same-maps <rows.tsv>]

    --sample analyses random beatmaps from the local lazer library and shows how their results are spread.

    --table analyses every beatmap in a list (lines of: path, optional mods, optional label) and prints one
    tab-separated line per map.

    --exact analyses every beatmap in a list (lines of: path) without mods and prints one JSON object per
    map with every number unrounded and every text as the panel shows it: what another implementation of
    the engine (the browser extension's, see extension/tests) has to reproduce. With --objects it also
    writes, per map, the objects as the measurement sees them (<line number>.tsv: times, positions with
    stacking applied, slider length, repeats and speed), to find where another implementation departs.

    --build-reference measures the reference maps and writes reference-maps.tsv and angle-frequency.tsv,
    the two files embedded in the engine (src/OsuMapAnalyzer.Engine/Reference):
      --pools       tab-separated lines of: tournament, round, slot (NM, HD, HR, DT, ...), beatmap id
      --pool-files  directory holding <beatmap id>.osu for those maps
      --library     also measure this many random beatmaps from the local lazer library
      --rows        also write every measured map (file, mods, slot, stars, values) to this file
      --same-maps   measure exactly the maps of an earlier build (its --rows file) instead of what --pools
                    and --library would pick now: for adding an indicator without changing what it is compared with
    """;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0 || args[0] is "--help" or "-h")
{
    Console.Error.WriteLine(usage);
    return 64;
}

int seed = int.Parse(option(args, "--seed") ?? "1", CultureInfo.InvariantCulture);

if (args[0] == "--selected")
    return analyseSelected();

if (args[0] == "--sample" && args.Length > 1)
    return analyseSample(int.Parse(args[1], CultureInfo.InvariantCulture), seed);

if (args[0] == "--table" && args.Length > 1)
    return analyseTable(args[1]);

if (args[0] == "--exact" && args.Length > 1)
    return analyseExact(args[1], option(args, "--objects"));

if (args[0] == "--build-reference" && args.Length > 1 && option(args, "--pools") is string pools && option(args, "--pool-files") is string poolFiles)
    return buildReference(args[1], pools, poolFiles, int.Parse(option(args, "--library") ?? "0", CultureInfo.InvariantCulture), seed, option(args, "--rows"), option(args, "--same-maps"));

if (args[0].StartsWith("--", StringComparison.Ordinal))
{
    Console.Error.WriteLine(usage);
    return 64;
}

List<ModSetting> mods = parseMods(option(args, "--mods"), option(args, "--rate"));
int failures = 0;

foreach (string file in args.TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)))
{
    if (!analyseFile(file, mods))
        failures++;
}

return failures == 0 ? 0 : 2;

static bool analyseFile(string path, IReadOnlyList<ModSetting> mods)
{
    try
    {
        var timer = Stopwatch.StartNew();
        MapProfile profile = MapAnalyzer.Analyze(path, mods);
        print(profile, timer.Elapsed.TotalMilliseconds);
        return true;
    }
    catch (AnalysisException e)
    {
        Console.Error.WriteLine($"{path}: {e.Message}");
        return false;
    }
}

// Analyses whatever is selected in the running game, with the mods selected there.
static int analyseSelected()
{
    LazerProcess? process = LazerProcess.Find();

    if (process == null)
    {
        Console.Error.WriteLine("osu!lazer is not running.");
        return 1;
    }

    using LazerReader reader = LazerReader.Attach(process);
    GameSnapshot snapshot = reader.Read();

    if (snapshot.Beatmap?.FileHash == null || reader.DataDirectory == null)
    {
        Console.Error.WriteLine("No beatmap is selected, or lazer's data directory could not be read.");
        return 1;
    }

    Console.WriteLine($"{snapshot.Beatmap.Artist} - {snapshot.Beatmap.Title} [{snapshot.Beatmap.DifficultyName}]  (lazer shows {MapProfile.WriteStarRating(snapshot.Beatmap.StarRating)}*)");
    Console.WriteLine($"mods: {(snapshot.Mods.Count == 0 ? "none" : string.Join(", ", snapshot.Mods.Select(m => m.ShortName)))}");

    var mods = snapshot.Mods.Select(m => new ModSetting(m.TypeName, m.SpeedChange)).ToList();
    return analyseFile(LazerFileStore.PathFor(reader.DataDirectory, snapshot.Beatmap.FileHash), mods) ? 0 : 2;
}

// Analyses randomly chosen beatmaps from lazer's file store and summarises how the results are distributed.
static int analyseSample(int count, int seed)
{
    string[] files = libraryFiles(seed);

    if (files.Length == 0)
        return 1;

    Indicator[] indicators = Enum.GetValues<Indicator>();
    var profiles = new List<MapProfile>();
    var timer = Stopwatch.StartNew();
    int skipped = 0;

    foreach (string file in files)
    {
        if (profiles.Count >= count)
            break;

        if (!looksLikeBeatmap(file))
            continue;

        try
        {
            profiles.Add(MapAnalyzer.Analyze(file));
        }
        catch (AnalysisException)
        {
            skipped++;
        }
    }

    if (profiles.Count == 0)
    {
        Console.Error.WriteLine("No analysable beatmaps found.");
        return 1;
    }

    Console.WriteLine($"{profiles.Count} maps analysed in {timer.Elapsed.TotalSeconds:F1} s ({timer.Elapsed.TotalMilliseconds / profiles.Count:F0} ms each); {skipped} other-mode or unreadable maps skipped");
    Console.WriteLine();
    Console.WriteLine($"{"",-20} {"value p10",10} {"p50",10} {"p90",10} {"max",10}   {"percentile p10",14} {"p50",5} {"p90",5}");

    foreach (Indicator indicator in indicators)
    {
        double[] values = profiles.Select(p => p[indicator]).OrderBy(v => v).ToArray();
        double[] percentiles = profiles.Select(p => p.Percentile(indicator)).OrderBy(v => v).ToArray();

        Console.WriteLine($"{indicator.Label(),-20} {indicator.Format(quantile(values, 0.1)),10} {indicator.Format(quantile(values, 0.5)),10} {indicator.Format(quantile(values, 0.9)),10} {indicator.Format(values[^1]),10}   "
                          + $"{percent(quantile(percentiles, 0.1)),14} {percent(quantile(percentiles, 0.5)),5} {percent(quantile(percentiles, 0.9)),5}");
    }

    return 0;
}

// Analyses every beatmap in a list and prints one tab-separated line per map, for further processing.
// List lines are: path, then optionally mods, then optionally a label that is echoed back.
static int analyseTable(string listPath)
{
    Indicator[] indicators = Enum.GetValues<Indicator>();
    RadarAxis[] axes = Enum.GetValues<RadarAxis>();
    string[] lines = File.ReadAllLines(listPath).Where(l => l.Length > 0).ToArray();
    string?[] output = new string?[lines.Length];

    Parallel.For(0, lines.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
    {
        string[] cells = lines[i].Split('\t');
        string mods = cells.Length > 1 ? cells[1] : string.Empty;

        try
        {
            MapProfile profile = MapAnalyzer.Analyze(cells[0], parseMods(mods, null));

            output[i] = string.Join("\t", new[] { cells.Length > 2 ? cells[2] : cells[0], mods, number(profile.StarRating), profile.ObjectCount.ToString(CultureInfo.InvariantCulture), number(profile.LengthSeconds) }
                                          .Concat(indicators.Select(k => profile[k].ToString("0.####", CultureInfo.InvariantCulture)))
                                          .Concat(indicators.Select(k => profile.Percentile(k).ToString("0.###", CultureInfo.InvariantCulture)))
                                          .Append(profile.MaxCombo.ToString(CultureInfo.InvariantCulture))
                                          .Append(number(profile.CircleSize))
                                          .Append(number(profile.ApproachRate))
                                          .Concat(indicators.Select(k => profile.Level(k).ToString("0.###", CultureInfo.InvariantCulture)))
                                          .Concat(indicators.Select(k => profile.TypicalLevel(k).ToString("0.###", CultureInfo.InvariantCulture)))
                                          .Concat(axes.Select(a => profile.Axis(a).ToString("0.###", CultureInfo.InvariantCulture)))
                                          .Concat(axes.Select(a => profile.TypicalAxis(a).ToString("0.###", CultureInfo.InvariantCulture))));
        }
        catch (AnalysisException)
        {
            // Other modes and unreadable files are simply left out of the table.
        }
    });

    // Per indicator: the value, "%" its rank among maps of similar star rating, "@" its level among all
    // reference maps, "~" the level of a typical map of similar star rating. Then per radar axis ("axis."
    // and its name): "@" the level it shows and "~" where a typical map of similar star rating is on it.
    Console.WriteLine("label\tmods\tstars\tobjects\tseconds\t" + string.Join("\t", indicators) + "\t" + string.Join("\t", indicators.Select(k => k + "%")) + "\tmaxcombo\tcs\tar\t"
                      + string.Join("\t", indicators.Select(k => k + "@")) + "\t" + string.Join("\t", indicators.Select(k => k + "~")) + "\t"
                      + string.Join("\t", axes.Select(a => "axis." + a + "@")) + "\t" + string.Join("\t", axes.Select(a => "axis." + a + "~")));

    foreach (string? line in output)
    {
        if (line != null)
            Console.WriteLine(line);
    }

    return 0;
}

// Analyses every beatmap in a list and prints all there is to say about each, unrounded, as one JSON
// object per line. Numbers are written so that reading them back gives the very same value.
static int analyseExact(string listPath, string? objectsDirectory)
{
    Indicator[] indicators = Enum.GetValues<Indicator>();
    RadarAxis[] axes = Enum.GetValues<RadarAxis>();
    string[] files = File.ReadAllLines(listPath).Where(l => l.Length > 0).Select(l => l.Split('\t')[0]).ToArray();
    string[] output = new string[files.Length];

    if (objectsDirectory != null)
        Directory.CreateDirectory(objectsDirectory);

    Parallel.For(0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
    {
        try
        {
            MapProfile profile = MapAnalyzer.Analyze(files[i]);

            output[i] = JsonSerializer.Serialize(new
            {
                file = files[i],
                ok = true,
                stars = profile.StarRating,
                starsText = profile.StarRatingText,
                objects = profile.ObjectCount,
                seconds = profile.LengthSeconds,
                values = indicators.ToDictionary(k => k.ToString(), k => profile[k]),
                shown = indicators.ToDictionary(k => k.ToString(), k => k.Format(profile[k])),
                percentiles = indicators.ToDictionary(k => k.ToString(), k => profile.Percentile(k)),
                levels = indicators.ToDictionary(k => k.ToString(), k => profile.Level(k)),
                typical = indicators.ToDictionary(k => k.ToString(), k => profile.TypicalLevel(k)),
                axes = axes.ToDictionary(a => a.ToString(), a => new { level = profile.Axis(a), typical = profile.TypicalAxis(a) }),
            });

            if (objectsDirectory != null)
                writeObjects(files[i], Path.Combine(objectsDirectory, (i + 1).ToString(CultureInfo.InvariantCulture) + ".tsv"));
        }
        catch (AnalysisException e)
        {
            output[i] = JsonSerializer.Serialize(new { file = files[i], ok = false, problem = e.Message });
        }
    });

    foreach (string line in output)
        Console.WriteLine(line);

    return 0;
}

// The objects of a beatmap as the measurement sees them, read the way the engine reads them.
static void writeObjects(string osuFilePath, string outputPath)
{
    IBeatmap playable = new FlatWorkingBeatmap(osuFilePath).GetPlayableBeatmap(new OsuRuleset().RulesetInfo, Array.Empty<Mod>());

    using var writer = new StreamWriter(outputPath);
    writer.WriteLine("start\tend\tx\ty\tendX\tendY\tradius\tpreempt\tstack\tkind\tdistance\trepeats\tvelocity");

    foreach (OsuHitObject hitObject in playable.HitObjects.OfType<OsuHitObject>().Where(o => o is not Spinner))
    {
        var slider = hitObject as Slider;

        writer.WriteLine(string.Join("\t",
            exact(hitObject.StartTime),
            exact(hitObject.GetEndTime()),
            exact(hitObject.StackedPosition.X),
            exact(hitObject.StackedPosition.Y),
            exact(hitObject.StackedEndPosition.X),
            exact(hitObject.StackedEndPosition.Y),
            exact(hitObject.Radius),
            exact(hitObject.TimePreempt),
            hitObject.StackHeight.ToString(CultureInfo.InvariantCulture),
            slider == null ? "circle" : "slider",
            slider == null ? string.Empty : exact(slider.Path.Distance),
            slider == null ? string.Empty : slider.RepeatCount.ToString(CultureInfo.InvariantCulture),
            slider == null ? string.Empty : exact(slider.Velocity)));
    }

    static string exact(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}

// Measures every reference map and writes the two data files the engine embeds.
static int buildReference(string outputDirectory, string poolsPath, string poolFilesDirectory, int libraryCount, int seed, string? rowsPath, string? sameMapsPath)
{
    // One job per map and effective mod: a map picked for several tournaments is still one map.
    var jobs = new Dictionary<(string Path, string Mods), string>();
    int missing = 0;

    if (sameMapsPath != null)
    {
        // The rows of an earlier build name each map: a beatmap id for a tournament map, the hash lazer
        // files it under for a library map.
        string libraryDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu", "files");

        foreach (string line in File.ReadLines(sameMapsPath).Skip(1))
        {
            string[] cells = line.Split('\t');

            if (cells.Length < 3)
                continue;

            string name = cells[0];
            string file = cells[2] == "library"
                ? Path.Combine(libraryDirectory, name.Substring(0, 1), name.Substring(0, 2), name)
                : Path.Combine(poolFilesDirectory, name + ".osu");

            if (File.Exists(file))
                jobs.TryAdd((file, cells[1]), cells[2]);
            else
                missing++;
        }

        Console.WriteLine($"{jobs.Count} maps of the earlier build ({missing} of its maps are no longer on disk)");
    }
    else
    {
        foreach (string line in File.ReadLines(poolsPath))
        {
            string[] cells = line.Split('\t');

            if (cells.Length < 4)
                continue;

            string file = Path.Combine(poolFilesDirectory, cells[3].Trim() + ".osu");

            if (File.Exists(file))
                jobs.TryAdd((file, modsOfSlot(cells[2].Trim())), cells[2].Trim());
            else
                missing++;
        }

        int poolJobs = jobs.Count;

        foreach (string file in libraryFiles(seed).Where(looksLikeBeatmap).Take(libraryCount))
            jobs.TryAdd((file, ""), "library");

        Console.WriteLine($"{poolJobs} tournament maps ({missing} listed but not on disk), {jobs.Count - poolJobs} library maps");
    }

    var measured = new ConcurrentBag<(MeasuredMap Map, string Slot, string Path, string Mods)>();
    var timer = Stopwatch.StartNew();
    int unreadable = 0;

    Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, job =>
    {
        try
        {
            measured.Add((MapAnalyzer.Measure(job.Key.Path, parseMods(job.Key.Mods, null)), job.Value, job.Key.Path, job.Key.Mods));
        }
        catch (AnalysisException)
        {
            System.Threading.Interlocked.Increment(ref unreadable);
        }
    });

    // Parallel completion order is arbitrary; sort so that the same input always writes the same files.
    var maps = measured.OrderBy(m => m.Map.StarRating).ThenBy(m => m.Map.Measurement.ObjectCount).ThenBy(m => m.Map.Measurement.LengthSeconds).ToList();

    Console.WriteLine($"{maps.Count} measured in {timer.Elapsed.TotalSeconds:F0} s; {unreadable} other-mode, too short or unreadable");

    var frequency = new AngleFrequency();

    foreach (var (map, _, _, _) in maps)
        frequency.Add(map.Measurement.Turns);

    var rows = maps.Select(m => (m.Map.StarRating, Values: MapAnalyzer.ValuesOf(m.Map, frequency), m.Slot, m.Path, m.Mods)).ToList();

    Directory.CreateDirectory(outputDirectory);

    // Line feeds on every system: these two files are kept in the repository and copied into the browser
    // extension, where they have to be the same bytes wherever they were built.
    using (var writer = new StreamWriter(Path.Combine(outputDirectory, "reference-maps.tsv")) { NewLine = "\n" })
        ReferenceMaps.Write(writer, rows.Select(r => (r.StarRating, r.Values)));

    using (var writer = new StreamWriter(Path.Combine(outputDirectory, "angle-frequency.tsv")) { NewLine = "\n" })
        frequency.Write(writer);

    if (rowsPath != null)
    {
        Indicator[] indicators = Enum.GetValues<Indicator>();
        using var writer = new StreamWriter(rowsPath);
        writer.WriteLine("file	mods	slot	stars	" + string.Join("	", indicators));

        foreach (var row in rows)
        {
            writer.WriteLine($"{Path.GetFileNameWithoutExtension(row.Path)}	{row.Mods}	{row.Slot}	{number(row.StarRating)}	"
                             + string.Join("	", indicators.Select(k => row.Values[k].ToString("0.####", CultureInfo.InvariantCulture))));
        }
    }

    Console.WriteLine();
    Console.WriteLine("reference maps per star rating:");

    foreach (var band in rows.GroupBy(r => (int)Math.Floor(r.StarRating)).OrderBy(g => g.Key))
        Console.WriteLine($"  {band.Key,2}* {band.Count(),5}  (tournament {band.Count(r => r.Slot != "library"),4})");

    Console.WriteLine();
    Console.WriteLine($"median by tournament slot  {string.Join(" ", rows.GroupBy(r => r.Slot).OrderByDescending(g => g.Count()).Select(g => $"{g.Key + " (" + g.Count() + ")",14}"))}");

    foreach (Indicator indicator in Enum.GetValues<Indicator>())
    {
        Console.WriteLine($"  {indicator.Label(),-24} {string.Join(" ", rows.GroupBy(r => r.Slot).OrderByDescending(g => g.Count())
                                                                         .Select(g => indicator.Format(quantile(g.Select(r => r.Values[indicator]).OrderBy(v => v).ToArray(), 0.5)).PadLeft(14)))}");
    }

    return 0;
}

// The mods a tournament slot is played with, as far as they change what is measured. Hidden changes nothing
// that is measured, and free mod and tiebreaker maps are measured as they are.
static string modsOfSlot(string slot) => slot switch
{
    "HR" => "HardRock",
    "DT" => "DoubleTime",
    "EZ" => "Easy",
    "HT" => "HalfTime",
    _ => "",
};

// Every file in lazer's file store, in a random but repeatable order. Most are not beatmaps.
static string[] libraryFiles(int seed)
{
    string filesDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu", "files");

    if (!Directory.Exists(filesDirectory))
    {
        Console.Error.WriteLine($"No lazer file store at {filesDirectory}.");
        return Array.Empty<string>();
    }

    // Sorted first: the order files are enumerated in is not guaranteed, and the shuffle should be repeatable.
    string[] files = Directory.EnumerateFiles(filesDirectory, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToArray();
    new Random(seed).Shuffle(files);
    return files;
}

static bool looksLikeBeatmap(string path)
{
    try
    {
        using FileStream stream = File.OpenRead(path);
        Span<byte> head = stackalloc byte[32];
        int read = stream.Read(head);
        return Encoding.UTF8.GetString(head.Slice(0, read)).Contains("osu file format", StringComparison.Ordinal);
    }
    catch (IOException)
    {
        return false;
    }
}

static void print(MapProfile profile, double milliseconds)
{
    Console.WriteLine($"{profile.StarRatingText}*  CS {number(profile.CircleSize)} AR {number(profile.ApproachRate)} OD {number(profile.OverallDifficulty)}  rate {number(profile.ClockRate)}x  "
                      + $"{profile.ObjectCount} objects in {(int)profile.LengthSeconds / 60}:{(int)profile.LengthSeconds % 60:00}  (analysed in {milliseconds:F0} ms)");
    Console.WriteLine($"  value, the share of similarly rated maps with less of it, and a bar for its level among all {profile.ReferenceCount} reference maps");
    Console.WriteLine("  (| marks where maps of this star rating usually are)");

    foreach (IndicatorGroup group in Enum.GetValues<IndicatorGroup>())
    {
        Console.WriteLine($"  {group.Label().ToUpperInvariant()}");

        foreach (Indicator indicator in Enum.GetValues<Indicator>().Where(i => i.Group() == group))
            Console.WriteLine($"      {indicator.Label(),-18} {indicator.Format(profile[indicator]),9}  {percent(profile.Percentile(indicator)),4}  {bar(profile.Level(indicator), profile.TypicalLevel(indicator))}");
    }

    Console.WriteLine();
}

// A bar of the given length (0 to 1) with a mark at another position.
static string bar(double length, double mark)
{
    const int width = 30;

    char[] cells = Enumerable.Range(0, width).Select(i => i < (int)Math.Round(length * width) ? '#' : '.').ToArray();
    cells[Math.Clamp((int)Math.Round(mark * width), 0, width - 1)] = '|';

    return new string(cells);
}

static List<ModSetting> parseMods(string? names, string? rate)
{
    var mods = new List<ModSetting>();

    if (names == null)
        return mods;

    double? speedChange = rate == null ? null : double.Parse(rate, CultureInfo.InvariantCulture);

    foreach (string name in names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        string typeName = name.Contains('.') ? name : $"osu.Game.Rulesets.Osu.Mods.OsuMod{name}";
        mods.Add(new ModSetting(typeName, speedChange));
    }

    return mods;
}

static double quantile(double[] sorted, double fraction) => sorted.Length == 0 ? 0 : sorted[(int)Math.Round((sorted.Length - 1) * fraction)];

static string number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

static string percent(double fraction) => (fraction * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

static string? option(string[] args, string name)
{
    int index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
