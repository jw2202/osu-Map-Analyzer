using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OsuMapAnalyzer.Engine;
using OsuMapAnalyzer.Memory;

namespace OsuMapAnalyzer.Overlay;

/// <summary>The outcome of analysing one beatmap + mod selection.</summary>
/// <param name="Key">Identifies the request this answers (see <see cref="AnalysisWorker.KeyFor"/>).</param>
/// <param name="Profile">The result, or null if the map could not be analysed.</param>
/// <param name="Problem">Why there is no result, in words fit to show to the player.</param>
internal sealed record AnalysisResult(string Key, MapProfile? Profile, string? Problem)
{
    /// <summary>The problem may be gone the next time (the network was down): do not remember this answer.</summary>
    public bool Temporary { get; init; }
}

/// <summary>
/// Runs beatmap analysis off the UI thread. Only the most recent request matters: scrolling through the
/// song list queues nothing up, the worker just analyses whatever is selected when it becomes free.
/// </summary>
internal sealed class AnalysisWorker : IDisposable
{
    private const int max_cached_results = 512;

    private readonly Action<AnalysisResult> publish;
    private readonly Action<string> log;
    private readonly Thread thread;
    private readonly AutoResetEvent wake = new AutoResetEvent(false);
    private readonly Dictionary<string, AnalysisResult> cache = new Dictionary<string, AnalysisResult>();
    private readonly OnlineBeatmapFiles onlineFiles;
    private readonly object gate = new object();

    private Job? pending;
    private volatile bool stopping;

    public AnalysisWorker(Action<AnalysisResult> publish, Action<string> log)
    {
        this.publish = publish;
        this.log = log;
        onlineFiles = new OnlineBeatmapFiles(log);
        thread = new Thread(run) { IsBackground = true, Name = "beatmap analysis" };
        thread.Start();
    }

    /// <summary>A beatmap file analysed with the same mods always gives the same result.</summary>
    public static string KeyFor(string fileHash, IReadOnlyList<ModState> mods) =>
        fileHash + "|" + string.Join(",", mods.Select(m => m.TypeName + "@" + m.SpeedChange));

    /// <summary>Asks for an analysis. The answer arrives through the publish callback, on the worker thread.</summary>
    /// <param name="osuFilePath">The beatmap's file, or null for a beatmap that has to be fetched first.</param>
    /// <param name="online">What to fetch when there is no file.</param>
    public void Request(string key, string? osuFilePath, OnlineBeatmap? online, IReadOnlyList<ModState> mods)
    {
        lock (gate)
            pending = new Job(key, osuFilePath, online, mods.Select(m => new ModSetting(m.TypeName, m.SpeedChange)).ToList());

        wake.Set();
    }

    private void run()
    {
        while (!stopping)
        {
            wake.WaitOne();

            Job? job;

            lock (gate)
            {
                job = pending;
                pending = null;
            }

            if (job == null)
                continue;

            if (!cache.TryGetValue(job.Key, out AnalysisResult? result))
            {
                result = analyse(job);

                if (cache.Count >= max_cached_results)
                    cache.Clear();

                if (!result.Temporary)
                    cache[job.Key] = result;
            }

            publish(result);
        }
    }

    private AnalysisResult analyse(Job job)
    {
        try
        {
            string path = job.OsuFilePath ?? onlineFiles.Fetch(job.Online!);
            return new AnalysisResult(job.Key, MapAnalyzer.Analyze(path, job.Mods), null);
        }
        catch (AnalysisException e)
        {
            return new AnalysisResult(job.Key, null, e.Message);
        }
        catch (System.IO.IOException e) when (job.OsuFilePath == null)
        {
            // Not kept as the answer for this beatmap: the next look at it tries again.
            log($"no analysis: {e.Message}");
            return new AnalysisResult(job.Key, null, "could not get the beatmap") { Temporary = true };
        }
        catch (Exception e)
        {
            // The analysis runs lazer's own code on arbitrary beatmaps; one odd map must not take the overlay down.
            log($"analysis failed: {e.GetType().Name}: {e.Message}");
            return new AnalysisResult(job.Key, null, "analysis failed");
        }
    }

    public void Dispose()
    {
        stopping = true;
        wake.Set();
    }

    private sealed record Job(string Key, string? OsuFilePath, OnlineBeatmap? Online, IReadOnlyList<ModSetting> Mods);
}
