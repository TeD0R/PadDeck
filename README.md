# PadDeck

Use Xbox controllers as DJ decks in Traktor Pro 4.

`Xbox pads -> PadDeck -> virtual MIDI port "PadDeck" -> Traktor`

Traktor cannot read gamepads itself. PadDeck reads them and sends MIDI, and ships the matching Traktor mapping
(`PadDeck.tsi`, generated from the same table that sends the notes).

- **One pad:** View = deck A, Menu = deck B (LB + View / Menu = C / D).
- **Two pads:** left pad = decks A / C, right pad = decks B / D.
- Play, cue, sync, loops, beat jumps, hot cues, FX on the triggers and a browser mode. All controls:
  **[CHEATSHEET.md](CHEATSHEET.md)**.

## Status

| System | State |
|---|---|
| Windows | Working with a real pad and Traktor |
| macOS | **Experimental:** MIDI port tested automatically on Intel and Apple Silicon; not yet tried with a pad or Traktor |
| Linux | **Experimental:** MIDI port tested automatically; not yet tried with a pad. Traktor does not run on Linux, and there is no [Mixxx](https://mixxx.org) mapping yet ([issue](https://github.com/TeD0R/PadDeck/issues/1)) |

What has been tried, on Windows:

| Tried with a real pad and Traktor | Not yet tried |
|---|---|
| One Xbox Series pad over Bluetooth | A second pad, side swapping, sleep and wake, USB |
| Browser mode, scrolling, load | Folder tree, preview |
| Play, cue, CUP, hot cues, looping with Y, sync on by default and X to snap | FX, Flux, tempo master, keylock, loop size and move, beat jump sizes, the one-beat stick flick |

The right-hand column passes the self-test, which proves what is sent, not what Traktor does with it.
Reports either way are very welcome.

## Setup (Windows)

You need Windows 10 or 11, Traktor Pro 4, [loopMIDI](https://www.tobias-erichsen.de/software/loopmidi.html)
and an Xbox pad. Building needs nothing extra: it uses the C# compiler that ships with Windows.

1. In loopMIDI, add a port named **PadDeck**.
2. Clone this repository and run `build.bat`.
3. In Traktor: Preferences > Controller Manager > **Add... > Import TSI** > `PadDeck.tsi`.
   In-Port **PadDeck**, Out-Port **None**.
4. Pair the pad. For the Share button, run `probe\Run probe.bat` once.
5. Run **Start PadDeck.bat**, then press the Xbox button on each pad to give it a side
   (left = 1 long buzz, right = 2). Sides are remembered in `sides.txt`.

Keep your other MIDI controllers on their own In/Out ports, not "All Ports".

## Setup (macOS and Linux, experimental)

You need the [.NET SDK](https://dotnet.microsoft.com/download) 10 or newer. SDL comes with the build, and
PadDeck creates the "PadDeck" MIDI port itself, so there is no loopMIDI step.

```sh
git clone https://github.com/TeD0R/PadDeck.git && cd PadDeck
./run.sh --selftest
./run.sh --list-pads      # is the pad seen? Share and Xbox buttons?
./run.sh --dry-run        # press buttons: it prints what each one sends
./run.sh                  # the real thing
```

- **macOS with Traktor:** start PadDeck first, then Traktor, and import `PadDeck.tsi` as above (In-Port PadDeck).
  If buttons only register while the terminal is in front, allow your terminal under System Settings >
  Privacy & Security > Input Monitoring. macOS may also react to the Xbox button itself; look under
  System Settings > Game Controllers.
- **Linux:** check the MIDI side with `aseqdump -p PadDeck` (package `alsa-utils`). The port only exists while
  PadDeck runs. For Xbox pads over Bluetooth, the [xpadneo](https://github.com/atar-axis/xpadneo) driver
  may help.
- If the Xbox button never arrives, start with `--auto-claim`: the first pad becomes the left one.
- Sides are remembered in `PadDeck/sides.txt` under your configuration folder.

## Good to know

- Until Share is set up, press **View + Menu together** for browser mode.
- Wireless pads switch off after about 15 idle minutes. Press Xbox to wake; the pad keeps its side and deck.
- Over USB a pad has a different identity than over Bluetooth, so claim it once again.
- The pads move Traktor's deck focus, so keyboard "focus deck" shortcuts follow them.
- After an update that changes `PadDeck.tsi`, delete the old "PadDeck" device in Controller Manager before
  importing the new file, or every toggle fires twice.

## Contributing

See **[CONTRIBUTING.md](CONTRIBUTING.md)**.

## License

[MIT](LICENSE). PadDeck is not affiliated with or endorsed by Microsoft or Native Instruments.
Xbox is a trademark of Microsoft and Traktor is a trademark of Native Instruments.
