# Development

| Folder | What it is |
|---|---|
| `src/OsuMapAnalyzer.Engine` | The analysis in C#: measurements, reference data, comparison. Reads beatmaps with lazer's own osu! ruleset library |
| `src/OsuMapAnalyzer.Memory` | Reads the state of a running osu!lazer or osu!stable |
| `src/OsuMapAnalyzer.Overlay` | The overlay (`lazer-overlay`) |
| `src/OsuMapAnalyzer.Analyze` | `map-analyze`: the analysis from the command line, and the tool that builds the reference data |
| `src/OsuMapAnalyzer.Probe` | `lazer-probe`: prints what the memory readers see, for finding out what a game update changed |
| `extension` | The browser extension, with the same analysis in JavaScript (`extension/engine`) |
| `tools`, `.github/workflows` | The scripts that pack the two downloads, and the workflow that publishes them when a version tag is pushed |

Build everything, and analyse a file from the command line:

```
dotnet build -c Release
src\OsuMapAnalyzer.Analyze\bin\Release\net10.0\map-analyze.exe path\to\map.osu --mods DoubleTime
```

The build reports NuGet security advisories (NU1902, NU1903) for AutoMapper and SixLabors.ImageSharp. Both come in with the osu! libraries; this project does not choose their versions.

## The overlay

`dotnet publish src/OsuMapAnalyzer.Overlay -c Release -o artifacts/overlay` builds the overlay for use on the machine it was built on; `lazer-overlay --help` lists what it can be started with. Drawing inside the game (`--in-game`) also needs [Node.js](https://nodejs.org) on the PATH and the asdf-overlay library, fetched once with `npm ci` in `src/OsuMapAnalyzer.Overlay/ingame`. `--in-game always` has only been tried on osu!stable.

## The extension

To run it from this folder instead of from the store, in Chrome or Edge:

1. Open `chrome://extensions` (`edge://extensions` in Edge) and turn on **Developer mode**.
2. Choose **Load unpacked** and pick the `extension` folder (or an unpacked `osu-map-analyzer-extension-<version>.zip` from a [release](https://github.com/jw2202/osu-Map-Analyzer/releases)).

After changing its files, press the reload button on the extension's card. Tested with Chrome 159 and Edge 159.

## Two engines, one set of numbers

The extension cannot run C#, so `extension/engine` is a second implementation. It follows lazer's code step by step for decoding beatmaps, slider paths and stacking, down to single-precision arithmetic, and has to give the same numbers as the C# engine. On 8,396 test maps (file format versions 3 to 128) all sixteen values are bit-identical and every text shown is the same.

A change to an indicator, to the comparison or to the reference data goes into both engines. To check that they still agree, on any list of `.osu` files (one path per line):

```
src\OsuMapAnalyzer.Analyze\bin\Release\net10.0\map-analyze.exe --exact list.txt > exact.jsonl
node extension/tests/compare.mjs exact.jsonl
```

## Reference data

`src/OsuMapAnalyzer.Engine/Reference` holds `reference-maps.tsv` and `angle-frequency.tsv`, which are embedded in the C# engine, and `tournament-pools.tsv`, the list of mappool picks they were measured from (tournament, round, slot, beatmap id). `extension/reference` holds copies of the first two, and the comparison script refuses to run when they differ.

To build the two tables again after changing an indicator, put the pool beatmaps into one folder as `<beatmap id>.osu` (they are not in this repository; `https://osu.ppy.sh/osu/<id>` serves them, and one request a second is plenty) and run:

```
src\OsuMapAnalyzer.Analyze\bin\Release\net10.0\map-analyze.exe --build-reference <output folder> --pools src\OsuMapAnalyzer.Engine\Reference\tournament-pools.tsv --pool-files <folder> --library 2500
```

`--library` adds a random sample of the local osu!lazer library, which is why a table built elsewhere will not be identical to the one shipped here. `map-analyze --help` describes the other options.
