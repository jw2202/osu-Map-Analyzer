# Privacy

osu! Map Analyzer collects no personal data. There is no account, no analytics and no server of its own; nothing is sent to the developer or to any third party.

## Browser extension

- It runs on osu.ppy.sh only.
- To analyse the difficulty you are looking at, it downloads that difficulty's `.osu` file from the osu! website (`https://osu.ppy.sh/osu/<beatmap id>`). The request is sent without your cookies and names nothing but the beatmap. The analysis happens in your browser.
- It stores nothing. Results are kept in memory while the browser runs, so that the same difficulty is not downloaded twice.

## Overlay for Windows

- It reads the state of the running game (which beatmap and which mods are selected, and in a multiplayer room of osu!stable which beatmap the room is set to) from the game's memory on your computer. That information stays on your computer.
- For a beatmap you look at in osu!lazer's beatmap listing, it downloads the `.osu` file from the osu! website in the same way and keeps the last 50 in `%LOCALAPPDATA%\osu! Map Analyzer\beatmaps`.
- With `--log <file>` it writes what it does to that file on your computer. The start file in the download does so, into `overlay.log` in its own folder.

Questions can be raised as an issue at <https://github.com/jw2202/osu-Map-Analyzer/issues>.
