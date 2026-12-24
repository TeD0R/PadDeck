# Build, self-test, install, regenerate the mapping and docs.
# Safe while PadDeck is running: the old exe is renamed, not overwritten.
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)

& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /warn:4 /out:PadDeck.new.exe /r:System.Windows.Forms.dll Actions.cs Tsi.cs PadId.cs Program.cs WinMidi.cs Windows.cs Keymap.cs Mapper.cs Devices.cs SelfTest.cs Http.cs WebUi.cs
if ($LASTEXITCODE -ne 0) { exit 1 }
.\PadDeck.new.exe --selftest
if ($LASTEXITCODE -ne 0) { Write-Host 'Self-test failed: PadDeck.exe was not replaced.'; exit 1 }

if (Test-Path PadDeck.old.exe) { Remove-Item PadDeck.old.exe -ErrorAction SilentlyContinue }
if (Test-Path PadDeck.old.exe) { Write-Host 'PadDeck.old.exe is still running: close the older PadDeck window.'; exit 1 }
if (Test-Path PadDeck.exe) { Rename-Item PadDeck.exe PadDeck.old.exe }
Rename-Item PadDeck.new.exe PadDeck.exe

$before = if (Test-Path PadDeck.tsi) { (Get-FileHash PadDeck.tsi).Hash } else { '' }
foreach ($a in @(@('--make-tsi', 'PadDeck.tsi'), @('--cheatsheet', 'CHEATSHEET.md'), @('--checklist', 'TEST-CHECKLIST.md'))) {
    # The exe is a console program, so wait for each run to finish before reading its output file.
    Start-Process -FilePath .\PadDeck.exe -ArgumentList $a -Wait -NoNewWindow
}
if ((Get-FileHash PadDeck.tsi).Hash -ne $before) { Write-Host 'MAPPING CHANGED: PadDeck.tsi must be re-imported in Traktor (delete the old "PadDeck" device first).' }
else { Write-Host 'Mapping unchanged: no re-import needed.' }
if (Get-Process PadDeck -ErrorAction SilentlyContinue) { Write-Host 'PadDeck is running the previous build: restart its window.' }
