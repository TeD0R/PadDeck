# Contributing to PadDeck

Help is welcome, especially from people with hardware or software the authors don't have.

## Good first things

- Run through `TEST-CHECKLIST.md` with your pads and Traktor, and report what works and what doesn't.
- Try two pads at once (sides, swapping, sleep and wake).
- Check FX, Flux, tempo master, keylock, loop size and move, and beat jump sizes in Traktor.
- Write a [Mixxx](https://mixxx.org) mapping. Mixxx runs on Linux, where Traktor does not.
- Make PadDeck run on macOS and Linux.

## Reporting a problem

Please say: operating system, DJ software and version, pad model, Bluetooth or USB, which control you pressed
(and for how long), what you expected and what happened. `PadDeck.exe --dry-run` prints what each button sends.

## Working on the code (Windows)

The compiler is the .NET Framework `csc` that ships with Windows: **C# 5 only** (no `$""`, `?.`,
expression bodies or `out var`).

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1   # build, self-test, regenerate the .tsi and docs
.\PadDeck.exe --selftest
.\PadDeck.exe --dry-run --seconds 30                       # real pad, prints what each button sends
```

| File | What |
|---|---|
| `Keymap.cs` | which button does what |
| `PadDeck.cs` | Traktor command table, mapping generator, program |
| `Mapper.cs` | pad behaviour: sides, decks, browser, safety (no Windows calls) |
| `Devices.cs` | pad identity and Share button |
| `SelfTest.cs` | `PadDeck.exe --selftest`, fake pads and a fake MIDI output |

## Rules the code relies on

- Every note-on gets a note-off on the same channel, before any deck change, browser enter or exit,
  side swap, disconnect or quit. No note is sent on twice. The random test checks this.
- Every action in the table must be reachable from a pad.
- **Note numbers follow declaration order** in `Actions` (deck and global counted separately), so add new
  actions at the end. A new or changed Traktor command means users must re-import the `.tsi`.
- `CHEATSHEET.md`, `TEST-CHECKLIST.md` and `PadDeck.tsi` are generated. Edit the source and rebuild.
- The self-test proves what is sent, not what Traktor does. Say in your pull request what you tried in Traktor.
