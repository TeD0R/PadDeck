# Contributing to PadDeck

Help is welcome, especially from people with hardware or software the authors don't have.

## Good first things

- Run through `TEST-CHECKLIST.md` with your pads and Traktor, and report what works and what doesn't.
- Try two pads at once (sides, swapping, sleep and wake).
- Check master tempo (how many BPM one tap of LT / RT is), Flux, tempo master, keylock, loop size, and beat jump (it follows the loop size) in Traktor.
- Write a [Mixxx](https://mixxx.org) mapping. Mixxx runs on Linux, where Traktor does not.
- Try the macOS or Linux build with your pad and report what `--list-pads` and `--dry-run` show.

## Reporting a problem

Please say: operating system, DJ software and version, pad model, Bluetooth or USB, which control you pressed
(and for how long), what you expected and what happened. `PadDeck.exe --dry-run` prints what each button sends.

## Working on the code

There are two builds from the same core:

- **Windows:** `build.bat`, with the .NET Framework `csc` that ships with Windows. It uses XInput and Raw Input.
- **macOS and Linux:** `portable/PadDeck.csproj` (.NET 10), with SDL3. Start it with `./run.sh`. It also builds on Windows.

Files in the root are compiled by both (except `Windows.cs` and `Devices.cs`), so keep them
**C# 5**: no `$""`, `?.`, expression bodies or `out var`. CI builds and tests both.

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1   # build, self-test, regenerate the .tsi and docs
.\PadDeck.exe --selftest
.\PadDeck.exe --dry-run --seconds 30                       # real pad, prints what each button sends
```

| File | What |
|---|---|
| `Keymap.cs` | which button does what |
| `Actions.cs` | the Traktor command table |
| `Tsi.cs` | mapping generator |
| `Mapper.cs` | pad behaviour: sides, decks, browser, safety (no system calls) |
| `Program.cs`, `PadId.cs` | command line and small shared pieces |
| `Windows.cs`, `Devices.cs`, `WinMidi.cs` | Windows: main loop, pad identity and Share, MIDI output |
| `portable/Host.cs`, `portable/Midi.cs` | macOS and Linux: SDL3 main loop, virtual MIDI ports |
| `WebUi.cs`, `Http.cs`, `ui/index.html` | the web UI: command queue, state, remap storage; a small loopback HTTP server; the page |
| `SelfTest.cs` | `--selftest`, fake pads and a fake MIDI output |

## Rules the code relies on

- **Web UI threads:** the HTTP threads never touch `Hub` or `Mapper`. They queue a command that `WebUi.Tick` runs on the
  host thread, and read text it published. Virtual pads are real `Mapper`s, so the note-off rule covers them too.
- Remapping (`Keymap.Rebind`) only swaps digital buttons inside a context. LB stays shift. Generated files use the
  defaults: `keymap.txt` is read only by `Host.Run`.
- A new file in the root must be added to `build.bat`, `tools\build.ps1` and `portable/PadDeck.csproj`.

- Every note-on gets a note-off on the same channel, before any deck change, browser enter or exit
  (on the pad that asked; the other pad's held notes end when it lets go),
  side swap, disconnect or quit. No note is sent on twice. The random test checks this.
- Every action in the table must be reachable from a pad.
- **Note numbers follow declaration order** in `Actions` (deck and global counted separately), so add new
  actions at the end. A new or changed Traktor command means users must re-import the `.tsi`.
- `CHEATSHEET.md`, `TEST-CHECKLIST.md` and `PadDeck.tsi` are generated. Edit the source and rebuild.
- The self-test proves what is sent, not what Traktor does. Say in your pull request what you tried in Traktor.
