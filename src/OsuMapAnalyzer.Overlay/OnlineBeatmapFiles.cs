using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;

namespace OsuMapAnalyzer.Overlay;

/// <summary>A beatmap that is known by its online id rather than by a file on disk.</summary>
/// <param name="Checksum">The MD5 of its .osu file as the website has it, if known.</param>
internal sealed record OnlineBeatmap(int Id, string? Checksum);

/// <summary>
/// The .osu files of beatmaps that are looked at online (lazer's beatmap info overlay) and may not be in
/// the player's library: fetched from the osu! website and kept in a folder of their own.
/// </summary>
/// <remarks>
/// This is the only place the program talks to the internet. A request names one beatmap id and nothing
/// else; it is the same public address the website's own "open in osu!" data comes from, needs no sign-in,
/// and at most one request goes out a second. A file that was fetched before is used again as long as it
/// still is the version the website has. Only the last few dozen beatmaps looked at are kept (a .osu file
/// is the chart alone, some 40 to 100 KB; the megabytes of a beatmap are its audio, which is never fetched).
/// </remarks>
internal sealed class OnlineBeatmapFiles
{
    private const string address = "https://osu.ppy.sh/osu/";
    private const int most_files_kept = 50;

    private static readonly TimeSpan request_spacing = TimeSpan.FromSeconds(1);

    private static readonly HttpClient client = createClient();

    private readonly string directory;
    private readonly Action<string> log;
    private DateTime lastRequest = DateTime.MinValue;

    public OnlineBeatmapFiles(Action<string> log)
    {
        this.log = log;
        directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu! Map Analyzer", "beatmaps");
    }

    private static HttpClient createClient()
    {
        var created = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        created.DefaultRequestHeaders.UserAgent.ParseAdd("osu-map-analyzer");
        return created;
    }

    /// <summary>The beatmap's .osu file, fetched if it is not here yet. Called on the analysis thread.</summary>
    /// <exception cref="IOException">The file could not be fetched; the message is fit to show.</exception>
    public string Fetch(OnlineBeatmap beatmap)
    {
        string path = Path.Combine(directory, beatmap.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".osu");

        // Without a checksum to compare with, whatever is here is taken as it is.
        if (File.Exists(path) && (beatmap.Checksum == null || string.Equals(md5Of(path), beatmap.Checksum, StringComparison.OrdinalIgnoreCase)))
        {
            touch(path);
            return path;
        }

        TimeSpan sinceLast = DateTime.UtcNow - lastRequest;

        if (sinceLast < request_spacing)
            Thread.Sleep(request_spacing - sinceLast);

        lastRequest = DateTime.UtcNow;

        byte[] content;

        try
        {
            using HttpResponseMessage response = client.GetAsync(address + beatmap.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)).GetAwaiter().GetResult();

            if (!response.IsSuccessStatusCode)
                throw new IOException($"the osu! website answered {(int)response.StatusCode} for beatmap {beatmap.Id}");

            content = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException)
        {
            throw new IOException("could not reach the osu! website", e);
        }

        // The website answers an unknown id with an empty page rather than an error.
        if (content.Length == 0)
            throw new IOException($"the osu! website has no file for beatmap {beatmap.Id}");

        Directory.CreateDirectory(directory);

        // Written under another name first, so that a file cut short is never taken for a beatmap.
        string partial = path + ".part";
        File.WriteAllBytes(partial, content);
        File.Move(partial, path, overwrite: true);

        log($"fetched beatmap {beatmap.Id} from the osu! website ({content.Length / 1024.0:F0} KB)");
        tidy();
        return path;
    }

    private static string md5Of(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(MD5.HashData(stream));
    }

    /// <summary>Marks a kept file as just used, which is what <see cref="tidy"/> goes by.</summary>
    private static void touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            // Then it merely counts as older than it is.
        }
    }

    /// <summary>Keeps only the beatmaps looked at most recently.</summary>
    private void tidy()
    {
        try
        {
            FileInfo[] files = new DirectoryInfo(directory).GetFiles("*.osu");

            foreach (FileInfo file in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(most_files_kept))
                file.Delete();
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            // Tidying can wait for another time.
        }
    }
}
