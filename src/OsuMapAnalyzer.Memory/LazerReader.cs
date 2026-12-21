using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Microsoft.Diagnostics.Runtime;

namespace OsuMapAnalyzer.Memory;

/// <summary>
/// Reads osu!lazer's state from outside the process. Nothing is injected and the game is never suspended.
/// </summary>
/// <remarks>
/// lazer is a .NET application, so its own runtime can describe every object in it. ClrMD asks the DAC that
/// ships with lazer for type layouts, which means field offsets are looked up by name each time we attach
/// instead of being hard-coded per release. Only a rename or a restructuring on lazer's side needs a change
/// here, and <see cref="FieldPathException"/> says which name went missing.
/// </remarks>
public sealed class LazerReader : IDisposable
{
    private const string game_base_type = "osu.Game.OsuGame";
    private const string song_select_type = "osu.Game.Screens.Select.SongSelect";

    /// <summary>The concrete game classes whose method table is searched for if no faster route works.</summary>
    private static readonly string[] concrete_game_types = { "osu.Desktop.OsuGameDesktop" };

    /// <summary>Overlays that open in the top-right corner and leave the rest of the screen as it is.</summary>
    private static readonly string[] corner_overlays =
    {
        "osu.Game.Overlays.NotificationOverlay",
        "osu.Game.Overlays.NowPlayingOverlay",
        "osu.Game.Overlays.LoginOverlay",
    };

    /// <summary>Overlays that are drawn on top of the beatmap info overlay and hide what it shows.</summary>
    private static readonly string[] overlays_above_beatmap_info =
    {
        "osu.Game.Overlays.DialogOverlay",
        "osu.Game.Overlays.MedalOverlay",
        "osu.Game.Overlays.AccountCreationOverlay",
        "osu.Game.Overlays.FirstRunSetupOverlay",
    };

    // Values of the game's enums that are compared against: osu.Framework.Graphics.Containers.Visibility.Visible
    // and osu.Game.Rulesets.Scoring.HitResult.Miss.
    private const int visibility_visible = 1;
    private const int hit_result_miss = 1;

    private readonly DataTarget dataTarget;
    private readonly ClrRuntime runtime;
    private readonly ProcessMemory memory;
    private readonly Dictionary<string, ClrType?> typesByName = new Dictionary<string, ClrType?>();

    private ClrObject game;

    private LazerReader(DataTarget dataTarget, ClrRuntime runtime, ProcessMemory memory, string runtimeVersion)
    {
        this.dataTarget = dataTarget;
        this.runtime = runtime;
        this.memory = memory;
        RuntimeVersion = runtimeVersion;
    }

    public string RuntimeVersion { get; }

    /// <summary>Which strategy found the game object, and how long it took.</summary>
    public string GameLocatedVia { get; private set; } = string.Empty;

    /// <summary>Strategies that were tried before the one that worked.</summary>
    public IReadOnlyList<string> FailedLocateAttempts { get; private set; } = Array.Empty<string>();

    public string? GameTypeName => game.Type?.Name;

    public ulong GameAddress => game.Address;

    /// <summary>lazer's data directory (where "files" and "client.realm" live), or null if it could not be read.</summary>
    public string? DataDirectory { get; private set; }

    public static LazerReader Attach(LazerProcess process)
    {
        // Passive attach: memory is read while the game keeps running.
        DataTarget dataTarget = DataTarget.AttachToProcess(process.ProcessId, suspend: false);
        ClrRuntime? runtime = null;
        ProcessMemory? memory = null;

        try
        {
            ClrInfo clr = dataTarget.ClrVersions.FirstOrDefault(v => v.Flavor == ClrFlavor.Core)
                          ?? throw new InvalidOperationException("The target process has no CoreCLR runtime; is it really osu!lazer?");

            // lazer ships a patched CoreCLR whose file version (42.42.42.42424) never equals the DAC's, so the
            // version comparison has to be skipped. The DAC itself is the stock one that sits next to the game.
            runtime = clr.CreateRuntime(process.DacPath, ignoreMismatch: true);
            memory = new ProcessMemory(process.ProcessId);

            var reader = new LazerReader(dataTarget, runtime, memory, clr.Version.ToString());
            reader.LocateGame();
            return reader;
        }
        catch
        {
            memory?.Dispose();
            runtime?.Dispose();
            dataTarget.Dispose();
            throw;
        }
    }

    #region Locating the game object

    /// <summary>Finds the running game object. Call again if it was lost, e.g. after a compacting GC moved it.</summary>
    public void LocateGame()
    {
        var failures = new List<string>();

        foreach ((string name, Func<ClrObject> locate) in locators())
        {
            var timer = Stopwatch.StartNew();

            try
            {
                ClrObject found = locate();

                if (isGame(found))
                {
                    game = found;
                    GameLocatedVia = $"{name} ({timer.ElapsedMilliseconds} ms)";
                    FailedLocateAttempts = failures;
                    DataDirectory = attempt<string>("data directory", failures, readDataDirectory);
                    return;
                }

                failures.Add($"{name}: no instance found ({timer.ElapsedMilliseconds} ms)");
            }
            catch (Exception e)
            {
                failures.Add($"{name}: {e.GetType().Name}: {e.Message} ({timer.ElapsedMilliseconds} ms)");
            }
        }

        FailedLocateAttempts = failures;
        throw new InvalidOperationException("Could not locate the running game object. " + string.Join(" | ", failures));
    }

    /// <summary>Runs every way of locating the game object and reports how each one fared. Diagnostic only.</summary>
    public IReadOnlyList<string> BenchmarkLocators()
    {
        var lines = new List<string>();

        foreach ((string name, Func<ClrObject> locate) in locators())
        {
            var timer = Stopwatch.StartNew();
            string outcome;

            try
            {
                ClrObject found = locate();
                outcome = isGame(found) ? $"found {found.Type!.Name} @ 0x{found.Address:X}" : "no instance found";
            }
            catch (Exception e)
            {
                outcome = $"{e.GetType().Name}: {e.Message}";
            }

            lines.Add($"{name,-28} {timer.ElapsedMilliseconds,6} ms  {outcome}");
        }

        lines.Add($"(the method table scan covered {memory.LastScanBytes / (1024.0 * 1024.0):F0} MiB)");
        lines.AddRange(describeLoggerSubscribers());
        return lines;
    }

    /// <summary>Who listens to Logger.NewEntry and what each listener points at: what the quickest way of locating the game goes by.</summary>
    private IEnumerable<string> describeLoggerSubscribers()
    {
        ClrStaticField? newEntry = findType("osu.Framework.Logging.Logger")?.GetStaticFieldByName("NewEntry");

        if (newEntry == null)
        {
            yield return "Logger.NewEntry: no such field";
            yield break;
        }

        foreach (ClrAppDomain domain in runtime.AppDomains)
        {
            if (!newEntry.IsInitialized(domain))
            {
                yield return "Logger.NewEntry: not initialised";
                continue;
            }

            foreach (ClrObject subscriber in delegateTargets(newEntry.ReadObject(domain)))
            {
                string references = string.Join(", ", subscriber.EnumerateReferences().Select(r => r.Type?.Name ?? "?").Distinct().Take(8));
                yield return $"Logger.NewEntry listener: {subscriber.Type?.Name}{(isGame(subscriber) ? " (the game)" : string.Empty)} -> {references}";
            }
        }
    }

    private IEnumerable<(string Name, Func<ClrObject> Locate)> locators()
    {
        yield return ("Logger.NewEntry subscribers", locateViaLoggerSubscribers);
        yield return ("method table scan", locateViaMethodTableScan);
        yield return ("heap walk", locateViaHeapWalk);
    }

    private static bool isGame(ClrObject obj) => obj.IsValid && obj.Type.DerivesFrom(game_base_type);

    /// <summary>
    /// OsuGame subscribes to the static event Logger.NewEntry, so the event's delegate leads straight to the
    /// game object without searching the heap.
    /// </summary>
    private ClrObject locateViaLoggerSubscribers()
    {
        ClrStaticField? newEntry = findType("osu.Framework.Logging.Logger")?.GetStaticFieldByName("NewEntry");

        if (newEntry == null)
            return default;

        foreach (ClrAppDomain domain in runtime.AppDomains)
        {
            if (!newEntry.IsInitialized(domain))
                continue;

            foreach (ClrObject subscriber in delegateTargets(newEntry.ReadObject(domain)))
            {
                if (isGame(subscriber))
                    return subscriber;

                // A lambda that captures more than "this" lives on a closure object that points back at the game.
                foreach (ClrObject reference in subscriber.EnumerateReferences())
                {
                    if (isGame(reference))
                        return reference;
                }
            }
        }

        return default;
    }

    private static List<ClrObject> delegateTargets(ClrObject multicast)
    {
        var targets = new List<ClrObject>();

        if (!multicast.IsValid)
            return targets;

        ClrObject invocationList = multicast.Hop("_invocationList");

        if (invocationList.IsValid && invocationList.IsArray)
        {
            foreach (ClrObject single in invocationList.Items())
                addTarget(single);
        }
        else
            addTarget(multicast);

        return targets;

        void addTarget(ClrObject single)
        {
            if (!single.IsValid || single.Type!.GetFieldByName("_target") == null)
                return;

            ClrObject target = single.ReadObjectField("_target");

            if (target.IsValid)
                targets.Add(target);
        }
    }

    /// <summary>
    /// Every object starts with a pointer to its type's method table, so the game object can be found by
    /// searching memory for that pointer. Slower than following a static, but independent of who references it.
    /// </summary>
    private ClrObject locateViaMethodTableScan()
    {
        foreach (string typeName in concrete_game_types)
        {
            ClrType? type = findType(typeName);

            if (type == null)
                continue;

            foreach (ulong address in memory.FindPointerValues(type.MethodTable))
            {
                ClrObject candidate = runtime.Heap.GetObject(address);

                // The pointer value also turns up outside the GC heap; a real instance has a live Beatmap bindable.
                if (isGame(candidate) && looksAlive(candidate))
                    return candidate;
            }
        }

        return default;
    }

    private static bool looksAlive(ClrObject candidate)
    {
        try
        {
            string? bindableType = candidate.Hop("<Beatmap>k__BackingField", "Beatmap").Type?.Name;
            return bindableType != null && bindableType.StartsWith("osu.Framework.Bindables.", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is FieldPathException || e is InvalidOperationException || e is ArgumentException)
        {
            return false;
        }
    }

    private ClrObject locateViaHeapWalk()
    {
        var isGameByMethodTable = new Dictionary<ulong, bool>();

        foreach (ClrObject obj in runtime.Heap.EnumerateObjects())
        {
            ClrType? type = obj.Type;

            if (type == null)
                continue;

            if (!isGameByMethodTable.TryGetValue(type.MethodTable, out bool matches))
                isGameByMethodTable[type.MethodTable] = matches = type.DerivesFrom(game_base_type);

            if (matches && looksAlive(obj))
                return obj;
        }

        return default;
    }

    private ClrType? findType(string fullName)
    {
        if (typesByName.TryGetValue(fullName, out ClrType? cached))
            return cached;

        ClrType? found = null;

        foreach (ClrModule module in runtime.EnumerateModules())
        {
            found = module.GetTypeByName(fullName);

            if (found != null)
                break;
        }

        typesByName[fullName] = found;
        return found;
    }

    #endregion

    #region Reading state

    public GameSnapshot Read()
    {
        var problems = new List<string>();

        ClrObject currentScreen = attempt<ClrObject>("screen", problems, readCurrentScreen);
        ScreenState? screen = null;
        ScreenRegion? titleWedge = null;

        if (currentScreen.IsValid)
        {
            ClrType type = currentScreen.Type!;
            screen = new ScreenState(type.Name ?? "?", type.DerivesFrom(song_select_type));

            if (screen.IsSongSelect)
                titleWedge = attempt<ScreenRegion?>("title wedge", problems, () => readRegion(currentScreen.Hop("titleWedge")));
        }

        BeatmapState? beatmap = attempt<BeatmapState>("beatmap", problems, readBeatmap);
        IReadOnlyList<ModState>? mods = attempt<IReadOnlyList<ModState>>("mods", problems, readMods);
        CursorPosition? cursor = attempt<CursorPosition?>("cursor", problems, readCursor);
        string? openOverlay = attempt<string>("overlays", problems, readOpenOverlay);
        OnlineBeatmapView? onlineBeatmap = attempt<OnlineBeatmapView>("beatmap info overlay", problems, readOnlineBeatmap);

        // OsuGameBase.Ruleset is a Bindable<RulesetInfo>.
        string? ruleset = attempt<string>("ruleset", problems, () => game.Hop("Ruleset", "<Ruleset>k__BackingField").Hop("value").Str("<ShortName>k__BackingField"));

        return new GameSnapshot(screen, beatmap, mods ?? Array.Empty<ModState>(), cursor, titleWedge, ruleset, openOverlay, onlineBeatmap, problems);
    }

    /// <summary>
    /// The beatmap info overlay (OsuGame.beatmapSetOverlay), if it is open. Its header holds the difficulty
    /// picker, whose Beatmap bindable is the difficulty everything else in the overlay is about.
    /// </summary>
    private OnlineBeatmapView? readOnlineBeatmap()
    {
        ClrObject overlay = game.Hop("beatmapSetOverlay");

        // Null until the game has finished loading its overlays.
        if (!overlay.IsValid || overlay.Hop("State").Val<int>("value") != visibility_visible)
            return null;

        ClrObject content = overlay.Hop("<Header>k__BackingField", "Header").Hop("<HeaderContent>k__BackingField", "HeaderContent");
        ClrObject beatmap = content.IsValid ? content.Hop("Picker", "<Picker>k__BackingField").Hop("Beatmap").Hop("value") : default;

        string? coveredBy = null;

        foreach (ClrObject other in game.Hop("focusedOverlays").Items())
        {
            if (other.IsValid
                && Array.IndexOf(overlays_above_beatmap_info, other.Type!.Name) >= 0
                && other.Hop("State").Val<int>("value") == visibility_visible)
            {
                coveredBy = other.Type.Name;
                break;
            }
        }

        return new OnlineBeatmapView(
            OnlineId: beatmap.IsValid ? beatmap.Val<int>("<OnlineID>k__BackingField") : 0,
            Checksum: beatmap.IsValid ? beatmap.Str("<Checksum>k__BackingField") : null,
            DifficultyName: beatmap.IsValid ? beatmap.Str("<DifficultyName>k__BackingField") : null,
            StarRating: beatmap.IsValid ? beatmap.Val<double>("<StarRating>k__BackingField") : 0,
            RulesetId: beatmap.IsValid ? beatmap.Val<int>("<RulesetID>k__BackingField") : 0,
            // The overlay is known to be up, and its content moves whenever it is scrolled: positions from
            // one frame ago are taken rather than none (which made the panel blink while the scrolling settled).
            Overlay: readRegion(overlay, acceptStale: true),
            Header: content.IsValid ? readRegion(content, acceptStale: true) : null,
            Text: content.IsValid ? readRegion(content.Hop("fadeContent"), acceptStale: true) : null,
            CoveredBy: coveredBy);
    }

    private string? readOpenOverlay()
    {
        // The game's own overlays (settings, chat, beatmap listing ...) and the ones screens register with it
        // (song select's mod select). Each is a VisibilityContainer with a Bindable<Visibility> State.
        foreach (string list in new[] { "externalOverlays", "focusedOverlays" })
        {
            foreach (ClrObject overlay in game.Hop(list).Items())
            {
                if (!overlay.IsValid || overlay.Type!.GetFieldByName("State") == null)
                    continue;

                string name = overlay.Type.Name ?? "?";

                if (Array.IndexOf(corner_overlays, name) < 0 && overlay.Hop("State").Val<int>("value") == visibility_visible)
                    return name;
            }
        }

        return null;
    }

    private static T? attempt<T>(string part, List<string> problems, Func<T?> read)
    {
        try
        {
            return read();
        }
        catch (Exception e)
        {
            problems.Add($"{part}: {e.Message}");
            return default;
        }
    }

    private ClrObject readCurrentScreen()
    {
        // OsuGame.ScreenStack -> ScreenStack.stack (a Stack<IScreen>); the top of the stack is the current screen.
        List<ClrObject> screens = game.Hop("<ScreenStack>k__BackingField", "ScreenStack").Hop("stack").Items();
        ClrObject current = screens.Count == 0 ? default : screens[screens.Count - 1];

        // Multiplayer and playlists are one screen to the game, with a stack of screens of their own inside
        // (the lounge, a room, the song select for picking a room's beatmap): the screen the player is on
        // is the top of that inner stack.
        for (int depth = 0; depth < 4 && current.IsValid && current.Type!.GetFieldByName("screenStack") != null; depth++)
        {
            List<ClrObject> inner = current.Hop("screenStack").Hop("stack").Items();

            if (inner.Count == 0)
                break;

            current = inner[inner.Count - 1];
        }

        return current;
    }

    /// <summary>
    /// Where a drawable currently is on screen. Every osu!framework Drawable caches its screen-space quad and
    /// its size in UI units; both are recomputed by the game each frame the drawable is shown.
    /// </summary>
    /// <param name="acceptStale">
    /// Take the cached values even while the game has them marked as out of date. A drawable that moves is
    /// marked so at the start of every frame and gets its new position a little later in the same frame, so
    /// a read from outside catches it "invalid" about half the time while what it holds is the position of
    /// one frame ago: fine for something known to be on screen, wrong for something that may be long gone.
    /// </param>
    private ScreenRegion? readRegion(ClrObject drawable, bool acceptStale = false)
    {
        ClrObject quadLayout = drawable.Hop("screenSpaceDrawQuadBacking");
        ClrObject sizeLayout = drawable.Hop("drawSizeBacking");

        if (!acceptStale && (!quadLayout.Val<bool>("<IsValid>k__BackingField") || !sizeLayout.Val<bool>("<IsValid>k__BackingField")))
            return null;

        QuadData quad = quadLayout.Field("value").Read<QuadData>(quadLayout.Address, false);
        Float2 size = sizeLayout.Field("value").Read<Float2>(sizeLayout.Address, false);

        float left = Math.Min(Math.Min(quad.TopLeft.X, quad.BottomLeft.X), Math.Min(quad.TopRight.X, quad.BottomRight.X));
        float right = Math.Max(Math.Max(quad.TopLeft.X, quad.BottomLeft.X), Math.Max(quad.TopRight.X, quad.BottomRight.X));
        float top = Math.Min(Math.Min(quad.TopLeft.Y, quad.BottomLeft.Y), Math.Min(quad.TopRight.Y, quad.BottomRight.Y));
        float bottom = Math.Max(Math.Max(quad.TopLeft.Y, quad.BottomLeft.Y), Math.Max(quad.TopRight.Y, quad.BottomRight.Y));

        if (size.Y <= 0 || bottom <= top)
            return null;

        // The vertical axis is never sheared, so height in pixels over height in units is the UI scale.
        return new ScreenRegion(left, top, right, bottom, (bottom - top) / size.Y);
    }

    private string? readDataDirectory() =>
        game.Hop("<Storage>k__BackingField", "Storage")
            .Hop("<UnderlyingStorage>k__BackingField", "UnderlyingStorage")
            .Str("<BasePath>k__BackingField", "BasePath");

    private BeatmapState? readBeatmap()
    {
        // OsuGameBase.Beatmap is a Bindable<WorkingBeatmap>; its current value sits in the "value" field.
        ClrObject working = game.Hop("<Beatmap>k__BackingField", "Beatmap").Hop("value");

        if (!working.IsValid)
            return null;

        ClrObject info = working.Hop("BeatmapInfo", "<BeatmapInfo>k__BackingField");
        ClrObject metadata = info.Hop("<Metadata>k__BackingField");
        ClrObject ruleset = info.Hop("<Ruleset>k__BackingField");

        return new BeatmapState(
            Md5: info.Str("<MD5Hash>k__BackingField"),
            FileHash: info.Str("<Hash>k__BackingField"),
            OnlineId: info.Val<int>("<OnlineID>k__BackingField"),
            Artist: metadata.IsValid ? metadata.Str("<Artist>k__BackingField") : null,
            Title: metadata.IsValid ? metadata.Str("<Title>k__BackingField") : null,
            DifficultyName: info.Str("<DifficultyName>k__BackingField"),
            Ruleset: ruleset.IsValid ? ruleset.Str("<ShortName>k__BackingField") : null,
            StarRating: info.Val<double>("<StarRating>k__BackingField"));
    }

    private IReadOnlyList<ModState> readMods()
    {
        // OsuGameBase.SelectedMods is a Bindable<IReadOnlyList<Mod>>.
        var mods = new List<ModState>();

        foreach (ClrObject mod in game.Hop("SelectedMods", "<SelectedMods>k__BackingField").Hop("value").Items())
        {
            if (!mod.IsValid)
                continue;

            ClrType type = mod.Type!;
            double? speedChange = null;

            // Rate-changing mods (DT/NC/HT/DC) expose their rate as a BindableNumber<double>.
            if (type.GetFieldByName("<SpeedChange>k__BackingField") != null)
            {
                ClrObject bindable = mod.ReadObjectField("<SpeedChange>k__BackingField");

                if (bindable.IsValid)
                    speedChange = bindable.Val<double>("value");
            }

            mods.Add(new ModState(type.Name ?? "?", speedChange));
        }

        return mods;
    }

    private CursorPosition? readCursor()
    {
        // Game.Host -> GameHost.Root (the root input manager) -> CurrentState.Mouse.Position.
        ClrObject mouse = game.Hop("<Host>k__BackingField", "host")
                              .Hop("<Root>k__BackingField", "Root")
                              .Hop("<CurrentState>k__BackingField", "CurrentState")
                              .Hop("<Mouse>k__BackingField", "Mouse");

        if (!mouse.IsValid)
            return null;

        Float2 position = mouse.Field("<Position>k__BackingField", "Position").Read<Float2>(mouse.Address, false);
        return new CursorPosition(position.X, position.Y);
    }

    /// <summary>The leaderboard song select has loaded, or null while there is none.</summary>
    /// <exception cref="FieldPathException">A field on the way was renamed by a lazer update.</exception>
    public LeaderboardState? ReadLeaderboard()
    {
        // OsuGame.LeaderboardManager.scores is a Bindable<LeaderboardScores>.
        ClrObject manager = game.Hop("<LeaderboardManager>k__BackingField", "LeaderboardManager");
        ClrObject scores = manager.Hop("scores").Hop("value");

        if (!scores.IsValid)
            return null;

        ClrObject criteria = manager.Hop("<CurrentCriteria>k__BackingField", "CurrentCriteria");
        ClrObject beatmap = criteria.IsValid ? criteria.Hop("<Beatmap>k__BackingField", "Beatmap") : default;

        var top = new List<LeaderboardScore>();

        foreach (ClrObject score in scores.Hop("<TopScores>k__BackingField", "TopScores").Items())
        {
            if (!score.IsValid)
                continue;

            ClrValueType performance = score.ReadValueTypeField("<PP>k__BackingField");

            top.Add(new LeaderboardScore(
                TotalScore: score.Val<long>("<TotalScore>k__BackingField"),
                MaxCombo: score.Val<int>("<MaxCombo>k__BackingField"),
                Accuracy: score.Val<double>("<Accuracy>k__BackingField"),
                Misses: readStatistic(score, hit_result_miss),
                ModsJson: score.Str("<ModsJson>k__BackingField"),
                IsLegacy: score.Val<bool>("<IsLegacyScore>k__BackingField"),
                PerformancePoints: performance.ReadField<bool>("hasValue") ? performance.ReadField<double>("value") : null));
        }

        return new LeaderboardState(
            BeatmapOnlineId: beatmap.IsValid ? beatmap.Val<int>("<OnlineID>k__BackingField") : 0,
            TotalScores: scores.Val<int>("<TotalScores>k__BackingField"),
            Loading: manager.Hop("inFlightOnlineRequest").IsValid,
            TopScores: top);
    }

    /// <summary>Looks one hit result up in a score's Dictionary&lt;HitResult, int&gt; of statistics.</summary>
    private static int readStatistic(ClrObject score, int hitResult)
    {
        ClrObject dictionary = score.Hop("statistics");

        if (!dictionary.IsValid)
            return -1;

        ClrObject entries = dictionary.Hop("_entries");

        if (!entries.IsValid || !entries.IsArray)
            return 0;

        ClrArray array = entries.AsArray();
        int count = Math.Min(dictionary.Val<int>("_count"), array.Length);

        for (int i = 0; i < count; i++)
        {
            ClrValueType entry = array.GetStructValue(i);

            // Removed entries stay in the array, chained into a free list through "next" values below -1.
            if (entry.ReadField<int>("next") >= -1 && entry.ReadField<int>("key") == hitResult)
                return entry.ReadField<int>("value");
        }

        return 0;
    }

    #endregion

    #region Diagnostics

    /// <summary>
    /// Walks field names starting at the game object and describes what is found there. "[n]" indexes into a
    /// list or array and "[last]" takes its last item. This is the tool for finding a field's new name after
    /// a lazer update.
    /// </summary>
    public IReadOnlyList<string> Explore(IEnumerable<string> path)
    {
        ClrObject current = game;

        foreach (string step in path)
        {
            if (step.StartsWith("[", StringComparison.Ordinal))
            {
                List<ClrObject> items = current.Items();
                string index = step.Trim('[', ']');
                current = index == "last" ? items[items.Count - 1] : items[int.Parse(index, CultureInfo.InvariantCulture)];
            }
            else
                current = current.Hop(step);
        }

        return describe(current);
    }

    /// <summary>
    /// Walks field names like <see cref="Explore"/> and then lists the drawable found there with everything
    /// drawn inside it, each with where it is on screen: the tool for finding a free spot on a screen and
    /// the drawables to read its position from. Positions may be from when the drawable was last shown.
    /// </summary>
    public IReadOnlyList<string> DescribeTree(IEnumerable<string> path, int depth)
    {
        ClrObject current = path.Any() && path.First() == "screen" ? readCurrentScreen() : game;

        foreach (string step in path.Skip(path.Any() && path.First() == "screen" ? 1 : 0))
        {
            if (step.StartsWith("[", StringComparison.Ordinal))
            {
                List<ClrObject> items = current.Items();
                string index = step.Trim('[', ']');
                current = index == "last" ? items[items.Count - 1] : items[int.Parse(index, CultureInfo.InvariantCulture)];
            }
            else
                current = current.Hop(step);
        }

        var lines = new List<string>();
        describeTree(current, 0, depth, lines);
        return lines;
    }

    private void describeTree(ClrObject drawable, int level, int depth, List<string> lines)
    {
        if (!drawable.IsValid || lines.Count > 600)
            return;

        ClrType type = drawable.Type!;
        string name = type.Name ?? "?";
        string where = "(no position)";

        try
        {
            if (type.GetFieldByName("screenSpaceDrawQuadBacking") != null && readRegion(drawable, acceptStale: true) is ScreenRegion region)
                where = string.Format(CultureInfo.InvariantCulture, "x {0:F0}..{1:F0} y {2:F0}..{3:F0}", region.Left, region.Right, region.Top, region.Bottom);
        }
        catch (Exception e) when (e is FieldPathException || e is InvalidOperationException)
        {
            where = "(unreadable)";
        }

        string extra = string.Empty;

        try
        {
            if (type.GetFieldByName("alpha") != null)
            {
                float alpha = drawable.Val<float>("alpha");

                if (alpha < 0.999f)
                    extra += string.Format(CultureInfo.InvariantCulture, " alpha {0:F2}", alpha);
            }

            // Text says what a part of the screen is for.
            if (type.GetFieldByName("text") != null && type.GetFieldByName("text")!.IsObjectReference)
            {
                ClrObject text = drawable.ReadObjectField("text");

                if (text.IsValid && text.Type!.IsString)
                    extra += " \"" + text.AsString() + "\"";
            }
        }
        catch (Exception e) when (e is FieldPathException || e is InvalidOperationException || e is ArgumentException)
        {
            // Only decoration.
        }

        lines.Add(new string(' ', level * 2) + name.Substring(name.LastIndexOf('.') + 1) + "  " + where + extra);

        if (level >= depth || type.GetFieldByName("internalChildren") == null)
            return;

        foreach (ClrObject child in drawable.Hop("internalChildren").Items())
            describeTree(child, level + 1, depth, lines);
    }

    /// <summary>Lists the fields of a type by its full name, e.g. "osu.Game.Beatmaps.BeatmapInfo".</summary>
    public IReadOnlyList<string> DescribeType(string fullName)
    {
        var lines = new List<string>();
        ClrType? type = findType(fullName);

        if (type == null)
        {
            lines.Add($"{fullName}: not found (not loaded yet, or a generic type; reach those with 'explore' instead)");
            return lines;
        }

        lines.Add($"{type.Name}  (method table 0x{type.MethodTable:X}, base {type.BaseType?.Name ?? "none"})");

        foreach (ClrInstanceField field in type.Fields.OrderBy(f => f.Offset))
            lines.Add($"  +0x{field.Offset + IntPtr.Size:X3} {field.Name} : {typeNameOf(field)}");

        foreach (ClrStaticField field in type.StaticFields)
            lines.Add($"  static {field.Name} : {typeNameOf(field)}");

        return lines;
    }

    private static List<string> describe(ClrObject obj)
    {
        var lines = new List<string>();

        if (!obj.IsValid)
        {
            lines.Add(obj.IsNull ? "(null)" : $"(unreadable object at 0x{obj.Address:X})");
            return lines;
        }

        ClrType type = obj.Type!;
        lines.Add($"{type.Name} @ 0x{obj.Address:X}  (base {type.BaseType?.Name ?? "none"})");

        if (type.IsString)
        {
            lines.Add($"  \"{obj.AsString()}\"");
            return lines;
        }

        if (!obj.IsArray)
        {
            foreach (ClrInstanceField field in type.Fields.OrderBy(f => f.Offset))
                lines.Add($"  +0x{field.Offset + IntPtr.Size:X3} {field.Name} = {render(obj, field)}");
        }

        bool isCollection = obj.IsArray || type.GetFieldByName("_size") != null || type.GetFieldByName("list") != null;

        if (isCollection)
        {
            try
            {
                List<ClrObject> items = obj.Items();
                lines.Add($"  {items.Count} item(s):");

                for (int i = 0; i < Math.Min(items.Count, 40); i++)
                    lines.Add($"    [{i}] {(items[i].IsValid ? items[i].Type!.Name : "null")}");
            }
            catch (Exception e)
            {
                lines.Add($"  (items not listed: {e.Message})");
            }
        }

        return lines;
    }

    private static string render(ClrObject owner, ClrInstanceField field)
    {
        try
        {
            if (field.IsObjectReference)
            {
                ClrObject value = field.ReadObject(owner.Address, false);

                if (value.IsNull)
                    return "null";

                if (!value.IsValid)
                    return "(unreadable)";

                if (value.Type!.IsString)
                {
                    string text = value.AsString() ?? string.Empty;
                    return "\"" + (text.Length > 80 ? text.Substring(0, 80) + "..." : text) + "\"";
                }

                return "-> " + value.Type.Name;
            }

            switch (field.ElementType)
            {
                case ClrElementType.Boolean:
                    return field.Read<bool>(owner.Address, false).ToString();

                case ClrElementType.Int32:
                    return field.Read<int>(owner.Address, false).ToString(CultureInfo.InvariantCulture);

                case ClrElementType.Int64:
                    return field.Read<long>(owner.Address, false).ToString(CultureInfo.InvariantCulture);

                case ClrElementType.Float:
                    return field.Read<float>(owner.Address, false).ToString(CultureInfo.InvariantCulture);

                case ClrElementType.Double:
                    return field.Read<double>(owner.Address, false).ToString(CultureInfo.InvariantCulture);
            }

            if (field.Type?.Name == "osuTK.Vector2")
            {
                Float2 vector = field.Read<Float2>(owner.Address, false);
                return string.Format(CultureInfo.InvariantCulture, "({0}, {1})", vector.X, vector.Y);
            }

            if (field.Type?.Name == "osu.Framework.Graphics.Primitives.Quad")
            {
                QuadData quad = field.Read<QuadData>(owner.Address, false);
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "TL({0}, {1}) TR({2}, {3}) BL({4}, {5}) BR({6}, {7})",
                    quad.TopLeft.X, quad.TopLeft.Y, quad.TopRight.X, quad.TopRight.Y,
                    quad.BottomLeft.X, quad.BottomLeft.Y, quad.BottomRight.X, quad.BottomRight.Y);
            }

            return $"({typeNameOf(field)})";
        }
        catch (Exception e)
        {
            return $"(error: {e.Message})";
        }
    }

    private static string typeNameOf(ClrField field) => field.Type?.Name ?? field.ElementType.ToString();

    #endregion

    public void Dispose()
    {
        memory.Dispose();
        runtime.Dispose();
        dataTarget.Dispose();
    }

#pragma warning disable CS0649 // Filled by reading the target process's memory.
    private readonly struct Float2
    {
        public readonly float X;
        public readonly float Y;
    }

    /// <summary>Mirrors osu.Framework.Graphics.Primitives.Quad's field order.</summary>
    private readonly struct QuadData
    {
        public readonly Float2 TopLeft;
        public readonly Float2 BottomLeft;
        public readonly Float2 BottomRight;
        public readonly Float2 TopRight;
    }
#pragma warning restore CS0649
}
