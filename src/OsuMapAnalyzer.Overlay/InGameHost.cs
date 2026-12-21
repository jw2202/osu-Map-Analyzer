using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace OsuMapAnalyzer.Overlay;

/// <summary>How the panel may be drawn inside the game's own frame instead of in a window over it.</summary>
internal enum InGameMode
{
    /// <summary>Never: the overlay stays a separate window and touches nothing in the game.</summary>
    Off,

    /// <summary>Only when no window can be shown over the game (osu!stable in fullscreen).</summary>
    Fullscreen,

    /// <summary>Always.</summary>
    Always,
}

/// <summary>
/// Shows pictures inside the game's own frame, for when no window can be shown over the game.
/// </summary>
/// <remarks>
/// The work is done by a helper (ingame/host.mjs, run with Node.js) around the asdf-overlay library, the
/// one tosu's in-game overlay uses: it loads the library's DLL into the game, and the DLL draws a texture
/// over every frame the game presents. This is the one part of the program that is not read-only towards
/// the game, so it is only used when the overlay was started with --in-game. Once loaded, the DLL stays in
/// the game until the game closes; removing the picture and disconnecting leaves it idle.
///
/// Pictures are handed over through the helper's standard input (the format is described in host.mjs).
/// Only the newest one counts: a picture that arrives while another is being written replaces it.
/// </remarks>
internal sealed class InGameHost : IDisposable
{
    private const byte message_frame = 1;
    private const byte message_clear = 2;
    private const byte message_quit = 3;

    private const int header_length = 5;
    private const int frame_header_length = 16;

    /// <summary>
    /// Extra arguments for the helper, separated by spaces: "--trace" adds the library's own messages to
    /// the log, "--dry-run" makes the helper only pretend (nothing is loaded into any game).
    /// </summary>
    public const string ExtraArgumentsVariable = "OSU_MAP_ANALYZER_INGAME_ARGS";

    private readonly Process process;
    private readonly Action<string> log;
    private readonly Thread writer;
    private readonly object gate = new object();

    private byte[]? waiting;
    private bool closing;
    private volatile bool failed;
    private volatile bool announcedDrawing;

    private InGameHost(int gameProcessId, Process process, Action<string> log)
    {
        GameProcessId = gameProcessId;
        this.process = process;
        this.log = log;

        process.OutputDataReceived += (_, e) => onEvent(e.Data);
        process.ErrorDataReceived += (_, e) => onNote(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        writer = new Thread(write) { IsBackground = true, Name = "in-game host writer" };
        writer.Start();
    }

    public int GameProcessId { get; }

    /// <summary>The helper is gone: it could not attach, the game closed, or it crashed.</summary>
    public bool HasExited => process.HasExited;

    /// <summary>The helper said it could not get into the game.</summary>
    public bool Failed => failed;

    /// <summary>Starts the helper for a game. Null if it cannot be started at all.</summary>
    public static InGameHost? Start(int gameProcessId, Action<string> log)
    {
        string script = Path.Combine(AppContext.BaseDirectory, "ingame", "host.mjs");

        if (!File.Exists(script))
        {
            log($"cannot draw inside the game: {script} is missing");
            return null;
        }

        // A release carries its own Node.js next to the helper, so that nothing has to be installed for
        // this; a build from source uses the one on the PATH.
        string ownNode = Path.Combine(Path.GetDirectoryName(script)!, "node.exe");

        var start = new ProcessStartInfo(File.Exists(ownNode) ? ownNode : "node")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(script)!,
        };

        start.ArgumentList.Add(script);
        start.ArgumentList.Add(gameProcessId.ToString(CultureInfo.InvariantCulture));

        foreach (string extra in (Environment.GetEnvironmentVariable(ExtraArgumentsVariable) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            start.ArgumentList.Add(extra);

        try
        {
            Process? process = Process.Start(start);

            if (process == null)
            {
                log("cannot draw inside the game: the helper did not start");
                return null;
            }

            log($"drawing inside the game: started the helper (pid {process.Id}) for game pid {gameProcessId}");
            return new InGameHost(gameProcessId, process, log);
        }
        catch (Win32Exception e)
        {
            log($"cannot draw inside the game: Node.js could not be started ({e.Message}); a release has its own in the ingame folder, a build from source needs it installed and on the PATH");
            return null;
        }
    }

    /// <summary>
    /// Shows a picture with its top-left corner at (x, y) in the game's client area, replacing the one on show.
    /// </summary>
    /// <param name="pixels">Rows of BGRA with straight alpha, <paramref name="width"/> * <paramref name="height"/> * 4 bytes.</param>
    public void Present(int x, int y, int width, int height, byte[] pixels)
    {
        if (pixels.Length != width * height * 4)
            throw new ArgumentException($"{width}x{height} needs {width * height * 4} bytes, got {pixels.Length}", nameof(pixels));

        byte[] message = new byte[header_length + frame_header_length + pixels.Length];

        message[0] = message_frame;
        BitConverter.TryWriteBytes(message.AsSpan(1), (uint)(frame_header_length + pixels.Length));
        BitConverter.TryWriteBytes(message.AsSpan(header_length), x);
        BitConverter.TryWriteBytes(message.AsSpan(header_length + 4), y);
        BitConverter.TryWriteBytes(message.AsSpan(header_length + 8), width);
        BitConverter.TryWriteBytes(message.AsSpan(header_length + 12), height);
        pixels.CopyTo(message, header_length + frame_header_length);

        post(message);
    }

    /// <summary>Removes the picture.</summary>
    public void Clear() => post(new byte[] { message_clear, 0, 0, 0, 0 });

    private void post(byte[] message)
    {
        lock (gate)
        {
            if (closing)
                return;

            waiting = message;
            Monitor.Pulse(gate);
        }
    }

    private void write()
    {
        Stream input = process.StandardInput.BaseStream;

        try
        {
            while (true)
            {
                byte[] message;

                lock (gate)
                {
                    while (waiting == null)
                        Monitor.Wait(gate);

                    message = waiting;
                    waiting = null;
                }

                input.Write(message, 0, message.Length);
                input.Flush();

                if (message[0] == message_quit)
                    return;
            }
        }
        catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException)
        {
            // The helper is gone; HasExited tells the overlay.
        }
    }

    private void onEvent(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            string name = root.GetProperty("event").GetString() ?? string.Empty;

            switch (name)
            {
                case "attached":
                    log("drawing inside the game: the overlay library is loaded in the game");
                    break;

                case "surface":
                    announcedDrawing = false;
                    log($"drawing inside the game: the game presents to a {text(root, "width")}x{text(root, "height")} surface"
                        + (root.TryGetProperty("kind", out JsonElement kind) ? $" ({kind.GetString()})" : " (resized)"));
                    break;

                case "surface-gone":
                    log("drawing inside the game: the game dropped its surface");
                    break;

                case "drawn":
                    // Every picture is confirmed. One line each time the panel comes up is enough: the first
                    // picture after the game got a surface, or after the picture was taken away.
                    if (root.TryGetProperty("nothing", out _))
                        announcedDrawing = false;
                    else if (!announcedDrawing)
                    {
                        announcedDrawing = true;
                        log($"drawing inside the game: showing a {text(root, "width")}x{text(root, "height")} picture at ({text(root, "x")}, {text(root, "y")})"
                            + (root.TryGetProperty("newTexture", out JsonElement fresh) && fresh.ValueKind == JsonValueKind.True ? ", in a new texture" : ", in the texture the game already had"));
                    }

                    break;

                case "failed":
                    failed = true;
                    log($"cannot draw inside the game: {text(root, "message")}");
                    break;

                case "error":
                    log($"drawing inside the game: error while {text(root, "during")}: {text(root, "message")}");
                    break;

                case "disconnected":
                    log("drawing inside the game: the game closed the connection");
                    break;
            }
        }
        catch (Exception e) when (e is JsonException || e is KeyNotFoundException || e is InvalidOperationException)
        {
            log($"drawing inside the game: the helper said something unexpected: {line}");
        }
    }

    private void onNote(string? line)
    {
        if (!string.IsNullOrWhiteSpace(line))
            log($"in-game helper: {line}");
    }

    private static string text(JsonElement root, string property) =>
        root.TryGetProperty(property, out JsonElement value) ? value.ToString() : "?";

    public void Dispose()
    {
        lock (gate)
        {
            if (closing)
                return;

            // The last thing the helper is told: remove the picture, disconnect, exit.
            closing = true;
            waiting = new byte[] { message_quit, 0, 0, 0, 0 };
            Monitor.Pulse(gate);
        }

        try
        {
            if (!process.WaitForExit(2000))
                process.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException || e is Win32Exception)
        {
            // Already gone.
        }

        process.Dispose();
    }
}
