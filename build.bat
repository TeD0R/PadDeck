@echo off
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /warn:4 /out:"%~dp0PadDeck.exe" /r:System.Windows.Forms.dll "%~dp0PadDeck.cs" "%~dp0Keymap.cs" "%~dp0Mapper.cs" "%~dp0Devices.cs" "%~dp0SelfTest.cs"
