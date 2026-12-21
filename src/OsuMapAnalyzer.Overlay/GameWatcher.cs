using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace OsuMapAnalyzer.Overlay;

/// <summary>
/// Polls the game on a background thread: waits for osu!lazer or osu!stable to start, attaches, reads its
/// state and survives the game closing. If both run at once, the one in the foreground is reported.
/// </summary>
/// <remarks>
/// A read of the game can fail to come back. lazer is read through the library its own runtime ships for
/// describing its objects, while the game keeps running; that library is made for a program that stands
/// still, and when the game changes what is being described under it, it can end up going round in
/// circles for good. It happened on 2026-12-16 (see LazerSession): the watcher was gone, with one
/// processor core busy, until the overlay was restarted by hand. A thread in that state cannot be
/// interrupted, so the watcher only makes sure it is noticed: it counts a beat between everything it
/// does, and when the beats stop for <see cref="StuckAfterSeconds"/> it says so. The overlay then starts
/// itself anew, which ends the stuck thread with the process it is in.
/// </remarks>
internal sealed class GameWatcher : IDisposable
{
    /// <summary>How long the watcher may show no sign of life before it counts as stuck. Attaching takes a second or two.</summary>
    public const int StuckAfterSeconds = 20;

    /// <summary>
    /// For trying the above out: the number of overlays in a row, counting from the one started by hand,
    /// whose watcher stops a few seconds after it started as if a read had not come back.
    /// </summary>
    public const string TestStuckVariable = "OSU_MAP_ANALYZER_TEST_STUCK";

    private const int song_select_interval = 16;
    private const int idle_interval = 150;
    private const int retry_interval = 1500;
    private const int watchdog_interval = 2000;

    // After starting anew because of a stuck read, how long the game is left alone first: twice as long
    // each time in a row, so that something that goes wrong every time does not keep a core busy.
    private const int first_hold_off_seconds = 20;
    private const int longest_hold_off_seconds = 300;

    private static readonly (string Client, Func<Action<string>, IGameSession?> TryAttach)[] clients =
    {
        ("lazer", LazerSession.TryAttach),
        ("stable", StableSession.TryAttach),
    };

    private readonly Action<WatcherUpdate> publish;
    private readonly Action<string> log;
    private readonly Action<string> stuck;
    private readonly int hangsInARow;
    private readonly Thread thread;
    private readonly Timer watchdog;
    private readonly ManualResetEventSlim stopSignal = new ManualResetEventSlim();

    // An ordinary wait of 16 ms takes 16 to 31 (see PreciseTimer); the cursor should be followed evenly.
    private readonly PreciseTimer? preciseTimer = PreciseTimer.TryCreate();

    // Written by the watcher, read by the watchdog.
    private long beats;
    private volatile string doing = "starting";
    private long firstReadAt;

    // The watchdog's own.
    private long beatsSeen = -1;
    private int silentChecks;

    /// <param name="stuck">Called once, from another thread, with what the watcher was doing when it stopped showing signs of life.</param>
    /// <param name="hangsInARow">How many overlays before this one, one started by the other, ended that way.</param>
    public GameWatcher(Action<WatcherUpdate> publish, Action<string> log, Action<string> stuck, int hangsInARow)
    {
        this.publish = publish;
        this.log = log;
        this.stuck = stuck;
        this.hangsInARow = hangsInARow;
        thread = new Thread(run) { IsBackground = true, Name = "game watcher" };
        watchdog = new Timer(check);
    }

    /// <summary>How long ago the game was first read without trouble, or zero if it has not been yet.</summary>
    public TimeSpan ReadingFor => Interlocked.Read(ref firstReadAt) is long at and > 0 ? TimeSpan.FromMilliseconds(Environment.TickCount64 - at) : TimeSpan.Zero;

    public void Start()
    {
        thread.Start();
        watchdog.Change(watchdog_interval, watchdog_interval);
    }

    private void beat(string next)
    {
        doing = next;
        Interlocked.Increment(ref beats);
    }

    private void check(object? state)
    {
        long now = Interlocked.Read(ref beats);

        if (now != beatsSeen)
        {
            beatsSeen = now;
            silentChecks = 0;
            return;
        }

        // Counted in checks instead of taken from a clock, so that a computer waking from sleep does not
        // look like a watcher that got stuck.
        if (++silentChecks * watchdog_interval == StuckAfterSeconds * 1000)
            stuck(doing);
    }

    private void run()
    {
        var sessions = new Dictionary<string, IGameSession>();
        var lastAttachProblem = new Dictionary<string, string>();
        var sinceSearch = Stopwatch.StartNew();
        var sinceStart = Stopwatch.StartNew();
        bool searched = false;
        bool announcedWaiting = false;

        int holdOff = hangsInARow == 0 ? 0 : (int)Math.Min(longest_hold_off_seconds, first_hold_off_seconds * Math.Pow(2, hangsInARow - 1)) * 1000;

        if (holdOff > 0)
            log($"started anew after a read of the game did not come back ({hangsInARow} in a row); looking for the game again in {holdOff / 1000} s");

        bool pretendStuck = int.TryParse(Environment.GetEnvironmentVariable(TestStuckVariable), out int stuckOverlays) && hangsInARow < stuckOverlays;

        try
        {
            while (!stopSignal.IsSet)
            {
                beat("looking for the game");

                if (pretendStuck && sinceStart.ElapsedMilliseconds >= 3000)
                {
                    beat("pretending to read the game (a test)");
                    Thread.Sleep(Timeout.Infinite);
                }

                // Look for a client that is not attached yet, but not on every pass: listing processes is slow
                // compared with reading the game.
                if (sessions.Count < clients.Length && sinceStart.ElapsedMilliseconds >= holdOff && (!searched || sinceSearch.ElapsedMilliseconds >= retry_interval))
                {
                    searched = true;
                    sinceSearch.Restart();

                    foreach ((string client, var tryAttach) in clients)
                    {
                        if (sessions.ContainsKey(client))
                            continue;

                        beat($"attaching to {client}");

                        try
                        {
                            if (tryAttach(log) is IGameSession session)
                            {
                                sessions[client] = session;
                                announcedWaiting = false;
                            }

                            lastAttachProblem.Remove(client);
                        }
                        catch (Exception e)
                        {
                            // Most likely the game is still starting up and has not got far enough to be read.
                            if (!lastAttachProblem.TryGetValue(client, out string? previous) || previous != e.Message)
                            {
                                log($"could not attach to {client} yet: {e.Message}");
                                lastAttachProblem[client] = e.Message;
                            }
                        }
                    }
                }

                if (sessions.Count == 0)
                {
                    if (!announcedWaiting)
                    {
                        log("waiting for osu! (lazer or stable) to start");
                        announcedWaiting = true;
                    }

                    publish(WatcherUpdate.NoGame);
                    stopSignal.Wait(retry_interval);
                    continue;
                }

                WatcherUpdate? chosen = null;

                foreach ((string client, _) in clients)
                {
                    if (!sessions.TryGetValue(client, out IGameSession? session))
                        continue;

                    WatcherUpdate update;

                    beat($"reading {client}");

                    try
                    {
                        update = session.Read();

                        if (Interlocked.Read(ref firstReadAt) == 0)
                            Interlocked.Exchange(ref firstReadAt, Environment.TickCount64);
                    }
                    catch (Exception e)
                    {
                        log($"lost {client} ({e.Message}); waiting for it to come back");
                        session.Dispose();
                        sessions.Remove(client);
                        continue;
                    }

                    // With both clients running, the one the player is looking at wins.
                    if (chosen == null || update.Window?.IsForeground == true)
                        chosen = update;
                }

                if (chosen == null)
                {
                    publish(WatcherUpdate.NoGame);
                    continue;
                }

                publish(chosen);
                beat("waiting for the next look at the game");

                // Hover needs smooth cursor tracking on song select; nothing else needs to be fast.
                if (chosen.HiddenBecause != null)
                    stopSignal.Wait(idle_interval);
                else if (preciseTimer == null)
                    stopSignal.Wait(song_select_interval);
                else
                {
                    preciseTimer.Start(TimeSpan.FromMilliseconds(song_select_interval));
                    WaitHandle.WaitAny(new WaitHandle[] { stopSignal.WaitHandle, preciseTimer });
                }
            }
        }
        finally
        {
            foreach (IGameSession session in sessions.Values)
                session.Dispose();
        }
    }

    public void Dispose()
    {
        watchdog.Dispose();
        stopSignal.Set();

        if (thread.IsAlive)
            thread.Join(TimeSpan.FromSeconds(3));

        preciseTimer?.Dispose();
    }
}
