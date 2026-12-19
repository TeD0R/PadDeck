# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

PadDeck turns Xbox controllers into deck controllers for Traktor Pro 4, which cannot read gamepads itself.
`README.md` has setup and status, `CONTRIBUTING.md` commands, code map and rules, `CHEATSHEET.md` every control.

## Architecture

```
pad -> Host loop (Windows.cs: XInput + Devices.cs Raw Input  |  portable/Host.cs: SDL3)
    -> Hub/Mapper (Mapper.cs) <- Keymap.cs
    -> MIDI -> virtual port "PadDeck" -> Traktor device "PadDeck" (PadDeck.tsi)
```

- Root `.cs` files are compiled by both builds (except `Windows.cs`, `Devices.cs`) and must stay C# 5.

- `Keymap.cs` is the one table of control -> action. An action is either a key in the `Actions` table (note held
  while the button is held) or an `@name`/special case handled in `Mapper.Run`.
- `Actions` in `Actions.cs` pairs each key with a Traktor command ID. Both the MIDI sender and `Tsi.Build` come from it.
- Channels 9-12 are decks A-D, 13 is global/browser.
- With one pad, View/Menu pick deck A/B. Once two pads have been connected together, they pick the top/bottom deck
  on each pad's own side.
- There is no single-test runner. To focus, comment out group calls in `SelfTest.Run()`.

## How Traktor behaves

- It ignored a Cue press and release sent in the same instant as Play. Scripted presses (`Mapper.Queue`) are therefore
  spaced 60 ms apart.
- Cue, on a stopped deck away from the cue point, sets a new cue; CUP does not. Hot cue on a stopped deck plays only
  while held.
- Nothing comes back from Traktor, so PadDeck never knows if a deck is playing. Where the result must be certain,
  use a Direct command, not a toggle.
- "Loop Active On" (202) only lights the loop button and makes no loop. "Loop Set" (2192) makes one at the deck's size.
- Sync and Phase Sync (124) line up beats, not bars, so a deck can land a whole beat out.

## Be careful with

- A running PadDeck window and Traktor belong to whoever is at the machine: don't stop them.
- `tools\traktor.ps1` drives a live Traktor. Use it only when decks are stopped, and put things back.
