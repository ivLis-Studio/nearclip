import XCTest
@testable import NearclipKit

/// Forms filled in with random timing: ⌘V, sometimes Tab or a capital letter in between. Whatever Nearclip reads of the keyboard it reads
/// at a moment of its own, and a busy Mac takes a break at any place in between (DESIGN.md §9.1, "Noticing a paste").
final class PasteTypistTests: XCTestCase {
    private struct Random {
        var state: UInt64
        mutating func unit() -> Double {
            state = state &* 6364136223846793005 &+ 1442695040888963407
            return Double((state >> 33) & 0xffffff) / Double(0x1000000)
        }
        mutating func between(_ a: Double, _ b: Double) -> Double { a + (b - a) * unit() }
        mutating func chance(_ p: Double) -> Bool { unit() < p }
    }

    private enum Key { case command, shift, v, other }
    private typealias Event = (at: Double, key: Key, down: Bool)

    /// How many of the six pastes of a form got the wrong item. All times are in ms.
    private func wrongPastes(form seed: UInt64, tellsV: Bool) -> Int {
        var r = Random(state: seed &* 7919 &+ 17), events: [Event] = [], pastes: [(v: Double, late: Double, page: Double)] = [], t = 1000.0
        for _ in 0..<6 {
            t += r.between(5, 500)
            let v = t + r.between(20, 150), up = v + r.between(20, 130), command = max(v + 8, up + r.between(-10, 90))
            // How long the app needs until it asks for the item.
            let late = r.chance(0.1) ? r.between(60, 280) : r.between(1, 40)
            // An app like Chrome reads the item again a little later. One that was slow to ask may need much longer, and then the typist waits for the text.
            let isSlow = late > 110 && r.chance(0.5), page = isSlow ? r.between(200, 1100) : r.between(3, 60)
            events += [(t, .command, true), (v, .v, true), (up, .v, false), (command, .command, false)]
            pastes.append((v, late, page))
            t = max(up, command)
            if r.chance(0.6) {
                let tab = t + r.between(10, 250), off = tab + r.between(15, 90)
                events += [(tab, .other, true), (off, .other, false)]
                t = off
            }
            if r.chance(0.3) {
                let shift = t + r.between(30, 200), letter = shift + r.between(25, 120), off = letter + r.between(20, 90), end = off + r.between(5, 60)
                events += [(shift, .shift, true), (letter, .other, true), (off, .other, false), (end, .shift, false)]
                t = end
            }
            // The next item takes 0.12 s from the last request.
            t = max(t, v + late + (isSlow ? page : 170))
        }
        events.sort { $0.at < $1.at }

        var clock = 900.0
        /// Reading takes time, and sometimes there is a break.
        func pass() { clock += r.chance(0.04) ? r.between(1, 14) : r.chance(0.004) ? r.between(14, 45) : r.between(0.003, 0.04) }
        func past(_ keys: Set<Key>, down: Bool? = nil) -> [Event] { events.filter { $0.at <= clock && keys.contains($0.key) && (down == nil || $0.down == down) } }
        func since(_ keys: Set<Key>, down: Bool? = nil) -> TimeInterval { pass(); return (clock - (past(keys, down: down).last?.at ?? -9e6)) / 1000 }
        func isDown(_ key: Key) -> Bool { pass(); return past([key]).last?.down ?? false }
        func count(_ keys: Set<Key>, down: Bool? = nil) -> Int { pass(); return past(keys, down: down).count }
        /// In the order of PasteSignal.now.
        func read() -> PasteSignal {
            let presses = count([.v, .other], down: true), command = isDown(.command), v = isDown(.v)
            let key = since([.v, .other], down: true), up = since([.v, .other], down: false), modifier = since([.command, .shift])
            return PasteSignal(commandDown: command, pasteKeyDown: tellsV ? v : nil, sinceKey: key, sinceKeyUp: up, sinceModifier: modifier, sinceClick: 1000,
                               keyPresses: presses, modifierChanges: count([.command, .shift]))
        }

        var item = 0, promise = PastePromise(formats: ["text"], at: clock / 1000), next = clock, pasted = 0, wrong = Set<Int>()
        var again: [(at: Double, paste: Int, item: Int)] = []
        while pasted < pastes.count || !again.isEmpty || clock < t + 700 {
            let request = pasted < pastes.count ? pastes[pasted].v + pastes[pasted].late : .infinity
            if request <= max(next, clock) {
                clock = max(clock, request)
                let now = clock / 1000
                if item != pasted { wrong.insert(pasted) }
                again.append((clock + pastes[pasted].page, pasted, item))
                if !promise.isAsked { promise.requested("text", read(), by: .browser(isNew: false), at: now) }
                pasted += 1
                continue
            }
            clock = max(clock, next)
            for one in again where one.at <= clock && one.item != item { wrong.insert(one.paste) }
            again.removeAll { $0.at <= clock }
            let now = clock / 1000
            promise.look(read(), at: now)
            if promise.isThrough(at: now) {
                if promise.outcome == .pasted { item += 1 }
                pass()
                promise = PastePromise(formats: ["text"], at: clock / 1000, after: promise)
            }
            next = now * 1000 + 10
        }
        return wrong.count
    }

    func testEveryTypistGetsTheItemsInOrder() {
        for tellsV in [false, true] {
            let forms = (1...100).filter { wrongPastes(form: UInt64($0), tellsV: tellsV) > 0 }
            XCTAssertEqual(forms, [], tellsV ? "V is told" : "V is not told")
        }
    }
}
