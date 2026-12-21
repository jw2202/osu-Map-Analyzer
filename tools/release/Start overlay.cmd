@echo off
rem Starts the overlay. It runs for as long as the window that opens stays open.
rem
rem "--in-game fullscreen" lets it draw the panel inside the game's own frame where no window can be shown
rem over the game, which is osu!stable in fullscreen; for that a library is loaded into the game (see
rem README.txt). Take the option out of the line below to have the overlay only ever read.
"%~dp0app\lazer-overlay.exe" --in-game fullscreen --log "%~dp0overlay.log" %*
if errorlevel 1 pause
