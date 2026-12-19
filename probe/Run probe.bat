@echo off
tasklist /fi "imagename eq PadDeck.exe" | find /i "PadDeck.exe" >nul
if not errorlevel 1 (
  echo Close the PadDeck window first, or your button presses will play decks in Traktor.
  pause
  exit /b 1
)
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:"%~dp0PadProbe.exe" /r:System.Windows.Forms.dll "%~dp0PadProbe.cs"
if errorlevel 1 ( pause & exit /b 1 )
"%~dp0PadProbe.exe"
