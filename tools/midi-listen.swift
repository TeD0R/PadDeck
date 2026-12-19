// macOS check used by CI: listens to the "PadDeck" MIDI source and succeeds if the test note arrives.
//   swift tools/midi-listen.swift        (while: ./run.sh --send-test)
import CoreMIDI
import Foundation

var client = MIDIClientRef()
var input = MIDIPortRef()
let lock = NSLock()
var heard: [UInt8] = []

MIDIClientCreate("listener" as CFString, nil, nil, &client)
MIDIInputPortCreateWithBlock(client, "in" as CFString, &input) { list, _ in
    // Walk the packet list by hand: a count (4 bytes), then per packet a time stamp (8), a length (2)
    // and the data. One packet may hold several messages.
    let raw = UnsafeRawPointer(list)
    var offset = 4
    lock.lock()
    for _ in 0..<list.pointee.numPackets {
        let length = Int(raw.load(fromByteOffset: offset + 8, as: UInt8.self))
            | Int(raw.load(fromByteOffset: offset + 9, as: UInt8.self)) << 8
        for i in 0..<length { heard.append(raw.load(fromByteOffset: offset + 10 + i, as: UInt8.self)) }
        offset += 10 + length
        #if arch(arm64)
        offset = (offset + 3) & ~3     // packets are 4-byte aligned on Apple Silicon only
        #endif
    }
    lock.unlock()
}

var found = false
for i in 0..<MIDIGetNumberOfSources() {
    let source = MIDIGetSource(i)
    var name: Unmanaged<CFString>?
    MIDIObjectGetStringProperty(source, kMIDIPropertyName, &name)
    if (name?.takeRetainedValue() as String?) == "PadDeck" {
        let status = MIDIPortConnectSource(input, source, nil)
        print("connected to PadDeck, status \(status)")
        found = true
    }
}
if !found {
    print("no PadDeck source")
    exit(1)
}
Thread.sleep(forTimeInterval: 5)     // CoreMIDI calls the block on its own thread

lock.lock()
let notes = heard.count < 3 ? 0 : (0...(heard.count - 3)).filter { heard[$0] == 0x90 && heard[$0 + 1] == 0 && heard[$0 + 2] == 1 }.count
print("bytes received: \(heard.count), test notes: \(notes), start: \(Array(heard.prefix(12)))")
exit(notes > 0 ? 0 : 1)
