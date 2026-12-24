@echo off
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /warn:4 /out:"%~dp0PadDeck.exe" /r:System.Windows.Forms.dll "%~dp0Actions.cs" "%~dp0Tsi.cs" "%~dp0PadId.cs" "%~dp0Program.cs" "%~dp0WinMidi.cs" "%~dp0Windows.cs" "%~dp0Keymap.cs" "%~dp0Mapper.cs" "%~dp0Devices.cs" "%~dp0SelfTest.cs" "%~dp0Http.cs" "%~dp0WebUi.cs"
