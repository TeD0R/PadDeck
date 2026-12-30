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
- With one pad, View/Menu pick deck A/B. While two pads are connected, they pick the top/bottom deck
  on each pad's own side, for both pads at once (A and B, or C and D). If one disconnects, the other goes back to one-pad behaviour.
- Browser mode and its folder/track focus belong to the `Hub`: both pads are always in the same mode.
- `WebUi.cs` / `Http.cs` / `ui/index.html` are the web UI (localhost:8765). HTTP threads only queue commands and read
  published text; `WebUi.Tick` (called once per host loop) runs them. Remaps live in `Keymap` (`Rebind`, `Overrides`)
  and `keymap.txt`; `Tsi.Build` does not use `Keymap`, so a remap never needs a `.tsi` re-import.
- There is no single-test runner. To focus, comment out group calls in `SelfTest.Run()`.

## How Traktor behaves

- It ignored a Cue press and release sent in the same instant as Play. Scripted presses (`Mapper.Queue`) are therefore
  spaced 60 ms apart.
- Cue, on a stopped deck away from the cue point, sets a new cue; CUP does not. Hot cue on a stopped deck plays only
  while held.
- Nothing comes back from Traktor, so PadDeck never knows if a deck is playing. Where the result must be certain,
  use a Direct command, not a toggle.
- "Loop Active On" (202) only lights the loop button and makes no loop. "Loop Set" (2192) makes one at the deck's size,
  but on a stopped deck leaves it off (seen in 4.5.1). So `@loop` sends Loop Set, then Loop Active On = 1.
- The master clock's tempo (64) and bend (2476/2477) move the decks only while the clock is tempo master. AUTO (60) hands that to a deck,
  so LT/RT first send AUTO off and Master Tempo Selector (69) = -1, the clock.
- Sync and Phase Sync (124) line up beats, not bars, so a deck can land a whole beat out.

## Be careful with

- A running PadDeck window and Traktor belong to whoever is at the machine: don't stop them.
- `tools\traktor.ps1` drives a live Traktor. Use it only when decks are stopped, and put things back.
