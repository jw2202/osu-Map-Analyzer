using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using OsuMapAnalyzer.Memory;

// Command-line probe for the lazer memory reader: shows what the reader sees, and helps repair it when a lazer
// update renames something.

const string usage = "usage: lazer-probe [stable [--watch] [--seconds N] | stable --dump <file prefix> | stable --references <hex address> | stable --signature \"<bytes>\" | watch [--seconds N] [--interval MS] [--cursor] | check | leaderboard [--wait SECONDS] | locate | tree [screen] [field | [n] | [last]]... [--depth N] | explore [field | [n] | [last]]... | type <Full.Type.Name>]";

string command = args.Length > 0 ? args[0] : "watch";

if (command == "stable")
    return stable(args);

LazerProcess? process = LazerProcess.Find();

if (process == null)
{
    Console.Error.WriteLine("osu!lazer is not running.");
    return 1;
}

var attachTimer = Stopwatch.StartNew();
using LazerReader reader = LazerReader.Attach(process);

Console.WriteLine($"attached to pid {process.ProcessId} in {attachTimer.ElapsedMilliseconds} ms (runtime {reader.RuntimeVersion}; the game has been running for {(process.RunningFor is TimeSpan running ? running.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : "an unknown time")})");
Console.WriteLine($"game object {reader.GameTypeName} @ 0x{reader.GameAddress:X}, located via {reader.GameLocatedVia}");

foreach (string failure in reader.FailedLocateAttempts)
    Console.WriteLine($"  tried first: {failure}");

switch (command)
{
    case "watch":
        return watch(reader, args);

    case "check":
        return check(reader);

    case "leaderboard" when Array.IndexOf(args, "--record") is int at and >= 0 && at + 1 < args.Length:
        return recordLeaderboards(reader, args[at + 1], option(args, "--seconds", double.PositiveInfinity));

    case "leaderboard":
        return leaderboard(reader, option(args, "--wait", 0));

    case "locate":
        printAll(reader.BenchmarkLocators());
        return 0;

    case "explore":
        printAll(reader.Explore(args.Skip(1)));
        return 0;

    case "type" when args.Length > 1:
        printAll(reader.DescribeType(args[1]));
        return 0;

    // tree [screen] [field | [n] | [last]]... [--depth N]: what is drawn inside a drawable, and where.
    // "screen" as the first step starts at the screen the player is on instead of at the game object.
    case "tree":
    {
        int depthAt = Array.IndexOf(args, "--depth");
        int depth = depthAt >= 0 && depthAt + 1 < args.Length ? int.Parse(args[depthAt + 1], CultureInfo.InvariantCulture) : 3;
        printAll(reader.DescribeTree(args.Skip(1).TakeWhile(a => a != "--depth"), depth));
        return 0;
    }

    default:
        Console.Error.WriteLine(usage);
        return 64;
}

// The same for osu!stable: shows where the signatures were found and what the reader sees. With --watch it
// keeps printing whenever something changes.
static int stable(string[] args)
{
    StableProcess? process = StableProcess.Find();

    if (process == null)
    {
        Console.Error.WriteLine("osu!stable is not running.");
        return 1;
    }

    StableReader reader;

    try
    {
        reader = StableReader.Attach(process);
    }
    catch (StableNotReadyException e)
    {
        Console.Error.WriteLine($"stable (pid {process.ProcessId}) cannot be read yet: {e.Message}");
        return 2;
    }

    using (reader)
    {
        Console.WriteLine($"attached to stable pid {process.ProcessId} in {process.InstallDirectory}");
        Console.WriteLine($"scanned {reader.ScannedBytes / (1024.0 * 1024):F0} MB in {reader.ScanTime.TotalMilliseconds:F0} ms");

        foreach (var (name, address) in reader.Addresses)
            Console.WriteLine($"  {name,-10} 0x{address:X8}");

        if (reader.MissingSignatures.Count > 0)
            Console.WriteLine($"  not found: {string.Join(", ", reader.MissingSignatures)}");

        // --dump <prefix>: saves the memory around the known values, to compare between two states of the game
        // when looking for where something else is kept.
        if (Array.IndexOf(args, "--dump") is int dumpAt and >= 0 && dumpAt + 1 < args.Length)
        {
            const int radius = 512 * 1024;

            foreach (var (name, address) in reader.ValueAddresses())
            {
                uint start = (address & ~0xFFFu) - radius;
                string path = $"{args[dumpAt + 1]}-{name.Replace(' ', '-')}.bin";

                System.IO.File.WriteAllBytes(path, reader.ReadRaw(start, radius * 2));
                Console.WriteLine($"  {name}: value at 0x{address:X8}; saved 0x{start:X8} + {radius * 2 / 1024} KB to {path}");
            }

            return 0;
        }

        // --references <hex address>: lists the code that mentions an address, with the bytes around each mention.
        if (Array.IndexOf(args, "--references") is int referencesAt and >= 0 && referencesAt + 1 < args.Length)
        {
            uint target = Convert.ToUInt32(args[referencesAt + 1], 16);
            IReadOnlyList<uint> references = reader.FindCodeReferences(target);

            Console.WriteLine($"{references.Count} mention(s) of 0x{target:X8} in compiled code");

            foreach (uint at in references)
            {
                byte[] context = reader.ReadRaw(at - 24, 56);
                Console.WriteLine($"  0x{at:X8}: {string.Join(" ", context.Take(24).Select(b => b.ToString("X2")))} [{string.Join(" ", context.Skip(24).Take(4).Select(b => b.ToString("X2")))}] {string.Join(" ", context.Skip(28).Select(b => b.ToString("X2")))}");
            }

            return 0;
        }

        // --signature "<bytes>": shows where a candidate signature matches; a usable one matches exactly once.
        if (Array.IndexOf(args, "--signature") is int signatureAt and >= 0 && signatureAt + 1 < args.Length)
        {
            IReadOnlyList<uint> matches = reader.FindSignature(args[signatureAt + 1]);

            Console.WriteLine($"{matches.Count} match(es): {string.Join(", ", matches.Select(m => $"0x{m:X8}"))}");
            return 0;
        }

        bool watching = Array.IndexOf(args, "--watch") >= 0;
        double seconds = option(args, "--seconds", watching ? double.PositiveInfinity : 0);
        var clock = Stopwatch.StartNew();
        string last = string.Empty;

        do
        {
            var timer = Stopwatch.StartNew();
            StableSnapshot snapshot = reader.Read();
            double milliseconds = timer.Elapsed.TotalMilliseconds;

            // The code that leads to the room only exists once the game has shown a room.
            if (snapshot.IsRoom && !reader.RoomLocated && reader.LocateRoom())
            {
                Console.WriteLine($"  room       0x{reader.Addresses["room"]:X8} (found now)");
                snapshot = reader.Read();
            }

            string beatmap = snapshot.Beatmap is StableBeatmap b
                ? $"{b.Artist} - {b.Title} [{b.DifficultyName}] (id {b.OnlineId}, md5 {b.Md5})\n               file: {b.FilePath ?? "(not found) " + b.Folder + "\\" + b.FileName}"
                : "(none)";

            string room = !snapshot.IsRoom
                ? string.Empty
                : snapshot.Room is StableRoom r
                    ? $"\n  room   : beatmap id {r.BeatmapOnlineId}, md5 {(r.BeatmapMd5.Length == 0 ? "(none)" : r.BeatmapMd5)}: {(r.BeatmapMd5 == snapshot.Beatmap?.Md5 ? "the game's current beatmap" : "NOT the game's current beatmap")}"
                    : $"\n  room   : {(reader.RoomLocated ? "(none behind the screen)" : "(cannot be read: its signature was not found)")}";

            string text = $"  status {snapshot.Status}{(snapshot.IsSongSelect ? " (song select)" : snapshot.IsRoom ? " (multiplayer room)" : "")}, game mode {snapshot.GameMode}, chat {(snapshot.ChatOpen ? "open" : "closed")}, dialog {(snapshot.DialogOpen ? "open" : "none")}\n"
                          + $"  mods   : {(snapshot.Mods.Count == 0 ? "none" : string.Join(", ", snapshot.Mods.Select(m => m.ShortName)))} (bits {snapshot.ModBits})\n"
                          + $"  beatmap: {beatmap}"
                          + room
                          + (snapshot.Problems.Count > 0 ? $"\n  problems: {string.Join("; ", snapshot.Problems)}" : "");

            if (text != last)
            {
                Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:F1} s] read in {milliseconds.ToString("F2", CultureInfo.InvariantCulture)} ms, songs folder {reader.SongsDirectory ?? "(not read yet)"}");
                Console.WriteLine(text);
                last = text;
            }

            if (watching)
                Thread.Sleep(100);
        }
        while (watching && clock.Elapsed.TotalSeconds < seconds);
    }

    return 0;
}

// Prints the state once, with every problem the reader ran into. Exit code 2 means a field path is broken.
static int check(LazerReader reader)
{
    var timer = Stopwatch.StartNew();
    GameSnapshot snapshot = reader.Read();

    Console.WriteLine($"read in {timer.Elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture)} ms");
    Console.WriteLine($"  data dir   : {reader.DataDirectory ?? "(unknown)"}");
    Console.WriteLine($"  screen     : {snapshot.Screen?.TypeName ?? "(none)"}{(snapshot.Screen?.IsSongSelect == true ? " (song select)" : "")}");
    Console.WriteLine($"  beatmap    : {describeBeatmap(snapshot.Beatmap)}");
    Console.WriteLine($"  mods       : {describeMods(snapshot.Mods)}");
    Console.WriteLine($"  cursor     : {describeCursor(snapshot.Cursor)}");
    Console.WriteLine($"  title wedge: {describeRegion(snapshot.TitleWedge)}");
    Console.WriteLine($"  game mode  : {snapshot.SelectedRuleset ?? "(unknown)"}");
    Console.WriteLine($"  overlay    : {snapshot.OpenOverlay ?? "(none open)"}");

    if (snapshot.OnlineBeatmap is OnlineBeatmapView view)
    {
        Console.WriteLine($"  beatmap info overlay: [{view.DifficultyName}] {view.StarRating.ToString("0.00", CultureInfo.InvariantCulture)}* id={view.OnlineId} md5={view.Checksum} ruleset {view.RulesetId}"
                          + (view.CoveredBy == null ? string.Empty : $", covered by {view.CoveredBy}"));
        Console.WriteLine($"    overlay: {describeRegion(view.Overlay)}");
        Console.WriteLine($"    header : {describeRegion(view.Header)}");
        Console.WriteLine($"    text   : {describeRegion(view.Text)}");
    }
    else
        Console.WriteLine("  beatmap info overlay: (closed)");

    foreach (string problem in snapshot.Problems)
        Console.WriteLine($"  PROBLEM {problem}");

    return snapshot.Problems.Count == 0 ? 0 : 2;
}

// Prints the leaderboard song select has loaded for the selected beatmap, one tab-separated line per score.
// With --wait, gives the game that long to finish loading the selected beatmap's scores first.
static int leaderboard(LazerReader reader, double waitSeconds)
{
    var timer = Stopwatch.StartNew();

    while (true)
    {
        GameSnapshot snapshot = reader.Read();
        LeaderboardState? state = reader.ReadLeaderboard();
        bool settled = state != null && !state.Loading && snapshot.Beatmap != null && state.BeatmapOnlineId == snapshot.Beatmap.OnlineId;

        if (!settled && timer.Elapsed.TotalSeconds < waitSeconds)
        {
            Thread.Sleep(100);
            continue;
        }

        Console.WriteLine($"selected   : {describeBeatmap(snapshot.Beatmap)}");

        if (state == null)
        {
            Console.WriteLine("leaderboard: (none loaded)");
            return 2;
        }

        Console.WriteLine($"leaderboard: beatmap id={state.BeatmapOnlineId}, {state.TopScores.Count} of {state.TotalScores} scores loaded{(state.Loading ? ", still loading" : "")}{(settled ? "" : " (NOT the selected beatmap's)")}");
        Console.WriteLine("rank\tscore\tcombo\taccuracy\tmisses\tpp\tlegacy\tmods");

        for (int i = 0; i < state.TopScores.Count; i++)
        {
            LeaderboardScore score = state.TopScores[i];
            Console.WriteLine(string.Join("\t",
                (i + 1).ToString(CultureInfo.InvariantCulture),
                score.TotalScore.ToString(CultureInfo.InvariantCulture),
                score.MaxCombo.ToString(CultureInfo.InvariantCulture),
                (score.Accuracy * 100).ToString("F2", CultureInfo.InvariantCulture),
                score.Misses.ToString(CultureInfo.InvariantCulture),
                score.PerformancePoints?.ToString("F0", CultureInfo.InvariantCulture) ?? "-",
                score.IsLegacy ? "stable" : "lazer",
                score.ModsJson ?? string.Empty));
        }

        return settled ? 0 : 2;
    }
}

// Appends the leaderboard of every beatmap that gets selected to a file, once the game has finished loading
// it: an "M" line per beatmap (id, scores online, scores loaded) followed by an "S" line per score.
static int recordLeaderboards(LazerReader reader, string path, double seconds)
{
    var total = Stopwatch.StartNew();
    using var writer = new System.IO.StreamWriter(path, append: true) { AutoFlush = true };

    int lastBeatmap = 0;
    string lastSignature = string.Empty;
    int recorded = 0;

    while (total.Elapsed.TotalSeconds < seconds)
    {
        Thread.Sleep(100);

        try
        {
            if (settledLeaderboard(reader) is not LeaderboardState state || state.BeatmapOnlineId == lastBeatmap)
                continue;

            // The list is swapped while the game runs, so only trust what two reads in a row agree on, and never
            // take the previous beatmap's scores for the new one's.
            Thread.Sleep(150);
            string signature = signatureOf(state);

            if (settledLeaderboard(reader) is not LeaderboardState again || again.BeatmapOnlineId != state.BeatmapOnlineId || signatureOf(again) != signature
                || (signature == lastSignature && state.TopScores.Count > 0))
                continue;

            writer.WriteLine($"M\t{state.BeatmapOnlineId}\t{state.TotalScores}\t{state.TopScores.Count}");

            for (int i = 0; i < state.TopScores.Count; i++)
            {
                LeaderboardScore score = state.TopScores[i];
                writer.WriteLine(string.Join("\t", "S",
                    state.BeatmapOnlineId.ToString(CultureInfo.InvariantCulture),
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    score.TotalScore.ToString(CultureInfo.InvariantCulture),
                    score.MaxCombo.ToString(CultureInfo.InvariantCulture),
                    score.Accuracy.ToString("F4", CultureInfo.InvariantCulture),
                    score.Misses.ToString(CultureInfo.InvariantCulture),
                    score.PerformancePoints?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty,
                    score.IsLegacy ? "stable" : "lazer",
                    score.ModsJson ?? string.Empty));
            }

            lastBeatmap = state.BeatmapOnlineId;
            lastSignature = signature;
            recorded++;
            Console.WriteLine($"[{now()}] {state.BeatmapOnlineId}: {state.TopScores.Count} of {state.TotalScores} scores");
        }
        catch (Exception e) when (e is FieldPathException || e is InvalidOperationException || e is ArgumentException)
        {
            // A read can land in the middle of an update; the next one will do.
        }
    }

    Console.WriteLine($"{recorded} leaderboard(s) recorded");
    return 0;
}

// The leaderboard, but only once it belongs to the selected beatmap and nothing is still being fetched.
static LeaderboardState? settledLeaderboard(LazerReader reader)
{
    GameSnapshot snapshot = reader.Read();
    LeaderboardState? state = reader.ReadLeaderboard();

    return state != null && !state.Loading && snapshot.Beatmap != null && snapshot.Beatmap.OnlineId > 0 && state.BeatmapOnlineId == snapshot.Beatmap.OnlineId
        ? state
        : null;
}

static string signatureOf(LeaderboardState state) =>
    $"{state.TotalScores}:{state.TopScores.Count}:{string.Join(",", state.TopScores.Take(8).Select(s => s.TotalScore))}";

// Polls the game and prints a line whenever something changes.
static int watch(LazerReader reader, string[] args)
{
    double seconds = option(args, "--seconds", double.PositiveInfinity);
    int interval = (int)option(args, "--interval", 100);
    bool showCursor = args.Contains("--cursor");

    var total = Stopwatch.StartNew();
    var readTimer = new Stopwatch();
    string? last = null;
    int reads = 0;
    int relocations = 0;

    while (total.Elapsed.TotalSeconds < seconds)
    {
        readTimer.Start();
        GameSnapshot snapshot = reader.Read();
        readTimer.Stop();
        reads++;

        if (snapshot.Screen == null && snapshot.Beatmap == null && snapshot.Problems.Count > 0)
        {
            // Everything failed at once: the game object moved (compacting GC) or the game is closing.
            relocations++;
            Console.WriteLine($"[{now()}] lost the game object ({snapshot.Problems[0]}); locating it again");

            try
            {
                reader.LocateGame();
            }
            catch (InvalidOperationException e)
            {
                Console.WriteLine(e.Message);
                return 2;
            }

            continue;
        }

        string line = $"{snapshot.Screen?.ShortName ?? "(no screen)"} | {describeBeatmap(snapshot.Beatmap)} | {describeMods(snapshot.Mods)}";

        if (showCursor)
            line += $" | cursor {describeCursor(snapshot.Cursor)}";

        if (snapshot.Problems.Count > 0)
            line += $" | PROBLEMS: {string.Join("; ", snapshot.Problems)}";

        if (line != last)
        {
            Console.WriteLine($"[{now()}] {line}");
            last = line;
        }

        Thread.Sleep(interval);
    }

    double perRead = readTimer.Elapsed.TotalMilliseconds / Math.Max(reads, 1);
    Console.WriteLine($"{reads} reads, {perRead.ToString("F2", CultureInfo.InvariantCulture)} ms per read, {relocations} re-location(s)");
    return 0;
}

static string describeBeatmap(BeatmapState? beatmap)
{
    if (beatmap == null)
        return "(no beatmap)";

    string stars = beatmap.StarRating.ToString("F2", CultureInfo.InvariantCulture);
    return $"{beatmap.Artist} - {beatmap.Title} [{beatmap.DifficultyName}] {stars}* {beatmap.Ruleset} id={beatmap.OnlineId} md5={beatmap.Md5} file={beatmap.FileHash}";
}

static string describeMods(IReadOnlyList<ModState> mods)
{
    if (mods.Count == 0)
        return "no mods";

    return string.Join(", ", mods.Select(m => m.SpeedChange is double rate
        ? $"{m.ShortName}(x{rate.ToString("0.##", CultureInfo.InvariantCulture)})"
        : m.ShortName));
}

static string describeCursor(CursorPosition? cursor) =>
    cursor is CursorPosition c
        ? string.Format(CultureInfo.InvariantCulture, "({0:F0}, {1:F0})", c.X, c.Y)
        : "(unknown)";

static string describeRegion(ScreenRegion? region) =>
    region is ScreenRegion r
        ? string.Format(CultureInfo.InvariantCulture, "x {0:F0}..{1:F0}, y {2:F0}..{3:F0} px ({4:F3} px per UI unit)", r.Left, r.Right, r.Top, r.Bottom, r.PixelsPerUnit)
        : "(not laid out)";

static string now() => DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

static double option(string[] args, string name, double fallback)
{
    int index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? double.Parse(args[index + 1], CultureInfo.InvariantCulture) : fallback;
}

static void printAll(IEnumerable<string> lines)
{
    foreach (string line in lines)
        Console.WriteLine(line);
}
