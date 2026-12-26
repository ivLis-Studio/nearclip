import XCTest
@testable import NearclipKit

/// "Paste in order" (DESIGN.md §9.1).
final class PasteQueueTests: XCTestCase {
    private func queue(_ texts: String...) -> PasteQueue<String> {
        var q = PasteQueue<String>()
        for t in texts { XCTAssertTrue(q.add(t)) }
        return q
    }

    /// "+a >b c": a is done, b is next, c is left.
    private func look(_ q: PasteQueue<String>) -> String {
        q.items.map { ($0.done ? "+" : "") + ($0.id == q.nextId ? ">" : "") + $0.content }.joined(separator: " ")
    }

    private func id(_ text: String, in q: PasteQueue<String>) -> Int { q.items.first { $0.content == text }!.id }

    func testPastesInTheOrderOfCopying() {
        var q = PasteQueue<String>()
        XCTAssertTrue(q.items.isEmpty)
        XCTAssertNil(q.next)
        XCTAssertFalse(q.isFinished)
        q = queue("name", "phone", "address")
        XCTAssertEqual(look(q), ">name phone address")
        q.pasted()
        XCTAssertEqual(look(q), "+name >phone address")
        XCTAssertEqual(q.doneCount, 1)
        XCTAssertEqual(q.next?.content, "phone")
        q.pasted()
        XCTAssertFalse(q.isFinished)
        q.pasted()
        XCTAssertEqual(look(q), "+name +phone +address")
        XCTAssertTrue(q.isFinished)
        XCTAssertNil(q.next)
        // Nothing left to take.
        q.pasted()
        q.skip()
        XCTAssertEqual(q.doneCount, 3)
    }

    func testCopyingAndPastingCanBeMixed() {
        var q = queue("a", "b")
        q.pasted()
        q.add("c")
        XCTAssertEqual(look(q), "+a >b c")
        q.pasted()
        q.pasted()
        XCTAssertTrue(q.isFinished)
        q.add("d")
        XCTAssertFalse(q.isFinished)
        XCTAssertEqual(look(q), "+a +b +c >d")
    }

    func testSkipAndStepBack() {
        var q = queue("a", "b", "c")
        XCTAssertFalse(q.canStepBack)
        q.stepBack()
        XCTAssertEqual(look(q), ">a b c")
        q.pasted()
        q.skip()
        XCTAssertEqual(look(q), "+a +b >c")
        q.stepBack()
        XCTAssertEqual(look(q), "+a >b c")
        q.stepBack()
        XCTAssertEqual(look(q), ">a b c")
        XCTAssertFalse(q.canStepBack)
        for _ in 0..<3 { q.skip() }
        XCTAssertTrue(q.isFinished)
        q.stepBack()
        XCTAssertEqual(look(q), "+a +b >c")
    }

    func testAJumpForgetsNothing() {
        var q = queue("a", "b", "c", "d")
        q.jump(to: id("c", in: q))
        XCTAssertEqual(look(q), "a b >c d")
        q.pasted()
        q.pasted()
        // What was jumped over comes at the end.
        XCTAssertEqual(look(q), ">a b +c +d")
        // A step back takes what was pasted last, wherever it is.
        q.stepBack()
        XCTAssertEqual(look(q), "a b +c >d")
        q.pasted()
        q.pasted()
        XCTAssertEqual(look(q), "+a >b +c +d")
        // A done item can be pasted again.
        q.jump(to: id("a", in: q))
        XCTAssertEqual(look(q), ">a b +c +d")
        q.stepBack()
        XCTAssertEqual(look(q), "a b +c >d")
        q.jump(to: 99)
        XCTAssertEqual(look(q), "a b +c >d")
    }

    func testMove() {
        let start: PasteQueue<String> = { var q = queue("a", "b", "c", "d"); q.pasted(); return q }()
        func moved(_ text: String, _ place: Int) -> String {
            var q = start
            q.move(id(text, in: q), to: place)
            return look(q)
        }
        XCTAssertEqual(look(start), "+a >b c d")
        // Behind the next item: the order of the rest.
        XCTAssertEqual(moved("d", 2), "+a >b d c")
        XCTAssertEqual(moved("c", 3), "+a >b d c")
        // Right before the next one, and above what is done already.
        XCTAssertEqual(moved("d", 1), "+a >d b c")
        XCTAssertEqual(moved("d", 0), "+a >d b c")
        // The next item itself: another one takes its turn.
        XCTAssertEqual(moved("b", 2), "+a >c b d")
        XCTAssertEqual(moved("b", 3), "+a >c d b")
        XCTAssertEqual(moved("b", 99), "+a >c d b")
        XCTAssertEqual(moved("b", 0), "+a >b c d")
        XCTAssertEqual(moved("c", 2), "+a >b c d")
        // Done items stay where they are.
        XCTAssertEqual(moved("a", 3), "+a >b c d")
    }

    func testMoveAfterAJump() {
        var q = queue("a", "b", "c", "d")
        q.jump(to: id("c", in: q))
        q.move(id("d", in: q), to: 0)
        XCTAssertEqual(look(q), "d a b >c")
        q.move(id("a", in: q), to: 3)
        XCTAssertEqual(look(q), "d b >c a")
        q.move(id("c", in: q), to: 0)
        XCTAssertEqual(look(q), ">c d b a")
        q.jump(to: id("a", in: q))
        q.move(id("a", in: q), to: 1)
        XCTAssertEqual(look(q), "c >a d b")
    }

    func testRemove() {
        var q = queue("a", "b", "c", "d")
        q.pasted()
        q.remove(id("a", in: q))
        XCTAssertEqual(look(q), "+a >b c d")
        q.remove(id("b", in: q))
        XCTAssertEqual(look(q), "+a >c d")
        q.remove(id("d", in: q))
        XCTAssertEqual(look(q), "+a >c")
        q.remove(id("c", in: q))
        XCTAssertTrue(q.isFinished)
        var one = queue("a")
        one.remove(id("a", in: one))
        XCTAssertTrue(one.items.isEmpty)
        XCTAssertFalse(one.isFinished)
        XCTAssertNil(one.nextId)
        // The last item was removed: the first one that was jumped over is next.
        var jumped = queue("a", "b")
        jumped.jump(to: id("b", in: jumped))
        jumped.remove(id("b", in: jumped))
        XCTAssertEqual(look(jumped), ">a")
    }

    func testSomethingElseOnTheClipboard() {
        var q = queue("a", "b")
        q.interrupt(.files)
        XCTAssertEqual(q.interruption, .files)
        // What is pasted now is not from the list.
        q.pasted()
        XCTAssertEqual(look(q), ">a b")
        q.resume()
        XCTAssertNil(q.interruption)
        q.pasted()
        XCTAssertEqual(look(q), "+a >b")
        // A copy that can be added goes on with the list, and so does everything the user does in it.
        q.interrupt(.other)
        q.add("c")
        XCTAssertNil(q.interruption)
        q.interrupt(.other)
        q.skip()
        XCTAssertEqual(look(q), "+a +b >c")
        XCTAssertNil(q.interruption)
        q.interrupt(.other)
        q.stepBack()
        XCTAssertNil(q.interruption)
        q.interrupt(.other)
        q.jump(to: id("a", in: q))
        XCTAssertNil(q.interruption)
        // Taking items out does not touch what is on the clipboard.
        q.interrupt(.other)
        q.remove(id("a", in: q))
        XCTAssertEqual(q.interruption, .other)
    }

    func testSomethingToPasteRightNow() {
        var q = queue("a", "b")
        q.pasted()
        q.addNext("now")
        XCTAssertEqual(look(q), "+a >now b")
        q.pasted()
        XCTAssertEqual(look(q), "+a +now >b")
        q.pasted()
        q.addNext("more")
        XCTAssertEqual(look(q), "+a +now +b >more")
    }

    func testAtMostFiftyItems() {
        var q = PasteQueue<String>()
        for n in 0..<50 { XCTAssertTrue(q.add("\(n)")) }
        XCTAssertFalse(q.add("50"))
        XCTAssertFalse(q.addNext("50"))
        XCTAssertEqual(q.items.count, 50)
        // What was pasted makes room, and cannot be stepped back to any more.
        q.pasted()
        q.pasted()
        XCTAssertTrue(q.add("50"))
        XCTAssertEqual(q.items.count, 50)
        XCTAssertEqual(q.items.first?.content, "1")
        XCTAssertEqual(q.next?.content, "2")
        q.stepBack()
        XCTAssertEqual(q.next?.content, "1")
        XCTAssertFalse(q.canStepBack)
    }

    func testWhatMustNotBeKept() {
        var q = queue("card 1", "a", "card 2", "b")
        q.pasted()
        q.pasted()
        XCTAssertEqual(look(q), "+card 1 +a >card 2 b")
        q.removeAll { $0.hasPrefix("card") }
        XCTAssertEqual(look(q), "+a >b")
        q.stepBack()
        XCTAssertEqual(look(q), ">a b")
        q.removeAll { _ in true }
        XCTAssertTrue(q.items.isEmpty)
        XCTAssertNil(q.nextId)
        XCTAssertFalse(q.canStepBack)
    }

    // MARK: Noticing a paste

    private func signal(command: Bool = false, v: Bool? = nil, hidden: Bool = false, key: TimeInterval = 100, up: TimeInterval = 100, modifier: TimeInterval = 100,
                        keys: Int = 0, changes: Int = 0, click: TimeInterval = 100, button: TimeInterval = 100) -> PasteSignal {
        PasteSignal(commandDown: command, pasteKeyDown: v, keysHidden: hidden, sinceKey: key, sinceKeyUp: up, sinceModifier: modifier, sinceClick: click,
                    sinceButtonDown: button, keyPresses: keys, modifierChanges: changes)
    }

    /// Whether an app that asks for an item that has been there for `age` seconds pastes it.
    private func isPaste(_ signal: PasteSignal, age: TimeInterval = 3) -> Bool {
        var p = PastePromise(formats: ["text"], at: 10)
        p.requested("text", signal, at: 10 + age)
        return p.outcome == .pasted
    }

    func testAPasteComesFromKeysOrAClick() {
        XCTAssertTrue(isPaste(signal(command: true, key: 0.02)))
        XCTAssertTrue(isPaste(signal(command: true, key: 0.49)))
        XCTAssertFalse(isPaste(signal(command: true, key: 1.51)))
        XCTAssertFalse(isPaste(signal(key: 0.02)))
        XCTAssertTrue(isPaste(signal(click: 0.35)))
        XCTAssertFalse(isPaste(signal(click: 1.1)))
        XCTAssertFalse(isPaste(signal()))
        // ⌘C or a click on the card brought the item there: that was not a paste.
        XCTAssertFalse(isPaste(signal(command: true, key: 0.2), age: 0.1))
        XCTAssertFalse(isPaste(signal(click: 0.2), age: 0.1))
        XCTAssertTrue(signal(key: 0.2).isUser(age: 0.3))
        XCTAssertTrue(signal(click: 0.2).isUser(age: 0.3))
        XCTAssertFalse(signal(key: 0.4, click: 0.5).isUser(age: 0.3))
        // The right button copies from a menu as well, but alone it never pastes.
        let right = PasteSignal(commandDown: false, sinceKey: 100, sinceClick: 100, sinceOtherClick: 0.2)
        XCTAssertTrue(right.isUser(age: 0.3))
        XCTAssertFalse(isPaste(right))
    }

    func testOnlyVPastes() {
        /// What a request means after somebody looked at a key 5 ms after it was pressed.
        func outcome(after seen: PasteSignal, _ request: PasteSignal) -> PastePromise.Outcome {
            var p = PastePromise(formats: ["text"], at: 10)
            p.look(seen, at: 12)
            p.requested("text", request, at: 12.2)
            return p.outcome
        }
        // ⌘Tab right after a copy, while another app reads it. With ⌘ still down, and with both let go.
        let tab = signal(command: true, v: false, key: 0.005, modifier: 0.1)
        XCTAssertEqual(outcome(after: tab, signal(command: true, v: false, key: 0.205, up: 0.1, modifier: 0.3)), .again)
        XCTAssertEqual(outcome(after: tab, signal(v: false, key: 0.205, up: 0.1, modifier: 0.05)), .again)
        let v = signal(command: true, v: true, key: 0.005, modifier: 0.1)
        XCTAssertEqual(outcome(after: v, signal(v: false, key: 0.205, up: 0.1, modifier: 0.05)), .pasted)
        // Followed by Tab, and typed without ⌘.
        XCTAssertEqual(outcome(after: v, signal(v: false, key: 0.05, up: 0.1, modifier: 0.12)), .pasted)
        XCTAssertEqual(outcome(after: signal(v: true, key: 0.005), signal(v: false, key: 0.205, up: 0.1)), .again)
        // An app can press keys faster than anybody looks, and the system may not say which one it was. Then it counts.
        let nothing = signal(v: false)
        XCTAssertEqual(outcome(after: nothing, signal(v: false, key: 0.005, up: 0.004, modifier: 0.003, changes: 2)), .pasted)
        XCTAssertEqual(outcome(after: nothing, signal(command: true, v: false, key: 0.005, modifier: 0.1)), .again)
        XCTAssertEqual(outcome(after: signal(command: true, key: 0.005, modifier: 0.1), signal(key: 0.205, up: 0.1, modifier: 0.05)), .pasted)
    }

    func testALetterBeforeCommandIsNoPaste() {
        /// Whether ⌘V counts as pressed between two looks.
        func isPressed(_ before: PasteSignal, _ now: PasteSignal) -> Bool {
            var p = PastePromise(formats: [], at: 10)
            p.look(before, at: 12)
            p.look(now, at: 12.2)
            return p.isPressed
        }
        // With permission and without. Somebody looks late, so that the letter is up again already.
        for v in [false, nil] {
            let up = signal(v: v, key: 3, up: 2.9, modifier: 3, changes: 40), down = signal(command: true, v: v, key: 3, up: 2.9, modifier: 0.02, changes: 41)
            // ⇧ for the next letter, and ⇧⌘← or ⌘C after the last one.
            XCTAssertFalse(isPressed(up, signal(v: v, key: 0.05, up: 0.03, modifier: 0.01, changes: 41)))
            XCTAssertFalse(isPressed(up, signal(command: true, v: v, key: 0.05, up: 0.03, modifier: 0.01, changes: 41)))
            XCTAssertFalse(isPressed(up, signal(command: true, v: v, key: 0.07, up: 0.05, modifier: 0.01, changes: 42)))
            // ⌘V from beginning to end, and with ⌘ down once more.
            XCTAssertTrue(isPressed(up, signal(v: v, key: 0.1, up: 0.05, modifier: 0.02, changes: 42)))
            XCTAssertTrue(isPressed(up, signal(command: true, v: v, key: 0.1, up: 0.05, modifier: 0.01, changes: 43)))
            // ⌘ was down before, and is still or no longer.
            XCTAssertTrue(isPressed(down, signal(v: v, key: 0.1, up: 0.05, modifier: 0.02, changes: 42)))
            XCTAssertTrue(isPressed(down, signal(command: true, v: v, key: 0.1, up: 0.05, modifier: 0.21, changes: 41)))
            // A letter after ⌘ was let go.
            XCTAssertFalse(isPressed(down, signal(v: v, key: 0.05, up: 0.03, modifier: 0.1, changes: 42)))
        }
    }

    func testAPasswordTypedByHandIsNoPaste() {
        // It ends with a capital letter, and a click leads to the next field. The count stands still while it is typed and has everything afterwards.
        for v in [false, nil] {
            var p = PastePromise(formats: [], at: 10)
            p.look(signal(v: v, key: 1, up: 0.95, modifier: 3, keys: 100, changes: 40), at: 19)
            p.look(signal(v: v, hidden: true, key: 2, up: 1.95, modifier: 4, keys: 100, changes: 40), at: 20)
            p.look(signal(v: v, key: 0.6, up: 0.52, modifier: 0.5, keys: 108, changes: 44, click: 0.02), at: 20.01)
            XCTAssertFalse(p.isPressed)
        }
    }

    func testVStillDownAfterCommand() {
        // ⌘ is let go first, and all of it happens while nobody looks. A V without ⌘ is a letter.
        var p = PastePromise(formats: [], at: 10)
        p.look(signal(v: false, key: 1, keys: 100, changes: 40), at: 19)
        p.look(signal(v: true, key: 0.02, up: 1, modifier: 0.005, keys: 101, changes: 42), at: 19.03)
        XCTAssertTrue(p.isPressed)
        var letter = PastePromise(formats: [], at: 10)
        letter.look(signal(v: false, key: 1, keys: 100, changes: 40), at: 19)
        letter.look(signal(v: true, key: 0.02, up: 1, modifier: 0.5, keys: 101, changes: 40), at: 19.03)
        XCTAssertFalse(letter.isPressed)
    }

    func testWhereAnotherAppHasReadTheItem() {
        // Nobody asks for it any more, so ⌘V itself has to be seen.
        var p = PastePromise(formats: [], at: 10)
        p.look(signal(command: true, v: false, key: 0.005), at: 11)
        XCTAssertFalse(p.isPressed)
        p.look(signal(command: true, v: true, key: 0.005), at: 12)
        XCTAssertTrue(p.isPressed)
        // The one that pasted the item before does not count again.
        p.requested("", signal(command: true, v: true, key: 0.01), isPaste: true, at: 12.005)
        XCTAssertFalse(PastePromise(formats: [], at: 12.5, after: p).isPressed)
        // An app that is busy may only look at the clipboard now. The next item waits longer, also when ⌘ stays down.
        XCTAssertFalse(p.isThrough(at: 12.5))
        XCTAssertTrue(p.isThrough(at: 12.51))
        p.look(signal(command: true, v: false, key: 0.15, up: 0.07), at: 12.15)
        XCTAssertFalse(p.isThrough(at: 12.3))
        XCTAssertTrue(p.isThrough(at: 12.31))
        // A click after the item was there may have pasted it, when no ⌘V comes for a while.
        let q = PastePromise(formats: [], at: 10)
        XCTAssertFalse(q.isClicked(signal(click: 1), at: 13))
        XCTAssertTrue(q.isClicked(signal(click: 1.6), at: 13))
        XCTAssertFalse(q.isClicked(signal(click: 3.1), at: 13))
        XCTAssertFalse(p.isClicked(signal(click: 1.6), at: 14))
    }

    func testInAPasswordField() {
        // The times of the keys stand still there, whatever is typed. Without permission ⌘ counts, however soon after the paste before.
        var name = PastePromise(formats: ["text"], at: 10)
        name.requested("text", signal(command: true, key: 0.01), at: 13)
        name.look(signal(hidden: true, key: 0.6), at: 13.4)
        name.look(signal(command: true, hidden: true, key: 0.7), at: 13.5)
        XCTAssertTrue(name.isThrough(at: 13.5))
        var password = PastePromise(formats: ["text"], at: 13.5, after: name)
        password.requested("text", signal(command: true, hidden: true, key: 0.75), at: 13.55)
        XCTAssertEqual(password.outcome, .pasted)
        // ⌘ that is still down from there does not paste what follows.
        var next = PastePromise(formats: ["text"], at: 13.7, after: password)
        next.requested("text", signal(command: true, hidden: true, key: 1), at: 13.8)
        XCTAssertEqual(next.outcome, .again)
        /// What a request means that long after the item was there, with nothing to see.
        func outcome(_ signal: PasteSignal, after age: TimeInterval) -> PastePromise.Outcome {
            var p = PastePromise(formats: ["text"], at: 10)
            p.requested("text", signal, at: 10 + age)
            return p.outcome
        }
        // Programs that read every change are quick.
        XCTAssertEqual(outcome(signal(hidden: true), after: 0.35), .again)
        XCTAssertEqual(outcome(signal(hidden: true), after: 0.6), .pasted)
        XCTAssertEqual(outcome(signal(), after: 0.6), .again)
        // With permission V itself shows.
        XCTAssertEqual(outcome(signal(command: true, v: true, hidden: true, key: 0.8), after: 0.1), .pasted)
        XCTAssertEqual(outcome(signal(command: true, v: false, hidden: true, key: 0.8), after: 0.1), .again)
        XCTAssertEqual(outcome(signal(v: false, hidden: true, key: 0.8), after: 0.6), .again)
    }

    func testAnAppThatIsBusyAsksLate() {
        // ⌘ is up again by then.
        XCTAssertTrue(isPaste(signal(key: 0.26, modifier: 0.18)))
        // It was up before the last key: that was no paste.
        XCTAssertFalse(isPaste(signal(key: 0.1, modifier: 0.18)))
        // Unless the paste was seen: the user has already pressed Tab when the app asks.
        var p = PastePromise(formats: ["text"], at: 10)
        p.look(signal(command: true, key: 0.01, modifier: 0.1), at: 13)
        p.look(signal(key: 0.05, modifier: 0.12), at: 13.2)
        p.requested("text", signal(key: 0.1, modifier: 0.17), at: 13.25)
        XCTAssertEqual(p.outcome, .pasted)
        // ⌘C from before the item was there does not count, however often it is seen, and neither does a paste from long ago.
        p = PastePromise(formats: ["text"], at: 10)
        p.look(signal(command: true, key: 0.2), at: 10.1)
        p.look(signal(command: true, key: 0.3), at: 10.2)
        p.requested("text", signal(key: 0.35, modifier: 0.05), at: 10.25)
        XCTAssertEqual(p.outcome, .again)
        p.look(signal(command: true, key: 0.01), at: 13)
        p.requested("text", signal(key: 5, modifier: 5), at: 18)
        XCTAssertEqual(p.outcome, .again)
    }

    func testABrowserThatHasJustBeenStartedAsksEvenLater() {
        // It was pressed for this item, and nothing else has happened since.
        XCTAssertTrue(isPaste(signal(command: true, key: 1.2)))
        XCTAssertTrue(isPaste(signal(v: false, key: 1.4, up: 1.3, modifier: 1.25)))
        // It brought the item there, or something else came after it.
        XCTAssertFalse(isPaste(signal(command: true, key: 1.2), age: 1.1))
        XCTAssertFalse(isPaste(signal(command: true, key: 1.2, click: 1.3), age: 1.1))
        /// What a request means 1.2 s after ⌘V was seen.
        func outcome(_ signal: PasteSignal, before: (inout PastePromise) -> Void = { _ in }, after previous: PastePromise? = nil) -> PastePromise.Outcome {
            var p = PastePromise(formats: ["text"], at: 10, after: previous)
            before(&p)
            p.look(self.signal(command: true, v: true, key: 0.005, modifier: 0.1), at: 12)
            p.requested("text", signal, at: 13.2)
            return p.outcome
        }
        XCTAssertEqual(outcome(signal(v: false, key: 1.205, up: 1.1, modifier: 1)), .pasted)
        XCTAssertEqual(outcome(signal(v: false, key: 0.3, up: 0.2, modifier: 1)), .again, "another key")
        XCTAssertEqual(outcome(signal(v: false, key: 1.205, up: 1.1, modifier: 1.1, click: 1.15)), .again, "a click")
        // A program that reads every change had asked before the keys, or for the item before this one.
        XCTAssertEqual(outcome(signal(v: false, key: 1.205, up: 1.1, modifier: 1), before: { $0.requested("html", self.signal(v: false), at: 11.9) }), .again)
        var read = PastePromise(formats: ["text"], at: 8)
        read.requested("text", signal(), at: 8.1)
        XCTAssertEqual(outcome(signal(v: false, key: 1.205, up: 1.1, modifier: 1), after: read), .again)
    }

    func testTheNextItemWaitsUntilTheAppIsThrough() {
        /// ⌘V at 14.99, and what is seen of the keyboard and the mouse after the request at 15.
        func pasted(_ formats: Set<String> = ["text"], then looks: (PasteSignal, TimeInterval)...) -> PastePromise {
            var p = PastePromise(formats: formats, at: 10)
            XCTAssertFalse(p.isAsked)
            XCTAssertFalse(p.isThrough(at: 14))
            p.requested("text", signal(command: true, key: 0.01), at: 15)
            XCTAssertTrue(p.isAsked)
            for (signal, at) in looks { p.look(signal, at: at) }
            return p
        }
        // Tab does not need the next item.
        let left = pasted(then: (signal(key: 0.1, modifier: 0.01), 15.09), (signal(key: 0.01, modifier: 0.12), 15.2))
        XCTAssertFalse(left.isThrough(at: 15.49))
        XCTAssertTrue(left.isThrough(at: 15.51))
        // ⌘ again does, a moment before V. An app has at least 0.12 s, however quick the user is.
        let again = pasted(then: (signal(key: 0.08, modifier: 0.01), 15.07), (signal(command: true, key: 0.11, modifier: 0.01), 15.1))
        XCTAssertFalse(again.isThrough(at: 15.11))
        XCTAssertTrue(again.isThrough(at: 15.13))
        // With ⌘ held down the next V can come at any time. Most people let go of it right after V.
        XCTAssertTrue(pasted(then: (signal(command: true, key: 0.14, up: 0.06, modifier: 0.2), 15.13)).isThrough(at: 15.13))
        XCTAssertFalse(pasted(then: (signal(command: true, key: 0.14, up: 0.04, modifier: 0.2), 15.13), (signal(key: 0.15, up: 0.05, modifier: 0.01), 15.14)).isThrough(at: 15.4))
        XCTAssertTrue(pasted(then: (signal(command: true, key: 0.005, modifier: 0.3), 15.15)).isThrough(at: 15.15))
        // And a click may open the menu with Paste.
        XCTAssertTrue(pasted(then: (signal(key: 0.2, click: 0.01), 15.19)).isThrough(at: 15.19))
        XCTAssertFalse(pasted(then: (signal(key: 0.2, click: 0.3), 15.19)).isThrough(at: 15.4))
        // A button that pastes does so as soon as the one of the mouse is up again, so that counts from when it goes down.
        XCTAssertTrue(pasted(then: (signal(key: 0.2, button: 0.01), 15.19)).isThrough(at: 15.19))
        // A browser that was slow to ask is slow with the page, too, until ⌘ is down again. That it still is down says nothing then.
        for isHeld in [false, true] {
            var slow = PastePromise(formats: ["text"], at: 10)
            slow.requested("text", signal(command: isHeld, key: 0.2, up: 0.12, modifier: isHeld ? 0.3 : 0.1), by: .browser(isNew: false), at: 15)
            XCTAssertEqual(slow.outcome, .pasted)
            slow.look(signal(command: isHeld, key: 1, up: 0.92, modifier: isHeld ? 1.1 : 0.9), at: 15.8)
            XCTAssertFalse(slow.isThrough(at: 16.49))
            XCTAssertTrue(slow.isThrough(at: 16.51))
            slow.look(signal(key: 1.1, up: 1.02, modifier: 0.05), at: 15.9)
            slow.look(signal(command: true, key: 1.2, up: 1.12, modifier: 0.01), at: 16)
            XCTAssertTrue(slow.isThrough(at: 16))
        }
        // So is one that has only just been started, however quickly it asks, and also with the mouse.
        for paste in [signal(command: true, key: 0.01), signal(click: 0.1)] {
            var new = PastePromise(formats: ["text"], at: 10)
            new.requested("text", paste, by: .browser(isNew: true), at: 15)
            XCTAssertEqual(new.outcome, .pasted)
            XCTAssertFalse(new.isThrough(at: 16.49))
            XCTAssertTrue(new.isThrough(at: 16.51))
        }
        // Other apps do not read the item again, however late they ask for it. Then ⌘ held down counts like always.
        var other = PastePromise(formats: ["text"], at: 10)
        other.requested("text", signal(command: true, key: 0.2, up: 0.12, modifier: 0.3), at: 15)
        other.look(signal(command: true, key: 0.33, up: 0.25, modifier: 0.43), at: 15.13)
        XCTAssertTrue(other.isThrough(at: 15.13))
        // An app that wants more formats is not through before its last request.
        var some = pasted(["text", "html", "rtf"], then: (signal(key: 0.11, modifier: 0.05), 15.1))
        some.requested("html", signal(key: 0.41, modifier: 0.35), at: 15.4)
        XCTAssertFalse(some.isThrough(at: 15.89))
        XCTAssertTrue(some.isThrough(at: 15.91))
        XCTAssertEqual(some.outcome, .pasted)
        // Nearclip's own ⌘V does not show at the keyboard.
        var own = PastePromise(formats: ["text"], at: 10)
        own.requested("text", signal(key: 0.3), isPaste: true, at: 10.2)
        XCTAssertEqual(own.outcome, .pasted)
        XCTAssertFalse(own.isThrough(at: 10.69))
        XCTAssertTrue(own.isThrough(at: 10.71))
        // An app that only reads leaves the item unnoticed when it is pasted now. It is promised again soon.
        var reader = PastePromise(formats: ["text", "html"], at: 10)
        reader.requested("text", signal(), at: 15)
        XCTAssertFalse(reader.isThrough(at: 15.19))
        XCTAssertTrue(reader.isThrough(at: 15.21))
        reader.requested("html", signal(), at: 15.3)
        XCTAssertFalse(reader.isThrough(at: 15.37))
        XCTAssertTrue(reader.isThrough(at: 15.39))
    }

    func testTheNextPasteMakesRoomForItsItem() {
        var first = PastePromise(formats: ["text"], at: 10)
        first.requested("text", signal(command: true, key: 0.1), at: 15)
        // The key of a paste counts only once.
        var read = PastePromise(formats: ["text"], at: 15.25, after: first)
        read.requested("text", signal(command: true, key: 0.4), at: 15.3)
        XCTAssertEqual(read.outcome, .again)
        // ⌘V again: the next item takes its place, and that very key pastes it.
        first.look(signal(command: true, key: 0.01), at: 15.2)
        XCTAssertTrue(first.isThrough(at: 15.2))
        var next = PastePromise(formats: ["text"], at: 15.2, after: first)
        next.requested("text", signal(key: 0.11, modifier: 0.02), at: 15.3)
        XCTAssertEqual(next.outcome, .pasted)
        // ⌘C a while after a paste brought the item there.
        var copied = PastePromise(formats: ["text"], at: 16, after: first)
        copied.requested("text", signal(command: true, key: 0.3), at: 16.1)
        XCTAssertEqual(copied.outcome, .again)
    }

    private enum Input { case command(Bool), v(Bool), tab(Bool), click }

    /// Which items an app gets that reads the clipboard `first` ms after each of its pastes and again `later` ms after that, as Chrome
    /// does. The keys and clicks have their times in ms. Nearclip looks every 10 ms. Which ms that is must not matter, and neither
    /// whether the system says that V is down, nor that a busy Mac takes a break of up to 4 ms between the clock and the keys.
    /// Nearclip counts the keys first, so that one pressed in that moment can be missing from the count.
    /// `hidden`: all of it in fields for passwords.
    private func items(_ inputs: [(at: Int, Input)], pastes: [Int], first: Int, later: Int, hidden: Bool = false, line: UInt = #line) -> [[Int]] {
        let results = (0..<100).map { way -> [[Int]] in
            var command = false, v = false, last = (key: -9000, up: -9000, modifier: -9000, click: -9000)
            var keys = 0, changes = 0, item = 1, promise = PastePromise(formats: ["text"], at: 0), got = pastes.map { _ in [Int]() }
            for ms in 0..<(pastes.last! + 2000) {
                let now = Double(ms - (ms * 7 + way / 20) % 5) / 1000, counted = keys
                for (_, input) in inputs.filter({ $0.at == ms }) {
                    switch input {
                    case .command(let down): (command, last.modifier, changes) = (down, ms, changes + 1)
                    case .v(let down):
                        v = down
                        if down { (last.key, keys) = (ms, keys + 1) } else { last.up = ms }
                    case .tab(let down): if down { (last.key, keys) = (ms, keys + 1) } else { last.up = ms }
                    case .click: last.click = ms
                    }
                }
                func since(_ then: Int) -> TimeInterval { Double(ms - then) / 1000 }
                let signal = signal(command: command, v: way % 20 < 10 ? v : nil, hidden: hidden, key: since(hidden ? -9000 : last.key), up: since(hidden ? -9000 : last.up),
                                    modifier: since(last.modifier), keys: hidden ? 0 : way / 20 % 2 == 0 ? keys : counted, changes: changes, click: since(last.click))
                if ms % 10 == way % 10 {
                    promise.look(signal, at: now)
                    if promise.isThrough(at: now) {
                        if promise.outcome == .pasted { item += 1 }
                        promise = PastePromise(formats: ["text"], at: now, after: promise)
                    }
                }
                for (n, paste) in pastes.enumerated() where ms == paste + first || ms == paste + first + later {
                    got[n].append(item)
                    if !promise.isAsked { promise.requested("text", signal, by: .browser(isNew: false), at: now) }
                }
            }
            return got
        }
        XCTAssertTrue(results.allSatisfy { $0 == results[0] }, line: line)
        return results[0]
    }

    /// ⌘ this long before V, both let go like people do.
    private func paste(at v: Int, lead: Int, release: Int = 110) -> [(at: Int, Input)] {
        [(v - lead, .command(true)), (v, .v(true)), (v + 80, .v(false)), (v + release, .command(false))]
    }

    private func tab(at ms: Int) -> [(at: Int, Input)] { [(ms, .tab(true)), (ms + 60, .tab(false))] }

    func testEveryPasteGetsItsItem() {
        let all = [[1, 1], [2, 2], [3, 3]]
        // A form with quick keys: Tab, and then V only 30 ms after ⌘. The app has it 3 ms later.
        let form = paste(at: 1000, lead: 60) + tab(at: 1200) + paste(at: 1330, lead: 30) + tab(at: 1530) + paste(at: 1660, lead: 30)
        XCTAssertEqual(items(form, pastes: [1000, 1330, 1660], first: 3, later: 10), all)
        XCTAssertEqual(items(form, pastes: [1000, 1330, 1660], first: 3, later: 10, hidden: true), all)
        // V V V with ⌘ held down.
        let held: [(at: Int, Input)] = [(900, .command(true))] + [1000, 1170, 1340].flatMap { [($0, .v(true)), ($0 + 80, .v(false))] } + [(1450, .command(false))]
        XCTAssertEqual(items(held, pastes: [1000, 1170, 1340], first: 3, later: 10), all)
        XCTAssertEqual(items(held, pastes: [1000, 1170, 1340], first: 20, later: 30), all)
        // Edit > Paste with the mouse, twice in a row. The menu blinks before the app has it.
        let clicks: [(at: Int, Input)] = [1000, 1300, 1600, 1900].map { ($0, .click) }
        XCTAssertEqual(items(clicks, pastes: [1300, 1900], first: 100, later: 40), [[1, 1], [2, 2]])
        // The first paste in a Chrome that has just started, on a slow Mac: ⌘ is up and Tab pressed when it asks, and the page follows 300 ms later.
        let slow = paste(at: 1000, lead: 60) + tab(at: 1200) + paste(at: 1700, lead: 60) + tab(at: 1900) + paste(at: 2400, lead: 60)
        XCTAssertEqual(items(slow, pastes: [1000, 1700, 2400], first: 260, later: 300), all)
        // Slower still: 600 ms. Nobody goes on with ⌘ before the text is there, but some have not let go of it yet.
        for release in [110, 700] {
            let slower = [1000, 2100, 3200].flatMap { paste(at: $0, lead: 60, release: release) }
            XCTAssertEqual(items(slower, pastes: [1000, 2100, 3200], first: 205, later: 600), all)
        }
    }

    func testOnePasteMayAskForSeveralFormats() {
        var p = PastePromise(formats: ["text", "html"], at: 10)
        p.requested("html", signal(command: true, key: 0.02), at: 15)
        XCTAssertEqual(p.outcome, .pasted)
        p.requested("text", signal(key: 0.6), at: 15.6)
        XCTAssertEqual(p.outcome, .pasted)
    }

    func testAnAppThatReadsEveryChange() {
        var first = PastePromise(formats: ["text"], at: 10)
        first.requested("text", signal(command: true, key: 0.3), at: 10.2)
        XCTAssertEqual(first.outcome, .again)
        var second = PastePromise(formats: ["text"], at: 10.3, after: first)
        second.requested("text", signal(), at: 10.6)
        XCTAssertEqual(second.outcome, .unnoticed)
        // Pasted before the other app got to it.
        var pasted = PastePromise(formats: ["text"], at: 10.3, after: first)
        pasted.requested("text", signal(command: true, key: 0.02), at: 10.6)
        XCTAssertEqual(pasted.outcome, .pasted)
        // After a paste the count starts anew, also when the other app read something of the item before.
        var both = PastePromise(formats: ["text", "html"], at: 10.3, after: first)
        both.requested("html", signal(), at: 10.4)
        both.requested("text", signal(command: true, key: 0.02), at: 10.5)
        XCTAssertEqual(both.outcome, .pasted)
        var later = PastePromise(formats: ["text"], at: 10.6, after: both)
        later.requested("text", signal(), at: 10.7)
        XCTAssertEqual(later.outcome, .again)
        // An app that puts its own version of the item on the clipboard is one of them.
        var replaced = PastePromise(formats: ["text"], at: 10.8, after: later)
        replaced.read(at: 11)
        XCTAssertEqual(replaced.outcome, .unnoticed)
    }

    func testASingleLookIsNoReader() {
        // Somebody looked once, much later: the item is promised again as often as that happens.
        var p = PastePromise(formats: ["text"], at: 0)
        for n in 1...5 {
            let now = Double(n) * 60
            p.requested("text", signal(), at: now)
            XCTAssertEqual(p.outcome, .again)
            p = PastePromise(formats: ["text"], at: now + 0.1, after: p)
        }
        // Two quick reads have to follow each other.
        p.requested("text", signal(), at: 300.5)
        XCTAssertEqual(p.outcome, .again)
        p = PastePromise(formats: ["text"], at: 301, after: p)
        p.requested("text", signal(), at: 310)
        XCTAssertEqual(p.outcome, .again)
        p = PastePromise(formats: ["text"], at: 311, after: p)
        p.requested("text", signal(), at: 311.5)
        XCTAssertEqual(p.outcome, .again)
    }
}
