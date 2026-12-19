#!/bin/sh
# Linux: checks that the PadDeck ALSA port delivers its test note. Needs alsa-utils and the snd-seq kernel
# module. Run from the repository root after: dotnet build -c Release portable/PadDeck.csproj
set -e
modprobe snd-seq 2>/dev/null || true
dotnet portable/bin/Release/net10.0/PadDeck.dll --send-test --seconds 20 &
sender=$!
sleep 5
heard=$(mktemp)
timeout -s INT 5 stdbuf -oL aseqdump -p PadDeck > "$heard" || true
head -12 "$heard"
kill $sender 2>/dev/null || true
grep -q "Note on  *0, note 0, velocity 1" "$heard"
grep -q "Note off  *0, note 0" "$heard"
echo MIDI-OK
