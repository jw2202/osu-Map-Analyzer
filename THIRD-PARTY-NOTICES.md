# Third-party notices

osu! Map Analyzer builds on the work listed here. Nothing in this file changes the licence of that work.

## Code this project follows

### osu!, osu!framework and osuTK

The browser extension's engine (`extension/engine`, above all `beatmap.js`) is a JavaScript re-implementation that follows the source code of [osu!](https://github.com/ppy/osu) (version 2026.1204.0) and [osu!framework](https://github.com/ppy/osu-framework) (version 2026.1203.0) for decoding beatmap files, approximating slider paths and stacking objects, with the single-precision vector arithmetic of [osuTK](https://github.com/ppy/osuTK). The C# projects use the same code through the NuGet package `ppy.osu.Game.Rulesets.Osu`.

All three are under the MIT Licence:

> osu!: Copyright (c) 2025 ppy Pty Ltd <contact@ppy.sh>.
>
> osu!framework: Copyright (c) 2024 ppy Pty Ltd <contact@ppy.sh>.
>
> osuTK (the Open Toolkit library): Copyright (c) 2006 - 2014 Stefanos Apostolopoulos <stapostol@gmail.com> for the Open Toolkit library.
>
> Permission is hereby granted, free of charge, to any person obtaining a copy
> of this software and associated documentation files (the "Software"), to deal
> in the Software without restriction, including without limitation the rights
> to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
> copies of the Software, and to permit persons to whom the Software is
> furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in
> all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
> IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
> FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
> LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
> OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
> THE SOFTWARE.

### tosu

`src/OsuMapAnalyzer.Memory/StableReader.cs` finds osu!stable's values with the byte signatures and field offsets that the [tosu](https://github.com/tosuapp/tosu) project (LGPL-3.0) maintains in `packages/tosu/src/memory/stable.ts`. The reader itself was written for this project; no code from tosu is included.

## Packages fetched at build time

These are not part of this repository. `dotnet` and `npm` fetch them when the project is built.

| Package | Licence | Used for |
|---|---|---|
| [`ppy.osu.Game.Rulesets.Osu`](https://www.nuget.org/packages/ppy.osu.Game.Rulesets.Osu) and what it depends on | MIT for osu! itself; each dependency has its own | Reading beatmaps in the C# engine |
| [`Microsoft.Diagnostics.Runtime`](https://github.com/microsoft/clrmd) (ClrMD) | MIT, Copyright (c) .NET Foundation and Contributors | Reading osu!lazer's objects |
| [`@asdf-overlay/core`](https://github.com/storycraft/asdf-overlay) | MIT or Apache-2.0, Copyright (c) storycraft | Drawing inside the game (`--in-game`); its DLL is what gets loaded into the game |

A published build of the overlay contains these packages, and whoever passes a build on has to pass their licences on with it. A plain `dotnet publish` brings along everything osu! depends on, including [osu-resources](https://github.com/ppy/osu-resources) (`osu.Game.Resources.dll`), which is under CC BY-NC 4.0: no commercial use.

The download made by `tools/pack-overlay.mjs` is put together differently. It leaves out osu-resources and the native libraries the overlay never loads (FFmpeg, BASS, SDL, Realm, SQLite and a few more). It adds the [.NET runtime](https://github.com/dotnet/runtime) (MIT) and [Node.js](https://nodejs.org) (MIT, with the licences of what Node.js itself contains), so that nothing has to be installed to run it. And it lists every package it contains, with its licence, in `app/licences`.

## Data

### Tournament mappools

`src/OsuMapAnalyzer.Engine/Reference/tournament-pools.tsv` lists which beatmap was picked in which round and slot of which tournament. It was compiled from:

- the tournament pages of the [osu! wiki](https://github.com/ppy/osu-wiki) (CC BY-NC 4.0);
- the pools uploaded to [osu!Collector](https://osucollector.com);
- the mappool spreadsheets tournament organisers publish, and the community's "Badged tournaments mappools database" sheets linked from [awesome-osu-tournaments](https://github.com/MiraiSubject/awesome-osu-tournaments).

The list states facts only: beatmap ids and where they were picked. To the extent that the parts taken from the osu! wiki are protected, they are used under the wiki's licence, CC BY-NC 4.0, and this project's own licence does not apply to them.

### Reference tables

`reference-maps.tsv` and `angle-frequency.tsv` (in `src/OsuMapAnalyzer.Engine/Reference` and `extension/reference`) hold this project's own measurements of those beatmaps and of beatmaps from a local library: a star rating and the indicator values per map. They contain no beatmap ids and nothing of the beatmaps themselves.

### Pictures

The pictures in `docs/images` show pages of the osu! website, song select in osu!lazer and osu!stable, and the panel for a few beatmaps. The website, the game, the beatmaps, their artwork and their names belong to their respective owners.
