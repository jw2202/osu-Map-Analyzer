osu! Map Analyzer {version}
Overlay for osu!lazer and osu!stable (Windows, 64-bit)
https://github.com/jw2202/osu-Map-Analyzer


STARTING IT

  Double-click "Start overlay.cmd". A window with the overlay's messages opens, and the overlay runs for
  as long as that window stays open. Start the game before or after it: the panel appears once you are
  on song select. Only the radar shows at first; under the pointer it unfolds.

  The first time, Windows may stop it with "Windows protected your PC", because the program is not
  signed. Choose "More info", then "Run anyway".

  Nothing else has to be installed.


WHAT IT DOES TO THE GAME

  It reads: the panel is a window of its own on top of the game, and the overlay learns what is selected
  by reading the game's memory from outside. The game's process is opened for reading only.

  There is one exception, osu!stable in fullscreen. There the game lets no other window on the screen,
  so the overlay draws the panel inside the game's own frame instead, through the asdf-overlay library
  (the one tosu's in-game overlay uses). That loads the library's DLL into the game's process. It
  happens only while osu!stable is in fullscreen: windowed or borderless osu!stable and osu!lazer are
  never touched.

  If you would rather have the overlay only ever read, open "Start overlay.cmd" in a text editor and
  take out "--in-game fullscreen". The panel then stays away while osu!stable is in fullscreen.


STOPPING AND REMOVING IT

  Close the overlay's window. Nothing was installed: to remove the overlay, delete this folder.


IF SOMETHING IS WRONG

  overlay.log in this folder holds what the overlay reported the last time it ran. Problems can be
  raised at https://github.com/jw2202/osu-Map-Analyzer/issues

  The overlay is for 64-bit Windows and has only been tested on Windows 11. If it does not work on
  another version of Windows, an issue there is welcome.


LICENCES

  The overlay is under the MIT Licence (LICENSE). What it builds on is listed in THIRD-PARTY-NOTICES.md.
  app\ingame\node.exe is Node.js, which runs the helper for drawing inside the game; its licence is
  app\ingame\NODE-LICENSE.txt.
