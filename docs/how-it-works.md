# How it works

What the [README](../README.md) leaves out: how a map is measured, what it is compared with, and what the two programs do on your computer.

## Measuring

The beatmap is read the way the game reads it: object positions with stacking applied, slider paths and lengths, timing, and in the overlay the effect of the selected mods. The sixteen indicators are computed from those positions and times in physical units (seconds, circle diameters, degrees).

## Comparing

A raw value means little on its own, so each one is placed against 10,485 reference maps: 8,166 tournament mappool picks (5,996 beatmaps, each measured with the mod of the slot it was picked for) and 2,319 beatmaps sampled from a local osu!lazer library. The star rating is used for two things only: to find the reference maps of similar rating (the 0 to 100 number and the dashed outline), and to give every star level the same say in the level scale. The measured values of the reference maps ship with the program as a table of about 1 MB. The beatmaps themselves are not part of it.

## Where it is less reliable

**Easy maps.** The analysis is made for maps of about 4 stars and up and is less accurate below that. Several indicators look at quick notes, which easy maps hardly have: a 2-star reference map has, on average, about half of the sixteen at zero. And only 739 of the reference maps are rated under 4 stars, so there is little to compare an easy map with.

**Maps that break the rules.** The measurements take the objects one after another, each placed and timed the ordinary way. Maps built otherwise are not analysed properly: 2B maps, where objects overlap in time, and Aspire-style maps with invisible sliders and similar tricks.

## Choosing the indicators

The set was chosen against two independent sources: the tags players vote onto beatmaps (does an indicator pick out the maps people call "tech", "slider tech", "finger control", "overlaps"?) and leaderboards (do maps with more of it have fewer full combos than other maps of the same star rating?). It was then checked against what mappoolers say their maps test.

## The extension and the website

The extension works on its own: it fetches the difficulty's `.osu` file from the osu! website and analyses it in the browser. That is the one request it makes (`https://osu.ppy.sh/osu/<id>`), sent without your cookies and at most once every half second. Nothing is collected, and nothing is sent anywhere else ([PRIVACY.md](../PRIVACY.md)).

## The overlay and the game

The overlay runs next to the game and shows the panel for the selected difficulty with the selected mods applied:

- **osu!lazer**: on song select, and on the beatmap info overlay that opens from the beatmap listing.
- **osu!stable**: on song select and in a multiplayer room.

In a multiplayer room on osu!stable the panel sits in the gap between the players and the room's settings and is about the room's beatmap, with the room's mods. It stays away while you do not have that beatmap, and on windows narrower than 16:9, where the gap is too small for it.

### What it does to the game

It reads. The panel is a separate, click-through window on top of the game, and the overlay learns what is selected by reading the game's memory from outside: the game's process is opened for reading only, and nothing is written to it or suspended. Stream overlay tools such as [tosu](https://github.com/tosuapp/tosu) get their data the same way.

The overlay talks to the network in one case only: for a beatmap you look at in lazer's beatmap listing and may not have, it fetches the `.osu` file (the chart alone, no audio) from the osu! website, at most one request a second, and keeps the last 50.

### Fullscreen in osu!stable

In exclusive fullscreen Windows shows no other window over the game, so the panel cannot appear as a window. Started with `--in-game fullscreen`, the overlay draws it inside the game's own frame instead, through [asdf-overlay](https://github.com/storycraft/asdf-overlay), the library tosu's in-game overlay uses. This loads that library's DLL into the game's process. It is the one thing here that is not read-only towards the game.

The download's start file passes that option, so this happens by itself while osu!stable is in fullscreen, and only then: windowed or borderless osu!stable and osu!lazer are never touched. Nothing else has to be installed for it; the download has its own Node.js, which runs the helper that talks to the library.

To have the overlay only ever read, open `Start overlay.cmd` in a text editor and take out `--in-game fullscreen`: the panel then stays away while osu!stable is in fullscreen. Started by hand without the option, the program does not do it either.
