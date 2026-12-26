// The desktop of a Mac for mac_ci.py: windows, what Accessibility says about them, real keys and mouse input, the clipboard, and
// pictures to copy. Takes one command per line and answers it with one line, both JSON.
//   mac_desktop            serves commands
//   mac_desktop reader     a program that reads the clipboard after every change, as clipboard managers do
//   mac_desktop share <extension> [text <text> | file <path>...]
//                          a program that shares this with one share extension, as from its Share menu, and prints how that ended
//                          (the size of its window is in WINDOW, "560x440"; with LOSES the first window of the extension does not come, because the program is
//                          "deaf" to it or "busy", and a button in its own window says how that ended, and then shares again)
import AppKit
import ApplicationServices
import Carbon.HIToolbox
import CoreImage

typealias Fields = [String: Any]

struct Refusal: Error {
    let reason: String
    init(_ reason: String) { self.reason = reason }
}

/// Keys, mouse and clipboard belong to whoever sits at a Mac. Only at a CI runner that is nobody.
func needRunner() throws {
    if ProcessInfo.processInfo.environment["CI"] == nil { throw Refusal("real input and the real clipboard are for CI runners only") }
}

func pause(_ seconds: Double) { usleep(UInt32(seconds * 1_000_000)) }

// MARK: Windows

/// Everything on the screen, front to back.
func windows() -> [Fields] {
    let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [Fields] ?? []
    return list.map { w in
        let b = w[kCGWindowBounds as String] as? [String: Double] ?? [:]
        return ["id": w[kCGWindowNumber as String] ?? 0, "pid": w[kCGWindowOwnerPID as String] ?? 0, "app": w[kCGWindowOwnerName as String] ?? "",
                "title": w[kCGWindowName as String] ?? "", "layer": w[kCGWindowLayer as String] ?? 0, "alpha": w[kCGWindowAlpha as String] ?? 1,
                "rect": [b["X"] ?? 0, b["Y"] ?? 0, b["Width"] ?? 0, b["Height"] ?? 0]]
    }
}

// MARK: Accessibility

/// The controls of the last listings by their numbers, with which a command names them.
var listed: [Int: AXUIElement] = [:]
var lastNumber = 0

let attributes = [kAXRoleAttribute, kAXSubroleAttribute, kAXIdentifierAttribute, kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute, kAXHelpAttribute,
                  kAXEnabledAttribute, kAXFocusedAttribute, kAXSelectedAttribute, kAXPositionAttribute, kAXSizeAttribute, kAXChildrenAttribute]

/// A control and everything in it, in the order of the tree. The menu bar of an app has hundreds of entries, so it only comes when it is asked for.
func list(_ element: AXUIElement, depth: Int, menuBar: Bool, into out: inout [Fields]) {
    var answer: CFArray?
    guard depth < 80, out.count < 6000, AXUIElementCopyMultipleAttributeValues(element, attributes as CFArray, AXCopyMultipleAttributeOptions(), &answer) == .success,
          let values = answer as? [AnyObject], values.count == attributes.count else { return }
    func text(_ i: Int) -> String { values[i] as? String ?? (values[i] as? NSNumber)?.stringValue ?? "" }
    func flag(_ i: Int) -> Bool { (values[i] as? NSNumber)?.boolValue ?? false }
    var place = CGPoint.zero, size = CGSize.zero
    if CFGetTypeID(values[10]) == AXValueGetTypeID() { AXValueGetValue(values[10] as! AXValue, .cgPoint, &place) }
    if CFGetTypeID(values[11]) == AXValueGetTypeID() { AXValueGetValue(values[11] as! AXValue, .cgSize, &size) }
    let role = text(0)
    if role == kAXMenuBarRole && !menuBar { return }
    lastNumber += 1
    listed[lastNumber] = element
    out.append(["n": lastNumber, "depth": depth, "role": role.replacingOccurrences(of: "AX", with: ""), "kind": text(1).replacingOccurrences(of: "AX", with: ""), "id": text(2),
                "title": text(3), "label": text(4), "value": text(5), "help": text(6), "enabled": flag(7), "focused": flag(8), "selected": flag(9),
                // What a list has not laid out yet can be infinitely far away, which JSON does not know.
                "rect": [place.x, place.y, size.width, size.height].map { $0.isFinite ? $0 : -1 }])
    for child in values[12] as? [AXUIElement] ?? [] { list(child, depth: depth + 1, menuBar: menuBar, into: &out) }
}

func elements(_ pid: pid_t, menuBar: Bool) -> [Fields] {
    let app = AXUIElementCreateApplication(pid)
    var out: [Fields] = []
    if listed.count > 100_000 { listed = listed.filter { $0.key > lastNumber - 20_000 } }
    list(app, depth: 0, menuBar: menuBar, into: &out)
    // The icon in the menu bar with its menu.
    var extras: AnyObject?
    if AXUIElementCopyAttributeValue(app, "AXExtrasMenuBar" as CFString, &extras) == .success, let extras { list(extras as! AXUIElement, depth: 1, menuBar: true, into: &out) }
    return out
}

func control(_ command: Fields) throws -> AXUIElement {
    guard let element = (command["n"] as? Int).flatMap({ listed[$0] }) else { throw Refusal("no such control") }
    return element
}

/// Without the mouse. What opens a menu gets no answer before the menu is closed again, so this does not wait for long. And some
/// controls answer that they failed although they did it: only what shows afterwards tells.
func perform(_ action: String, on element: AXUIElement) throws {
    AXUIElementSetMessagingTimeout(element, 0.3)
    defer { AXUIElementSetMessagingTimeout(element, 0) }
    let error = AXUIElementPerformAction(element, action as CFString)
    guard [.success, .cannotComplete, .failure].contains(error) else { throw Refusal("\(action) is not possible (\(error.rawValue))") }
}

func set(_ attribute: String, _ value: Any, of element: AXUIElement) throws {
    var value = value as CFTypeRef
    if attribute == kAXSizeAttribute, let sides = value as? [Double], sides.count == 2 {
        var size = CGSize(width: sides[0], height: sides[1])
        value = AXValueCreate(.cgSize, &size) ?? value
    }
    if attribute == kAXPositionAttribute, let place = value as? [Double], place.count == 2 {
        var point = CGPoint(x: place[0], y: place[1])
        value = AXValueCreate(.cgPoint, &point) ?? value
    }
    let error = AXUIElementSetAttributeValue(element, attribute as CFString, value)
    guard error == .success else { throw Refusal("\(attribute) cannot be set (\(error.rawValue))") }
}

// MARK: Keys and mouse

let source = CGEventSource(stateID: .hidSystemState)

let keyCodes: [String: Int] = [
    "return": kVK_Return, "tab": kVK_Tab, "space": kVK_Space, "esc": kVK_Escape, "delete": kVK_Delete, "left": kVK_LeftArrow, "right": kVK_RightArrow, "up": kVK_UpArrow,
    "down": kVK_DownArrow, "0": kVK_ANSI_0, "1": kVK_ANSI_1, "2": kVK_ANSI_2, "=": kVK_ANSI_Equal, "-": kVK_ANSI_Minus, "a": kVK_ANSI_A, "c": kVK_ANSI_C, "k": kVK_ANSI_K,
    "m": kVK_ANSI_M, "n": kVK_ANSI_N, "q": kVK_ANSI_Q, "r": kVK_ANSI_R, "v": kVK_ANSI_V, "w": kVK_ANSI_W, "z": kVK_ANSI_Z,
]
let modifierKeys: [(name: String, code: Int, flag: CGEventFlags)] = [("ctrl", kVK_Control, .maskControl), ("opt", kVK_Option, .maskAlternate), ("shift", kVK_Shift, .maskShift),
                                                                     ("cmd", kVK_Command, .maskCommand)]

/// Modifier keys that stay down over several commands.
var kept: CGEventFlags = []

func keep(_ names: [String]) {
    for key in modifierKeys where names.contains(key.name) != kept.contains(key.flag) {
        let isDown = names.contains(key.name)
        if isDown { kept.insert(key.flag) } else { kept.remove(key.flag) }
        post(key.code, isDown, [])
        pause(0.03)
    }
}

func post(_ code: Int, _ down: Bool, _ flags: CGEventFlags) {
    let event = CGEvent(keyboardEventSource: source, virtualKey: CGKeyCode(code), keyDown: down), flags = flags.union(kept)
    // Arrow keys bring these along on a real keyboard.
    event?.flags = (kVK_LeftArrow...kVK_UpArrow).contains(code) ? flags.union([.maskSecondaryFn, .maskNumericPad]) : flags
    event?.post(tap: .cghidEventTap)
}

/// Does something while modifier keys ("ctrl", "cmd") are held down, `lead` seconds after the last of them went down.
func holding(_ names: [String], lead: Double = 0.05, _ work: (CGEventFlags) throws -> Void) rethrows {
    let held = modifierKeys.filter { names.contains($0.name) }
    var flags: CGEventFlags = []
    for key in held {
        flags.insert(key.flag)
        post(key.code, true, flags)
        pause(key.name == held.last?.name ? lead : 0.015)
    }
    defer {
        for key in held.reversed() {
            flags.remove(key.flag)
            post(key.code, false, flags)
            pause(0.01)
        }
    }
    try work(flags)
}

/// "cmd+shift+v", or "cmd+v+v" for V twice with ⌘ held down.
func press(_ chord: String, gap: Double, lead: Double) throws {
    let parts = chord.split(separator: "+").map(String.init), modifiers = parts.filter { part in modifierKeys.contains { $0.name == part } }
    let codes = parts.dropFirst(modifiers.count).compactMap { keyCodes[$0] }
    guard !codes.isEmpty, codes.count + modifiers.count == parts.count else { throw Refusal("no key \(chord)") }
    holding(modifiers, lead: lead) { flags in
        for (n, code) in codes.enumerated() {
            if n > 0 { pause(gap) }
            post(code, true, flags)
            pause(0.05)
            post(code, false, flags)
            pause(0.01)
        }
    }
}

func type(_ text: String) {
    for letter in text {
        let units = Array(String(letter).utf16)
        for down in [true, false] {
            let event = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: down)
            event?.flags = []
            event?.keyboardSetUnicodeString(stringLength: units.count, unicodeString: units)
            event?.post(tap: .cghidEventTap)
        }
        pause(0.015)
    }
}

func mouse(_ type: CGEventType, _ at: CGPoint, _ button: CGMouseButton = .left, clicks: Int = 1, _ flags: CGEventFlags = []) {
    let event = CGEvent(mouseEventSource: source, mouseType: type, mouseCursorPosition: at, mouseButton: button)
    event?.setIntegerValueField(.mouseEventClickState, value: Int64(clicks))
    event?.flags = flags
    event?.post(tap: .cghidEventTap)
}

func click(_ at: CGPoint, right: Bool, count: Int, _ held: [String]) {
    mouse(.mouseMoved, at)
    pause(0.08)
    holding(held) { flags in
        for n in 1...count {
            mouse(right ? .rightMouseDown : .leftMouseDown, at, right ? .right : .left, clicks: n, flags)
            pause(0.05)
            mouse(right ? .rightMouseUp : .leftMouseUp, at, right ? .right : .left, clicks: n, flags)
            pause(0.05)
        }
    }
}

/// In small steps, like a hand, with a rest at each place and before letting go.
func drag(_ from: CGPoint, _ way: [CGPoint], rest: TimeInterval) {
    mouse(.mouseMoved, from)
    pause(0.15)
    mouse(.leftMouseDown, from)
    pause(0.1)
    var at = from
    for to in way {
        for step in 1...25 {
            let part = Double(step) / 25
            mouse(.leftMouseDragged, CGPoint(x: at.x + (to.x - at.x) * part, y: at.y + (to.y - at.y) * part))
            pause(0.02)
        }
        at = to
        pause(rest)
    }
    mouse(.leftMouseUp, at)
}

/// Turns an input method on and uses it. Which one it was before, or nil when the system does not let it.
func useInput(_ wanted: String) -> String? {
    func id(_ source: TISInputSource) -> String? { TISGetInputSourceProperty(source, kTISPropertyInputSourceID).map { Unmanaged<CFString>.fromOpaque($0).takeUnretainedValue() as String } }
    let before = TISCopyCurrentKeyboardInputSource().flatMap { id($0.takeRetainedValue()) }
    func find(_ id: String) -> TISInputSource? {
        (TISCreateInputSourceList([kTISPropertyInputSourceID: id] as CFDictionary, true)?.takeRetainedValue() as? [TISInputSource])?.first
    }
    // A mode only comes with the input method it belongs to.
    if let method = find(wanted.split(separator: ".").dropLast().joined(separator: ".")) { TISEnableInputSource(method) }
    guard let source = find(wanted), TISEnableInputSource(source) == noErr, TISSelectInputSource(source) == noErr else { return nil }
    return before
}

// MARK: Clipboard

/// The clipboard with this name, or the real one.
func board(_ command: Fields) throws -> NSPasteboard {
    if let name = command["board"] as? String { return NSPasteboard(name: NSPasteboard.Name(name)) }
    try needRunner()
    return .general
}

/// How often it changed and what there is. Only `read` asks for the content, which a list of "Paste in order" notices.
func contents(_ pb: NSPasteboard, read: Bool) -> Fields {
    var out: Fields = ["change": pb.changeCount, "types": (pb.types ?? []).map(\.rawValue)]
    guard read else { return out }
    if let text = pb.string(forType: .string) { out["text"] = text }
    if let html = pb.string(forType: .html) { out["html"] = html }
    if let image = pb.data(forType: .png).flatMap(NSBitmapImageRep.init(data:)) { out["image"] = [image.pixelsWide, image.pixelsHigh] }
    return out
}

/// Copies like an app does. `concealed` is how password managers mark what nobody should keep (nspasteboard.org).
func copy(_ command: Fields, to pb: NSPasteboard) throws {
    pb.clearContents()
    if let files = command["files"] as? [String] {
        pb.writeObjects(files.map { NSURL(fileURLWithPath: $0) })
        return
    }
    let item = NSPasteboardItem()
    if let text = command["text"] as? String { item.setString(text, forType: .string) }
    if let html = command["html"] as? String { item.setString(html, forType: .html) }
    if let path = command["image"] as? String { item.setData(try Data(contentsOf: URL(fileURLWithPath: path)), forType: .png) }
    if command["concealed"] as? Bool == true { item.setData(Data(), forType: NSPasteboard.PasteboardType("org.nspasteboard.ConcealedType")) }
    pb.writeObjects([item])
}

// MARK: Sharing

/// A program with a window that shares something.
final class Sharing: NSObject, NSApplicationDelegate, NSSharingServiceDelegate {
    private let window: NSWindow
    private let service: NSSharingService
    private let items: [Any]
    /// Only with LOSES, and until the first window is given up.
    private var button: NSButton?, isFirst = true

    init(_ arguments: [String]) {
        guard let service = arguments.first.flatMap({ NSSharingService(named: NSSharingService.Name($0)) }) else { Self.end("not there") }
        self.service = service
        items = arguments.dropFirst(2).map { arguments[1] == "file" ? URL(fileURLWithPath: $0) as Any : $0 }
        if items.isEmpty { Self.end("there: \(service.title)") }
        let sides = (ProcessInfo.processInfo.environment["WINDOW"] ?? "560x440").split(separator: "x").compactMap { Double($0) }
        window = NSWindow(contentRect: NSRect(x: 230, y: 180, width: sides[0], height: sides[1]), styleMask: [.titled], backing: .buffered, defer: false)
        super.init()
        service.delegate = self
    }

    static func end(_ how: String) -> Never {
        print(how)
        exit(0)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        guard service.canPerform(withItems: items) else { Self.end("not for this") }
        window.title = "Another program"
        if let how = ProcessInfo.processInfo.environment["LOSES"] {
            guard loseWindow(how) else { Self.end("it cannot lose a window here") }
            let button = NSButton(title: "sharing", target: self, action: #selector(press))
            button.frame = NSRect(x: 180, y: 40, width: 200, height: 32)
            button.setAccessibilityIdentifier("again")
            window.contentView?.addSubview(button)
            self.button = button
        }
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        service.perform(withItems: items)
    }

    @objc private func press() {
        if isFirst { button?.title = "clicked" } else { service.perform(withItems: items) }
    }

    func sharingService(_ service: NSSharingService, sourceWindowForShareItems items: [Any], sharingContentScope: UnsafeMutablePointer<NSSharingService.SharingContentScope>) -> NSWindow? {
        window
    }

    func sharingService(_ service: NSSharingService, didShareItems items: [Any]) { Self.end("shared") }

    func sharingService(_ service: NSSharingService, didFailToShareItems items: [Any], error: Error) {
        let how = "not shared: \((error as NSError).code)"
        guard let button, isFirst else { Self.end(how) }
        isFirst = false
        button.title = how
    }
}

/// Now and then macOS opens the window of an extension, but the program never gets it: ViewBridge says that it is there before it has noted whom to tell. This does
/// it on purpose, for the first window. A "deaf" program is never told, and a "busy" one has no time for it until the extension has given up.
func loseWindow(_ how: String) -> Bool {
    dlopen("/System/Library/PrivateFrameworks/ViewBridge.framework/ViewBridge", RTLD_NOW)
    let name = NSSelectorFromString("viewDidAdvanceToRunPhase:")
    guard let method = NSClassFromString("NSRemoteViewControllerAuxiliary").flatMap({ class_getInstanceMethod($0, name) }) else { return false }
    let original = method_getImplementation(method)
    let instead: @convention(block) (AnyObject, AnyObject) -> Void = { object, view in
        method_setImplementation(method, original)
        guard how == "busy" else { return }
        pause(8)
        unsafeBitCast(original, to: (@convention(c) (AnyObject, Selector, AnyObject) -> Void).self)(object, name, view)
    }
    method_setImplementation(method, imp_implementationWithBlock(instead))
    return true
}

// MARK: Pictures

/// A white picture with lines of text, or with a QR code.
func draw(_ command: Fields) throws {
    guard let path = command["path"] as? String, let width = command["width"] as? Int, let height = command["height"] as? Int,
          let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: width, pixelsHigh: height, bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                     colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else { throw Refusal("no picture") }
    let whole = NSRect(x: 0, y: 0, width: width, height: height)
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    NSColor.white.setFill()
    whole.fill()
    if let text = command["code"] as? String, let filter = CIFilter(name: "CIQRCodeGenerator", parameters: ["inputMessage": Data(text.utf8)]), let code = filter.outputImage {
        let side = min(whole.width, whole.height) * 0.7
        NSGraphicsContext.current?.imageInterpolation = .none
        NSCIImageRep(ciImage: code).draw(in: NSRect(x: whole.midX - side / 2, y: whole.midY - side / 2, width: side, height: side))
    }
    let lines = command["lines"] as? [String] ?? [], step = whole.height / CGFloat(lines.count + 1)
    for (i, line) in lines.enumerated() {
        (line as NSString).draw(at: NSPoint(x: 40, y: whole.height - step * CGFloat(i + 1) - 10), withAttributes: [.font: NSFont.systemFont(ofSize: 40), .foregroundColor: NSColor.black])
    }
    NSGraphicsContext.current = nil
    guard let png = rep.representation(using: .png, properties: [:]) else { throw Refusal("no picture") }
    try png.write(to: URL(fileURLWithPath: path))
}

// MARK: Commands

func answer(_ command: Fields) throws -> Any {
    func point(_ key: String) throws -> CGPoint {
        guard let p = command[key] as? [Double], p.count == 2 else { throw Refusal("no point \(key)") }
        return CGPoint(x: p[0], y: p[1])
    }
    func word(_ key: String) throws -> String {
        guard let text = command[key] as? String else { throw Refusal("no \(key)") }
        return text
    }
    let pid = pid_t(command["pid"] as? Int ?? 0), held = command["holding"] as? [String] ?? []
    let action = try word("do")
    if ["keys", "keep", "type", "move", "click", "drag", "scroll", "input"].contains(action) { try needRunner() }
    switch action {
    case "state":
        let screen = NSScreen.screens.first, frame = screen?.frame ?? .zero, front = NSWorkspace.shared.frontmostApplication
        var out: Fields = ["screen": [frame.width, frame.height], "scale": screen?.backingScaleFactor ?? 1, "trusted": AXIsProcessTrusted(), "capture": CGPreflightScreenCaptureAccess(),
                           "front": front?.localizedName ?? "", "frontPid": front.map { Int($0.processIdentifier) } ?? 0]
        if #available(macOS 15.4, *) { out["clipboardAccess"] = NSPasteboard.general.accessBehavior.rawValue }
        return out
    case "windows": return windows()
    case "elements": return elements(pid, menuBar: command["menuBar"] as? Bool ?? false)
    case "act": try perform(try word("action"), on: control(command))
    case "set": try set(try word("attribute"), command["to"] ?? "", of: control(command))
    // An app that has just started may not listen yet.
    case "front": try? set(kAXFrontmostAttribute, true, of: AXUIElementCreateApplication(pid))
    case "running": return NSRunningApplication.runningApplications(withBundleIdentifier: try word("bundle")).map { Int($0.processIdentifier) }
    case "quit": return NSRunningApplication(processIdentifier: pid)?.terminate() ?? false
    case "keys":
        let gap = command["gap"] as? Double ?? 0.12
        for chord in command["chords"] as? [String] ?? [] {
            try press(chord, gap: gap, lead: command["lead"] as? Double ?? 0.05)
            pause(gap)
        }
    case "keep": keep(held)
    case "type": type(try word("text"))
    case "move": mouse(.mouseMoved, try point("at"))
    case "click": click(try point("at"), right: command["right"] as? Bool ?? false, count: command["count"] as? Int ?? 1, held)
    case "drag":
        drag(try point("at"), try (command["way"] as? [[Double]])?.map { CGPoint(x: $0[0], y: $0[1]) } ?? [point("to")], rest: command["rest"] as? Double ?? 0.3)
    case "input": return useInput(try word("id")) ?? NSNull()
    case "scroll":
        mouse(.mouseMoved, try point("at"))
        CGEvent(scrollWheelEvent2Source: source, units: .line, wheelCount: 1, wheel1: Int32(command["lines"] as? Int ?? 0), wheel2: 0, wheel3: 0)?.post(tap: .cghidEventTap)
    case "clipboard": return contents(try board(command), read: command["read"] as? Bool ?? false)
    case "copy": try copy(command, to: board(command))
    case "draw": try draw(command)
    default: throw Refusal("no command \(action)")
    }
    return true
}

func serve(_ line: String) {
    var out: Fields
    let command = (try? JSONSerialization.jsonObject(with: Data(line.utf8))) as? Fields ?? [:]
    do {
        out = ["ok": try answer(command)]
    } catch {
        out = ["error": (error as? Refusal)?.reason ?? "\(error)"]
    }
    // Whoever gave up waiting for an answer must not take it for the next one.
    out["number"] = command["number"]
    let data = (try? JSONSerialization.data(withJSONObject: out)) ?? Data(#"{"error":"no answer"}"#.utf8)
    FileHandle.standardOutput.write(data + Data("\n".utf8))
}

switch CommandLine.arguments.dropFirst().first {
case "reader":
    try needRunner()
    var known = NSPasteboard.general.changeCount
    Timer.scheduledTimer(withTimeInterval: 0.3, repeats: true) { _ in
        guard NSPasteboard.general.changeCount != known else { return }
        known = NSPasteboard.general.changeCount
        print("read:", NSPasteboard.general.string(forType: .string) ?? "nothing")
        fflush(stdout)
    }
case "share":
    try needRunner()
    let app = NSApplication.shared, sharing = Sharing(Array(CommandLine.arguments.dropFirst(2)))
    app.setActivationPolicy(.regular)
    app.delegate = sharing
    app.run()
default:
    // An app that is busy must not hold everything up.
    AXUIElementSetMessagingTimeout(AXUIElementCreateSystemWide(), 1)
    Thread.detachNewThread {
        while let line = readLine() { DispatchQueue.main.sync { serve(line) } }
        exit(0)
    }
}
// Which app is in front is only kept up to date while this runs.
RunLoop.main.run()
