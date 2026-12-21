using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OsuMapAnalyzer.Engine;
using OsuMapAnalyzer.Memory;

namespace OsuMapAnalyzer.Overlay;

internal static class Program
{
    private const string usage = "usage: lazer-overlay [--in-game fullscreen|always] [--log <file>] [--always-show] [--seconds N]\n"
                                 + "       lazer-overlay --render-preview <directory> [--file <map.osu> [--mods HardRock,DoubleTime]] [--prefix <name>] [--unit <n>[,<n>...]]\n"
                                 + "\n"
                                 + "--in-game lets the panel be drawn inside the game's own frame, by loading the asdf-overlay library into\n"
                                 + "the game (what tosu's in-game overlay does; needs Node.js): 'fullscreen' only where no window can be\n"
                                 + "shown over the game (osu!stable in fullscreen), 'always' everywhere. Without it nothing in the game is\n"
                                 + "touched and the panel is a window, which osu!stable in fullscreen keeps off the screen.\n"
                                 + "--log also writes what the overlay does to a file (started afresh on every run).";

    // Not for a person to pass: how an overlay that started itself anew tells the new one how many in a
    // row have now ended because a read of the game did not come back (see GameWatcher).
    private const string after_hang_option = "--after-hang";

    // Reading the game for this long without trouble ends such a row.
    private static readonly TimeSpan settled_after = TimeSpan.FromMinutes(2);

    private static readonly object log_gate = new object();
    private static StreamWriter? logFile;
    private static int startedAgain;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine(usage);
            return 0;
        }

        string? previewDirectory = option(args, "--render-preview");

        if (previewDirectory != null)
            return renderPreview(previewDirectory, option(args, "--file"), option(args, "--mods"), option(args, "--prefix") ?? string.Empty, option(args, "--unit"));

        // Normally the overlay only shows while the game is the foreground window. --always-show ignores that.
        bool alwaysShow = args.Contains("--always-show");
        string? seconds = option(args, "--seconds");

        InGameMode inGame;

        switch (option(args, "--in-game"))
        {
            case null:
                inGame = InGameMode.Off;
                break;

            case "fullscreen":
                inGame = InGameMode.Fullscreen;
                break;

            case "always":
                inGame = InGameMode.Always;
                break;

            default:
                Console.Error.WriteLine(usage);
                return 64;
        }

        int hangs = int.TryParse(option(args, after_hang_option), NumberStyles.None, CultureInfo.InvariantCulture, out int counted) ? counted : 0;

        if (option(args, "--log") is string logPath)
        {
            try
            {
                // An overlay that started itself anew carries on in the log of the one before it: that is
                // where it says why.
                logFile = new StreamWriter(logPath, append: hangs > 0) { AutoFlush = true };
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"cannot write the log to {logPath}: {e.Message}");
            }
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new OverlayWindow(requireForeground: !alwaysShow, inGame, log);

        bool startAnew = false;
        GameWatcher? stuckWatcher = null;

        using var watcher = new GameWatcher(window.Post, log, doing =>
        {
            int next = stuckWatcher!.ReadingFor >= settled_after ? 1 : hangs + 1;

            log($"no sign of life from the game watcher for {GameWatcher.StuckAfterSeconds} s while {doing}: a read of the game did not come back. "
                + "It cannot be interrupted, so the overlay starts itself anew.");

            startAnew = true;
            app.Dispatcher.BeginInvoke(new Action(app.Shutdown));

            // Should the window not get around to closing either, the new overlay is started regardless.
            new Thread(() =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(10));
                startAgain(args, next);
                Environment.Exit(3);
            }) { IsBackground = true, Name = "restart of last resort" }.Start();
        }, hangs);

        stuckWatcher = watcher;
        watcher.Start();

        if (seconds != null)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(double.Parse(seconds, CultureInfo.InvariantCulture)) };
            timer.Tick += (_, _) => app.Shutdown();
            timer.Start();
        }

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            app.Dispatcher.BeginInvoke(new Action(app.Shutdown));
        };

        try
        {
            Console.Title = "osu! Map Analyzer";
        }
        catch (IOException)
        {
            // No console to name: started with its output sent somewhere else.
        }

        log($"osu! Map Analyzer {version()} running"
            + (inGame == InGameMode.Off ? string.Empty : $", allowed to draw inside the game ({inGame.ToString().ToLowerInvariant()})")
            + "; close this window or press Ctrl+C to quit");
        app.Run();

        // Takes the picture out of the game and lets the helper go before the process ends.
        window.Close();

        if (startAnew)
            startAgain(args, watcher.ReadingFor >= settled_after ? 1 : hangs + 1);

        return 0;
    }

    /// <summary>
    /// Starts another overlay with the arguments this one was given. This process is about to end, and
    /// with it the thread that is stuck in a read of the game.
    /// </summary>
    private static void startAgain(string[] args, int hangs)
    {
        if (Interlocked.Exchange(ref startedAgain, 1) != 0)
            return;

        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == after_hang_option)
            {
                i++;
                continue;
            }

            start.ArgumentList.Add(args[i]);
        }

        start.ArgumentList.Add(after_hang_option);
        start.ArgumentList.Add(hangs.ToString(CultureInfo.InvariantCulture));

        // The new overlay writes to the same file.
        lock (log_gate)
        {
            logFile?.Dispose();
            logFile = null;
        }

        try
        {
            Process.Start(start)?.Dispose();
        }
        catch (Exception e) when (e is Win32Exception || e is InvalidOperationException)
        {
            Console.Error.WriteLine($"could not start the overlay anew: {e.Message}");
        }
    }

    /// <summary>
    /// Draws the panel to PNG files without opening any window, to check the layout. Shows the given beatmap
    /// file, or without one the live game's current beatmap when lazer is running.
    /// </summary>
    /// <param name="unitList">
    /// How many pixels a panel unit is; 4/3 if not given, which is what a game window 1080 pixels high makes
    /// it. Several, separated by commas, are drawn one after the other (the in-game pictures by one and the
    /// same window, as when the game's window changes size), each under its own name.
    /// </param>
    private static int renderPreview(string directory, string? file, string? modNames, string prefix, string? unitList)
    {
        Directory.CreateDirectory(directory);

        GameSnapshot? snapshot = null;
        MapProfile? profile = null;
        string? problem = "lazer is not running";

        // Only used with a file: the mods to analyse it with, by their names in the game's code.
        ModState[] fileMods = (modNames ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                                       .Select(name => new ModState("osu.Game.Rulesets.Osu.Mods.OsuMod" + name, null))
                                                       .ToArray();

        try
        {
            LazerProcess? process = file == null ? LazerProcess.Find() : null;

            if (file != null)
                profile = MapAnalyzer.Analyze(file, fileMods.Select(m => new ModSetting(m.TypeName, m.SpeedChange)));

            if (process != null)
            {
                using LazerReader reader = LazerReader.Attach(process);
                snapshot = reader.Read();
                problem = "no beatmap";

                if (reader.DataDirectory != null && !string.IsNullOrEmpty(snapshot.Beatmap?.FileHash))
                {
                    // Through the same background worker the live overlay uses, so the preview exercises it too.
                    AnalysisResult? result = null;
                    using var finished = new ManualResetEventSlim();
                    using var worker = new AnalysisWorker(r =>
                    {
                        result = r;
                        finished.Set();
                    }, log);

                    string fileHash = snapshot.Beatmap!.FileHash!;
                    worker.Request(AnalysisWorker.KeyFor(fileHash, snapshot.Mods), LazerFileStore.PathFor(reader.DataDirectory, fileHash), online: null, snapshot.Mods);

                    if (finished.Wait(TimeSpan.FromSeconds(60)) && result != null)
                    {
                        profile = result.Profile;
                        problem = result.Problem;
                    }
                    else
                        problem = "analysis timed out";
                }
            }
        }
        catch (Exception e)
        {
            problem = e.Message;
            Console.WriteLine($"rendering an empty panel: {e.Message}");
        }

        (double Unit, string Prefix)[] units = unitList == null
            ? new[] { (4.0 / 3, prefix) }
            : unitList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                      .Select(text => double.Parse(text, CultureInfo.InvariantCulture))
                      .Select((unit, index) => (unit, $"{prefix}{index + 1}-at-{unit.ToString("0.000", CultureInfo.InvariantCulture)}-"))
                      .ToArray();

        foreach ((double unit, string unitPrefix) in units)
        {
            int width = (int)Math.Ceiling(SkillPanel.PanelWidth * unit) + 57;
            int height = (int)Math.Ceiling(SkillPanel.ExpandedHeight * unit) + 48;

            foreach (bool expanded in new[] { false, true })
            {
                var panel = new SkillPanel
                {
                    LayoutTransform = new ScaleTransform(unit, unit),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(30, 24, 0, 0),
                };

                panel.SetTextScale(unit, 1);
                panel.SetProfile(profile, snapshot?.Mods ?? fileMods, problem);
                panel.SetExpanded(expanded, animate: false);

                // A stand-in for what is behind the overlay in game: a dark wedge over a mid-tone background.
                var backdrop = new Grid { Width = width, Height = height, Background = new SolidColorBrush(Color.FromRgb(0x6B, 0x5C, 0x8E)) };
                backdrop.Children.Add(new Border
                {
                    Height = 190,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x1C, 0x1A, 0x24)),
                });
                backdrop.Children.Add(panel);

                backdrop.Measure(new Size(width, height));
                backdrop.Arrange(new Rect(0, 0, width, height));
                backdrop.UpdateLayout();

                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(backdrop);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));

                string path = Path.Combine(directory, unitPrefix + (expanded ? "expanded.png" : "collapsed.png"));

                using (FileStream stream = File.Create(path))
                    encoder.Save(stream);

                Console.WriteLine($"wrote {path}");
            }
        }

        renderInGamePreview(directory, units, profile, snapshot?.Mods ?? fileMods, problem);
        return 0;
    }

    /// <summary>
    /// The pictures a game would be handed with --in-game, written the way the game would blend them over a
    /// mid-tone background. With "--dry-run" among the helper's extra arguments they are also passed through
    /// the helper, which then only pretends to hand them on.
    /// </summary>
    private static void renderInGamePreview(string directory, (double Unit, string Prefix)[] units, MapProfile? profile, IReadOnlyList<ModState> mods, string? problem)
    {
        var window = new OverlayWindow(requireForeground: false, InGameMode.Off, log);

        bool throughHelper = (Environment.GetEnvironmentVariable(InGameHost.ExtraArgumentsVariable) ?? string.Empty).Contains("--dry-run");
        using InGameHost? host = throughHelper ? InGameHost.Start(Environment.ProcessId, log) : null;

        // Collapsed, three steps of unfolding, expanded, and collapsed again: the last one is the case of a
        // picture shown again in a size the game has seen before.
        var pictures = new[] { (0.0, "ingame-collapsed"), (0.1, "ingame-open-10"), (0.35, "ingame-open-35"), (0.7, "ingame-open-70"), (1.0, "ingame-expanded"), (0.0, "ingame-collapsed-again") };
        double unit = units[^1].Unit;

        foreach ((double pictureUnit, string prefix, double expansion, string name) in units.SelectMany(u => pictures.Select(p => (u.Unit, u.Prefix, p.Item1, p.Item2))))
        {
            (byte[] pixels, int width, int height) = window.RenderForGame(profile, mods, problem, pictureUnit, expansion);

            host?.Present(30, 24, width, height, pixels);

            // What the library in the game does with each pixel: colour * alpha + background * (1 - alpha).
            byte[] blended = new byte[pixels.Length];

            for (int i = 0; i < pixels.Length; i += 4)
            {
                double alpha = pixels[i + 3] / 255.0;

                blended[i] = (byte)Math.Round(pixels[i] * alpha + 0x8E * (1 - alpha));
                blended[i + 1] = (byte)Math.Round(pixels[i + 1] * alpha + 0x5C * (1 - alpha));
                blended[i + 2] = (byte)Math.Round(pixels[i + 2] * alpha + 0x6B * (1 - alpha));
                blended[i + 3] = 255;
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, blended, width * 4)));

            string path = Path.Combine(directory, prefix + name + ".png");

            using (FileStream stream = File.Create(path))
                encoder.Save(stream);

            Console.WriteLine($"wrote {path} ({width}x{height})");

            // Give the helper time to answer before the next picture replaces this one.
            if (host != null)
                Thread.Sleep(400);
        }

        // A transition is drawn picture by picture; how many a second there can be depends on this.
        const int steps = 120;
        var timer = new System.Diagnostics.Stopwatch();
        double longest = 0;
        double total = 0;

        for (int i = 1; i <= steps; i++)
        {
            timer.Restart();
            window.RenderStepForGame(unit, (double)i / steps);
            double taken = timer.Elapsed.TotalMilliseconds;

            total += taken;
            longest = Math.Max(longest, taken);
        }

        Console.WriteLine($"one picture of the panel on its way open takes {total / steps:F2} ms to make (longest of {steps}: {longest:F2} ms)");

        // With the helper pretending: whole transitions, as a hover would cause them. The window logs how
        // evenly each was drawn.
        if (host != null)
        {
            foreach (bool open in new[] { false, true, false, true })
            {
                window.StartTransitionForGame(Environment.ProcessId, unit, open);
                pumpUntil(() => !window.TransitionRunning, TimeSpan.FromSeconds(2));
            }
        }

        window.Close();
    }

    /// <summary>Runs the dispatcher, which no application is running here, until a condition holds.</summary>
    private static void pumpUntil(Func<bool> done, TimeSpan atMost)
    {
        var frame = new DispatcherFrame();
        var started = System.Diagnostics.Stopwatch.StartNew();

        var poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(2) };
        poll.Tick += (_, _) =>
        {
            if (done() || started.Elapsed > atMost)
                frame.Continue = false;
        };
        poll.Start();

        Dispatcher.PushFrame(frame);
        poll.Stop();
    }

    /// <summary>The version this was built as, without what the build adds to it (the commit it was built from).</summary>
    private static string version()
    {
        string? informational = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return (informational ?? "?").Split('+')[0];
    }

    private static string? option(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    // Called from several threads: the window's, the watcher's and the in-game helper's readers.
    private static void log(string message)
    {
        string line = $"[{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}] {message}";

        lock (log_gate)
        {
            Console.WriteLine(line);
            logFile?.WriteLine(line);
        }
    }
}
