# osu! Map Analyzer

Shows what kind of map a beatmap is: an eight-axis radar next to the map, on the osu! website, in osu!lazer and in osu!stable.

![The radar on a beatmap page of the osu! website](docs/images/website.png)

Star rating says how hard a map is. It does not say what the map asks of you: wide jumps, tight technical aim, fast sliders and long streams can all sit behind the same number. The analyzer measures sixteen things straight from the beatmap's objects (where they are and when they are hit) and shows how much of each the map has. None of it goes through the game's star rating or performance point formulas.

The first four NoMod picks of one tournament pool (5 Digit World Cup 2026, Finals), all rated around 7 stars:

| NM1<br>Sumidagawa Karenka [Hanabi]<br>7.13★ | NM2<br>Etude for the Sinners [Allegrissimo]<br>7.03★ | NM3<br>Necropolis [Extra]<br>6.78★ | NM4<br>Lament Rain [Deluge]<br>6.78★ |
|:---:|:---:|:---:|:---:|
| ![Radar reaching out on Spacing](docs/images/example-spacing.png) | ![Radar reaching out on Spacing, Rhythm and Stamina](docs/images/example-stamina.png) | ![Radar reaching out on Narrow, Control and Angles](docs/images/example-narrow.png) | ![Radar reaching out on Sliders and Overlaps](docs/images/example-sliders.png) |
| Spacing | Spacing, Rhythm, Stamina | Narrow, Control, Angles | Sliders, Overlaps |

Beatmapsets by POP ART TOWN, shoyeu, dkblaze and Luval.

## Reading the panel

Only the radar shows at first. Under the pointer it unfolds into the whole breakdown.

![The panel unfolded on a beatmap page](docs/images/website-open.png)

### The radar

Each axis is one thing players say about a map. How far the shape reaches on an axis is the map's level there: where it stands among all reference maps, easy and hard alike, so a harder map draws a bigger shape than an easier one. The dashed outline is a typical map of the same star rating. Where the shape reaches beyond it, the map has more of that than its star rating suggests.

| Axis | What it shows |
|---|---|
| Narrow | Short, quick jumps that turn |
| Angles | Turning angles that are unusual for their tempo and spacing |
| Control | Aim control: within one steady rhythm, the spacing or the angle keeps changing |
| Sliders | Fast sliders |
| Overlaps | Objects waiting on the spot of the object being hit |
| Rhythm | Changes of rhythm between quick notes |
| Stamina | A long run of quick notes, or simply a great many objects |
| Spacing | Fast cursor travel (wide jumps), or streams with spaced-out notes |

Control, Stamina and Spacing each stand for two measurements and show whichever of the two the map has more of.

### The breakdown

Sixteen measurements in four groups. Each row has:

- the measured value in physical units (D is one circle diameter);
- a bar: the level among all reference maps, on the same scale as the radar;
- a tick on the bar: where maps of this star rating usually are;
- a number from 0 to 100: the share of maps of similar star rating that have less of it. Around 50 is what the star rating would lead you to expect, and rows at 90 or above are emphasised.

| Group | Indicator | What is measured |
|---|---|---|
| Aim | Narrow fast jumps | Share of objects reached by a short, quick movement that turns: 0.5 to 2 circle diameters, within 130 ms, turning by at least 60° |
| | Unusual angles | Share of turns whose angle is uncommon for that tempo and spacing among the reference maps |
| | Spacing changes | How much the spacing varies within stretches of one steady rhythm |
| | Angle changes | Share of turns in a steady rhythm whose angle differs from the previous turn's by more than 45° |
| | Cursor speed | Distance the cursor travels per second in the busiest part of the map |
| | Spaced streams | Share of objects that are stream notes at least 0.8 circle diameters from the note before, reached without a sharp turn |
| Tapping · stamina | Rhythm changes | Changes of rhythm per second between quick notes, in the busiest part of the map |
| | Longest run | Length of the longest run of objects hit at one constant fast rate |
| | Tap rate | Hits per second in the busiest part of the map |
| | Objects | Number of objects to hit |
| Sliders | Slider speed | Speed of the map's faster sliders (90th percentile) |
| | Slider travel | Distance travelled along sliders at least three circle diameters long, per second of the map |
| | Speed changes | Share of sliders whose speed differs from the previous slider's by more than a quarter |
| | Kick sliders | Share of objects that are sliders shorter than one circle diameter |
| Reading | Overlaps | Share of objects that, while they are the next target, already have a later object waiting on the same spot |
| | On screen | Average number of separate things on screen when an object is hit |

Cursor speed and tap rate are the two things star rating mainly rewards. They are listed so that the rest can be read against them.

## On the osu! website (browser extension)

The extension shows the panel on beatmap pages of osu.ppy.sh, for osu! standard difficulties. It works on its own: it fetches the difficulty's `.osu` file from the osu! website and analyses it in the browser.

It will be available on the Chrome Web Store once it has passed the store's review. Until then, install it by hand in Chrome or Edge:

1. Download `osu-map-analyzer-extension-<version>.zip` from the [latest release](https://github.com/jw2202/osu-Map-Analyzer/releases/latest) and unpack it. The `extension` folder of this repository is the same thing.
2. Open `chrome://extensions` (`edge://extensions` in Edge) and turn on **Developer mode**.
3. Choose **Load unpacked** and pick the unpacked folder.
4. Open a beatmap page, for example <https://osu.ppy.sh/beatmapsets/2057681#osu/4300341>.

To update, replace the folder with the new version and press the reload button on the extension's card.

What it accesses: osu.ppy.sh only. The one request it makes is for the `.osu` file of the difficulty you are looking at (`https://osu.ppy.sh/osu/<id>`), sent without your cookies and at most once every half second. Nothing is collected, and nothing is sent anywhere else ([PRIVACY.md](PRIVACY.md)).

Tested with Chrome 159 and Edge 159. Firefox is not supported yet.

## In the game (overlay for Windows)

`lazer-overlay` runs next to the game and shows the same panel over song select, for the selected difficulty with the selected mods applied:

- **osu!lazer**: on song select, and on the beatmap info overlay that opens from the beatmap listing.
- **osu!stable**: on song select and in a multiplayer room, while the game runs windowed or borderless. For fullscreen see [below](#fullscreen-in-osustable).

| osu!lazer | osu!stable |
|:---:|:---:|
| ![The panel unfolded on song select in osu!lazer](docs/images/overlay-lazer.webp) | ![The panel unfolded on song select in osu!stable](docs/images/overlay-stable.webp) |

Both with the pointer on the panel, which unfolds it. Beatmapsets by aspen and \[Karcher\].

In a multiplayer room on osu!stable the panel sits in the gap between the players and the room's settings and is about the room's beatmap, with the room's mods. It stays away while you do not have that beatmap, and on windows narrower than 16:9, where the gap is too small for it.

### Getting it

Download `osu-map-analyzer-overlay-<version>-win-x64.zip` from the [latest release](https://github.com/jw2202/osu-Map-Analyzer/releases/latest), unpack it anywhere and double-click **Start overlay.cmd**. Nothing has to be installed: the download carries what it needs, and it runs on 64-bit Windows 10 and 11. To remove it, delete the folder.

A window with the overlay's messages opens, and the overlay runs for as long as that window stays open. Start it before or after the game: it waits for the game, and the panel appears once you are on song select. The first time, Windows may stop it with "Windows protected your PC", because the program is not signed: choose **More info**, then **Run anyway**.

The start file runs `app\lazer-overlay.exe --in-game fullscreen --log overlay.log`. The program can also be started by hand, with these options:

| Option | What it does |
|---|---|
| `--log <file>` | Also writes what the overlay does to a file |
| `--in-game fullscreen` | Draws inside the game's own frame where no window can be shown (see below) |
| `--in-game always` | Draws inside the game's own frame everywhere |
| `--always-show` | Shows the panel even while the game is not the foreground window |
| `--seconds N` | Exits after N seconds |

### What it does to the game

It reads. The panel is a separate, click-through window on top of the game, and the overlay learns what is selected by reading the game's memory from outside: the game's process is opened for reading only, and nothing is written to it or suspended. Stream overlay tools such as [tosu](https://github.com/tosuapp/tosu) get their data the same way.

There is one exception, for osu!stable in fullscreen only: there the panel is drawn inside the game's own frame, for which a library is loaded into the game. [Below](#fullscreen-in-osustable) is what that means and how to turn it off.

The overlay talks to the network in one case only: for a beatmap you look at in lazer's beatmap listing and may not have, it fetches the `.osu` file (the chart alone, no audio) from the osu! website, at most one request a second, and keeps the last 50.

### Fullscreen in osu!stable

In exclusive fullscreen Windows shows no other window over the game, so the panel cannot appear as a window. With `--in-game fullscreen` the overlay draws it inside the game's own frame instead, through [asdf-overlay](https://github.com/storycraft/asdf-overlay), the library tosu's in-game overlay uses. This loads that library's DLL into the game's process. It is the one thing here that is not read-only towards the game.

The download's start file passes that option, so this happens by itself while osu!stable is in fullscreen, and only then: windowed or borderless osu!stable and osu!lazer are never touched. Nothing else has to be installed for it; the download has its own Node.js, which runs the helper that talks to the library. To have the overlay only ever read, open `Start overlay.cmd` in a text editor and take out `--in-game fullscreen`: the panel then stays away while osu!stable is in fullscreen. Started by hand without the option, the program does not do it either.

`--in-game always` has only been tried on osu!stable.

## How it works

**Measuring.** The beatmap is read the way the game reads it: object positions with stacking applied, slider paths and lengths, timing, and in the overlay the effect of the selected mods. The sixteen indicators are computed from those positions and times in physical units (seconds, circle diameters, degrees).

**Comparing.** A raw value means little on its own, so each one is placed against 10,485 reference maps: 8,166 tournament mappool picks (5,996 beatmaps, each measured with the mod of the slot it was picked for) and 2,319 beatmaps sampled from a local osu!lazer library. The star rating is used for two things only: to find the reference maps of similar rating (the 0 to 100 number and the dashed outline), and to give every star level the same say in the level scale. The measured values of the reference maps ship with the program as a table of about 1 MB. The beatmaps themselves are not part of it.

**Easy maps.** The analysis is made for maps of about 4 stars and up and is less accurate below that. Several indicators look at quick notes, which easy maps hardly have: a 2-star reference map has, on average, about half of the sixteen at zero. And only 739 of the reference maps are rated under 4 stars, so there is little to compare an easy map with.

**Maps that break the rules.** The measurements take the objects one after another, each placed and timed the ordinary way. Maps built otherwise are not analysed properly: 2B maps, where objects overlap in time, and Aspire-style maps with invisible sliders and similar tricks.

**Choosing the indicators.** The set was chosen against two independent sources: the tags players vote onto beatmaps (does an indicator pick out the maps people call "tech", "slider tech", "finger control", "overlaps"?) and leaderboards (do maps with more of it have fewer full combos than other maps of the same star rating?). It was then checked against what mappoolers say their maps test.

## Development

| Folder | What it is |
|---|---|
| `src/OsuMapAnalyzer.Engine` | The analysis in C#: measurements, reference data, comparison. Reads beatmaps with lazer's own osu! ruleset library |
| `src/OsuMapAnalyzer.Memory` | Reads the state of a running osu!lazer or osu!stable |
| `src/OsuMapAnalyzer.Overlay` | The overlay (`lazer-overlay`) |
| `src/OsuMapAnalyzer.Analyze` | `map-analyze`: the analysis from the command line, and the tool that builds the reference data |
| `src/OsuMapAnalyzer.Probe` | `lazer-probe`: prints what the memory readers see, for finding out what a game update changed |
| `extension` | The browser extension, with the same analysis in JavaScript (`extension/engine`) |

Build everything, and analyse a file from the command line:

```
dotnet build -c Release
src\OsuMapAnalyzer.Analyze\bin\Release\net10.0\map-analyze.exe path\to\map.osu --mods DoubleTime
```

The build reports NuGet security advisories (NU1902, NU1903) for AutoMapper and SixLabors.ImageSharp. Both come in with the osu! libraries; this project does not choose their versions.

### Building the overlay

`dotnet publish src/OsuMapAnalyzer.Overlay -c Release -o artifacts/overlay` builds the overlay for use on the machine it was built on. Drawing inside the game (`--in-game`) also needs [Node.js](https://nodejs.org) on the PATH and the asdf-overlay library, fetched once with `npm ci` in `src/OsuMapAnalyzer.Overlay/ingame`.

### Packing a release

`node tools/pack-overlay.mjs` writes the download (`artifacts/release/osu-map-analyzer-overlay-<version>-win-x64.zip`): the overlay with its own .NET runtime and Node.js, without the parts of osu! it never loads, and with a list of the packages in it and their licences. Before writing the file it runs the packed overlay once to see that it still analyses and draws.

The version is the `<Version>` in `Directory.Build.props`; `extension/manifest.json` has to carry the same one. Pushing the tag `v<version>` has `.github/workflows/release.yml` build both downloads and publish them as a release.

### Two engines, one set of numbers

The extension cannot run C#, so `extension/engine` is a second implementation. It follows lazer's code step by step for decoding beatmaps, slider paths and stacking, down to single-precision arithmetic, and has to give the same numbers as the C# engine. On 8,396 test maps (file format versions 3 to 128) all sixteen values are bit-identical and every text shown is the same.

A change to an indicator, to the comparison or to the reference data goes into both engines. To check that they still agree, on any list of `.osu` files (one path per line):

```
src\OsuMapAnalyzer.Analyze\bin\Release\net10.0\map-analyze.exe --exact list.txt > exact.jsonl
node extension/tests/compare.mjs exact.jsonl
```

### Packing the extension

`node tools/pack-extension.mjs` writes the ZIP file an extension store takes (`artifacts/extension/osu-map-analyzer-<version>.zip`): what the extension runs and the licence texts, nothing else.

### Reference data

`src/OsuMapAnalyzer.Engine/Reference` holds `reference-maps.tsv` and `angle-frequency.tsv`, which are embedded in the C# engine, and `tournament-pools.tsv`, the list of mappool picks they were measured from (tournament, round, slot, beatmap id). `extension/reference` holds copies of the first two, and the comparison script refuses to run when they differ.

To build the two tables again after changing an indicator, put the pool beatmaps into one folder as `<beatmap id>.osu` (they are not in this repository; `https://osu.ppy.sh/osu/<id>` serves them, and one request a second is plenty) and run:

```
src\OsuMapAnalyzer.Analyze\bin\Release\net10.0\map-analyze.exe --build-reference <output folder> --pools src\OsuMapAnalyzer.Engine\Reference\tournament-pools.tsv --pool-files <folder> --library 2500
```

`--library` adds a random sample of the local osu!lazer library, which is why a table built elsewhere will not be identical to the one shipped here. `map-analyze --help` describes the other options.

## Credits

- [osu!](https://github.com/ppy/osu) and [osu!framework](https://github.com/ppy/osu-framework) by ppy and contributors (MIT). The C# engine reads beatmaps with lazer's own ruleset library, and the extension's engine follows lazer's code.
- [tosu](https://github.com/tosuapp/tosu) (LGPL-3.0). The signatures and offsets used to read osu!stable are the ones tosu maintains.
- [asdf-overlay](https://github.com/storycraft/asdf-overlay) (MIT or Apache-2.0), for drawing inside the game.
- [ClrMD](https://github.com/microsoft/clrmd) (MIT), for reading osu!lazer's objects.
- Tournament mappools: the [osu! wiki](https://osu.ppy.sh/wiki/en/Tournaments), [osu!Collector](https://osucollector.com) and the mappool spreadsheets tournament organisers publish.

[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) has the details and the licence texts.

## Licence

[MIT](LICENSE).

This is a fan project. It is not affiliated with or endorsed by ppy Pty Ltd; "osu!" is a trademark of ppy Pty Ltd. Tools that read the game's memory are widespread, but there is no official statement that covers this one, so use it at your own risk. Where a tool like this could count as an advantage over other players, in a tournament match for example, ask the people running the event first.
