# osu! Map Analyzer

Shows what kind of map a beatmap is: an eight-axis radar next to the map, on the osu! website, in osu!lazer and in osu!stable.

![The radar on a beatmap page of the osu! website](docs/images/website.png)

Star rating says how hard a map is. It does not say what the map asks of you: wide jumps, tight technical aim, fast sliders and long streams can all sit behind the same number. The analyzer measures sixteen things straight from the beatmap's objects (where they are and when they are hit) and shows how much of each the map has. None of it goes through the game's star rating or performance point formulas.

The first four NoMod picks of [one tournament pool](https://docs.google.com/spreadsheets/d/12ed6gpuxjrCrxzSOYjdKhOv46FetyJvrbl0_F3cEZ3A/edit?gid=1515843997#gid=1515843997) (5 Digit World Cup 2026, Finals), all rated around 7 stars:

| NM1<br>[Sumidagawa Karenka \[Hanabi\]](https://osu.ppy.sh/beatmapsets/2038743#osu/4252427)<br>7.13★ | NM2<br>[Etude for the Sinners \[Allegrissimo\]](https://osu.ppy.sh/beatmapsets/2542036#osu/5628556)<br>7.03★ | NM3<br>[Necropolis \[Extra\]](https://osu.ppy.sh/beatmapsets/2057681#osu/4300341)<br>6.78★ | NM4<br>[Lament Rain \[Deluge\]](https://osu.ppy.sh/beatmapsets/2542034#osu/5628553)<br>6.78★ |
|:---:|:---:|:---:|:---:|
| ![Radar reaching out on Spacing](docs/images/example-spacing.png) | ![Radar reaching out on Spacing, Rhythm and Stamina](docs/images/example-stamina.png) | ![Radar reaching out on Narrow, Control and Angles](docs/images/example-narrow.png) | ![Radar reaching out on Sliders and Overlaps](docs/images/example-sliders.png) |
| Spacing | Spacing, Rhythm, Stamina | Narrow, Control, Angles | Sliders, Overlaps |

Beatmapsets by POP ART TOWN, shoyeu, dkblaze and Luval.

## Installing

### On the osu! website

Install the extension from the [Chrome Web Store](https://chromewebstore.google.com/detail/osu-map-analyzer/pdgblfcaefjcbljlknpgemdipfddcgio) and open a beatmap page, for example <https://osu.ppy.sh/beatmapsets/2057681#osu/4300341>. The panel shows for osu! standard difficulties.

Microsoft Edge can install it from the same page, once it has been allowed to take extensions from other stores (it asks). Firefox is not supported yet.

The extension talks to osu.ppy.sh only: it downloads the `.osu` file of the difficulty you are looking at, without your cookies, and analyses it in the browser. Nothing is collected ([PRIVACY.md](PRIVACY.md)).

### In the game (Windows)

1. Download `osu-map-analyzer-overlay-<version>-win-x64.zip` from the [latest release](https://github.com/jw2202/osu-Map-Analyzer/releases/latest) and unpack it anywhere.
2. Double-click **Start overlay.cmd**. A window with the overlay's messages opens, and the overlay runs for as long as that window stays open.
3. Start the game, before or after. The panel appears once you are on song select.

Nothing has to be installed, and deleting the folder removes it. The first time, Windows may stop it with "Windows protected your PC", because the program is not signed: choose **More info**, then **Run anyway**.

The overlay is for 64-bit Windows; other operating systems are not supported. It has only been tested on Windows 11. If something does not work on another version of Windows, please [open an issue](https://github.com/jw2202/osu-Map-Analyzer/issues).

| osu!lazer | osu!stable |
|:---:|:---:|
| ![The panel unfolded on song select in osu!lazer](docs/images/overlay-lazer.webp) | ![The panel unfolded on song select in osu!stable](docs/images/overlay-stable.webp) |

Both with the pointer on the panel, which unfolds it. Beatmapsets by aspen and \[Karcher\].

The panel is about the selected difficulty with the selected mods. In osu!lazer it shows on song select and on the beatmap info overlay of the beatmap listing; in osu!stable on song select and in a multiplayer room.

The overlay reads the game's memory from outside and changes nothing in the game, with one exception. osu!stable in fullscreen lets no other window on the screen, so there the panel is drawn inside the game's own frame, and for that a library is loaded into the game ([asdf-overlay](https://github.com/storycraft/asdf-overlay), the one tosu's in-game overlay uses). To have the overlay only ever read, take `--in-game fullscreen` out of `Start overlay.cmd`; the panel then stays away while osu!stable is in fullscreen. [More on what the overlay does](docs/how-it-works.md#the-overlay-and-the-game).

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

### Where it is less reliable

- **Easy maps.** The analysis is made for maps of about 4 stars and up and is less accurate below that. Several measurements look at quick notes, which easy maps hardly have, and few of the reference maps are that easy.
- **Maps that break the rules.** 2B maps, where objects overlap in time, and Aspire-style maps with invisible sliders and similar tricks are not analysed properly.

## More

- [How it works](docs/how-it-works.md): how a map is measured and what it is compared with, and what the overlay does to the game
- [Development](docs/development.md): building it, the two engines, the reference data

## Licence

[MIT](LICENSE). The project builds on [osu!](https://github.com/ppy/osu) and osu!framework, reads osu!stable with the signatures [tosu](https://github.com/tosuapp/tosu) maintains, and draws inside the game with [asdf-overlay](https://github.com/storycraft/asdf-overlay); [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) has the full list and the licence texts.

This is a fan project. It is not affiliated with or endorsed by ppy Pty Ltd; "osu!" is a trademark of ppy Pty Ltd. Tools that read the game's memory are widespread, but there is no official statement that covers this one, so use it at your own risk. Where a tool like this could count as an advantage over other players, in a tournament match for example, ask the people running the event first.
