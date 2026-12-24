import Network
import XCTest
@testable import NearclipKit

/// What the share extension of the Mac app and the app say to each other (DESIGN.md §9.15).
final class ShareHandoverTests: XCTestCase {
    typealias Link = ShareHandover.Link
    typealias Request = ShareHandover.Request

    private let key = Data(repeating: 7, count: 32)
    private let state = ShareHandover.State(paused: nil, devices: [
        .init(id: newNearclipId(), name: "Pixel 9", symbol: "smartphone", status: "Connected", isOnline: true, isAble: true),
    ])

    /// The end of the extension and the end of the app, already talking.
    private struct Ends: Sendable { var share, app: ShareHandover.Channel; var state: ShareHandover.State; var link: Link }

    /// `before` runs when the link is there, before the app gets it.
    private func meet(before: @escaping @Sendable (Link) async -> Void = { _ in }) async throws -> Ends {
        let state = state, links = AsyncStream.makeStream(of: Link.self)
        async let offered = ShareHandover.offer(.text) { link, _ in links.continuation.yield(link) }
        var iterator = links.stream.makeAsyncIterator()
        let next = await iterator.next()
        let link = try XCTUnwrap(next)
        await before(link)
        let (app, kind) = try await ShareHandover.answer(link)
        XCTAssertEqual(kind, .text)
        try await app.send(.state(state))
        let (share, shown) = try await offered
        return Ends(share: share, app: app, state: shown, link: link)
    }

    private func blocking<T>(_ body: @escaping () async throws -> T) throws -> T {
        let done = DispatchSemaphore(value: 0)
        nonisolated(unsafe) var result: Result<T, Error>?
        nonisolated(unsafe) let body = body
        Task.detached {
            do { result = .success(try await body()) } catch { result = .failure(error) }
            done.signal()
        }
        XCTAssertEqual(done.wait(timeout: .now() + 40), .success, "it takes too long")
        return try XCTUnwrap(result).get()
    }

    private func fails(_ body: () async throws -> Void, _ what: String, file: StaticString = #filePath, line: UInt = #line) async {
        do { try await body(); XCTFail(what, file: file, line: line) } catch {}
    }

    // MARK: The link

    func testALinkComesBackAsItWas() throws {
        let link = Link(port: 51_234, key: Data((0..<32).map { UInt8($0 * 8 + 3) }))
        XCTAssertEqual(Link(link.url), link)
        XCTAssertTrue(Link.isMeant(by: link.url))
        XCTAssertTrue(link.url.absoluteString.hasPrefix("nearclip://share?port=51234&key="))
    }

    func testOnlyWholeLinksCount() throws {
        let good = key.base64EncodedString(), short = Data(count: 31).base64EncodedString()
        for bad in ["nearclip://share", "nearclip://share?port=50000", "nearclip://share?key=\(good)", "nearclip://share?port=0&key=\(good)",
                    "nearclip://share?port=70000&key=\(good)", "nearclip://share?port=-1&key=\(good)", "nearclip://share?port=50000&key=\(short)",
                    "nearclip://share?port=50000&key=not-a-key", "nearclip://share?port=50000&key=\(good)&file=/etc/hosts"] {
            let url = try XCTUnwrap(URL(string: bad))
            XCTAssertNil(Link(url), bad)
            XCTAssertTrue(Link.isMeant(by: url), "never taken for a pairing link: \(bad)")
        }
        XCTAssertNil(Link(ShareHandover.addDevice))
        XCTAssertTrue(Link.isMeant(by: ShareHandover.addDevice))
        for other in ["nearclip://pair?port=50000&key=\(good)", "https://share?port=50000&key=\(good)"] {
            let url = try XCTUnwrap(URL(string: other))
            XCTAssertNil(Link(url), other)
            XCTAssertFalse(Link.isMeant(by: url), other)
        }
    }

    // MARK: What is sent

    func testWhatARequestMayHave() {
        let text = Request.Part(.text, size: 5), html = Request.Part(.html, size: 9), rtf = Request.Part(.rtf, size: 9)
        let image = Request.Part(.image, size: 9), file = Request.Part(.file, size: 0, name: "Report.pdf")
        let good: [[Request.Part]] = [[text], [text, html], [text, rtf, html], [image], [file], Array(repeating: file, count: 20),
                                      [.init(.text, size: 4_194_304)], [.init(.file, size: 5_000_000_000, name: "한글 이름 (2).mov")]]
        for parts in good { XCTAssertTrue(Request(devices: nil, parts: parts).isValid, "\(parts)") }
        let bad: [[Request.Part]] = [[], [html], [text, text], [text, html, html], [text, image], [text, file], [image, image], [image, file], [file, text],
                                     Array(repeating: file, count: 21), [.init(.text, size: 0)], [.init(.text, size: 4_194_305)], [.init(.text, size: -1)],
                                     [text, .init(.html, size: 2_097_153)], [.init(.image, size: 1 << 40)], [.init(.file, size: -1, name: "a")],
                                     [.init(.file, size: .max, name: "a")]]
        for parts in bad { XCTAssertFalse(Request(devices: nil, parts: parts).isValid, "\(parts)") }
    }

    func testNamesStayInTheirFolder() {
        func isValid(_ name: String?) -> Bool { Request(devices: nil, parts: [.init(.file, size: 1, name: name)]).isValid }
        for name in ["a", ".zshrc", "..a", "a b.txt", String(repeating: "가", count: 85)] { XCTAssertTrue(isValid(name), name) }
        for name in ["", ".", "..", "/", "../a", "a/b", "/etc/hosts", "a/\u{301}b", "a\0b", String(repeating: "가", count: 86)] { XCTAssertFalse(isValid(name), name) }
        XCTAssertFalse(isValid(nil))
    }

    func testDevicesAreIds() {
        func isValid(_ devices: [String]?) -> Bool { Request(devices: devices, parts: [.init(.text, size: 1)]).isValid }
        XCTAssertTrue(isValid(nil))
        XCTAssertTrue(isValid([newNearclipId(), newNearclipId()]))
        XCTAssertFalse(isValid([]))
        XCTAssertFalse(isValid([newNearclipId(), "Pixel 9"]))
        XCTAssertFalse(isValid((0..<257).map { _ in newNearclipId() }))
    }

    // MARK: The connection

    func testHandingOver() throws {
        let state = state
        try blocking { [self] in
            let ends = try await meet()
            XCTAssertEqual(ends.state, state)
            // More than one frame, and an empty file between two others.
            let first = Data((0..<2_500_000).map { UInt8(truncatingIfNeeded: $0 &* 31) }), last = Data("end".utf8)
            let request = Request(devices: [state.devices[0].id], parts: [.init(.file, size: Int64(first.count), name: "a"), .init(.file, size: 0, name: "b"),
                                                                         .init(.file, size: 3, name: "c")])
            async let sending: Void = {
                try await ends.share.send(.send(request))
                for data in [first, Data(), last] {
                    var rest = data[...]
                    try await ends.share.send(Int64(data.count)) { count in
                        defer { rest = rest.dropFirst(count) }
                        return Data(rest.prefix(count))
                    }
                }
            }()
            let message = try await ends.app.message()
            XCTAssertEqual(message, .send(request))
            // The state changes in the meantime.
            let paused = ShareHandover.State(paused: "Syncing paused", devices: [])
            try await ends.app.send(.state(paused))
            for (part, data) in zip(request.parts, [first, Data(), last]) {
                var got = Data()
                try await ends.app.receive(part.size) { got.append($0) }
                XCTAssertTrue(got == data)
            }
            try await sending
            try await ends.app.send(.sent(nil))
            try await ends.app.send(.sent("Already on your devices"))
            let one = try await ends.share.message(), two = try await ends.share.message(), three = try await ends.share.message()
            XCTAssertEqual(one, .state(paused))
            XCTAssertEqual(two, .sent(nil))
            XCTAssertEqual(three, .sent("Already on your devices"))
            // Closing the window ends it for the app too.
            ends.share.close()
            await fails({ _ = try await ends.app.message() }, "nobody is there any more")
        }
    }

    func testOnlyTheKeyOpensIt() throws {
        try blocking { [self] in
            // Somebody else calls first, with a key of his own. He learns nothing, and the app still gets through.
            let ends = try await meet { link in
                let stranger = try? await ShareHandover.answer(Link(port: link.port, key: Data(repeating: 1, count: 32)))
                XCTAssertNil(stranger)
            }
            XCTAssertEqual(ends.state, state)
            // The link was good for one time.
            let again = try? await ShareHandover.answer(ends.link)
            XCTAssertNil(again)
        }
    }

    func testNobodyAnswers() throws {
        let start = Date()
        try blocking { [self] in
            await fails({ _ = try await ShareHandover.offer(.files) { _, failed in failed() } }, "the app could not be opened")
            await fails({ _ = try await ShareHandover.offer(.files, patience: 0.5) { _, _ in } }, "the app never came")
        }
        XCTAssertTrue(Date().timeIntervalSince(start) < 5)
    }

    func testNothingBeyondWhatWasSaid() throws {
        try blocking { [self] in
            // More bytes than the part has.
            let more = try await meet()
            try await more.share.send(10) { _ in Data(count: 10) }
            await fails({ try await more.app.receive(4) { _ in } }, "too much")
            // A file that got shorter while it was read.
            let less = try await meet()
            await fails({ try await less.share.send(10) { _ in Data() } }, "too little")
            // Bytes where a message belongs.
            let other = try await meet()
            try await other.share.send(4) { _ in Data("oops".utf8) }
            await fails({ _ = try await other.app.message() }, "no message")
        }
    }

    /// Whatever a stranger writes, it ends there.
    func testBytesFromAStranger() throws {
        for bytes in [Data([0xFF, 0xFF, 0xFF, 0xFF]), Data([0, 0, 0, 0]), Data([0, 0, 0, 15]) + Data(count: 15), Data([0, 0, 0, 40]) + Data(count: 40)] {
            try blocking { [self] in
                let ends = try await meet { link in
                    let stranger = NWConnection(host: "127.0.0.1", port: NWEndpoint.Port(rawValue: link.port)!, using: .tcp)
                    stranger.start(queue: .global())
                    await withCheckedContinuation { done in stranger.send(content: bytes, completion: .contentProcessed { _ in done.resume() }) }
                }
                XCTAssertEqual(ends.state, state)
            }
        }
    }
}
