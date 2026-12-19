@echo off
if not exist "%~dp0PadDeck.exe" call "%~dp0build.bat"
"%~dp0PadDeck.exe" %*
pause
