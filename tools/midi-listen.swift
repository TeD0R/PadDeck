// macOS check used by CI: listens to the "PadDeck" MIDI source and succeeds if the test note arrives.
//   swift tools/midi-listen.swift        (while: ./run.sh --send-test)
import CoreMIDI
import Foundation

var client = MIDIClientRef()
var input = MIDIPortRef()
var notes = 0
MIDIClientCreate("listener" as CFString, nil, nil, &client)
MIDIInputPortCreateWithBlock(client, "in" as CFString, &input) { list, _ in
    let p = list.pointee.packet
    if p.length == 3 && p.data.0 == 0x90 && p.data.1 == 0 && p.data.2 == 1 { notes += 1 }
}

var found = false
for i in 0..<MIDIGetNumberOfSources() {
    let source = MIDIGetSource(i)
    var name: Unmanaged<CFString>?
    MIDIObjectGetStringProperty(source, kMIDIPropertyName, &name)
    if (name?.takeRetainedValue() as String?) == "PadDeck" {
        MIDIPortConnectSource(input, source, nil)
        found = true
    }
}
if !found {
    print("no PadDeck source")
    exit(1)
}
RunLoop.current.run(until: Date().addingTimeInterval(3))
print("test notes received: \(notes)")
exit(notes > 0 ? 0 : 1)
