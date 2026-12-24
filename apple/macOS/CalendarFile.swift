import AppKit

/// "Add to calendar": the event as a file for the calendar app, which asks where to save it (DESIGN.md §8.1).
enum CalendarFile {
    @MainActor
    static func open(_ event: EventDraft) {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-event-" + UUID().uuidString, isDirectory: true)
        let file = folder.appendingPathComponent("Nearclip.ics")
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            try Data(text(event).utf8).write(to: file)
            NSWorkspace.shared.open(file)
        } catch {
            NSSound.beep()
        }
    }

    /// RFC 5545. Times carry no zone: a time in a text means the time here.
    static func text(_ event: EventDraft, now: Date = Date()) -> String {
        func stamp(_ date: Date, _ format: String, utc: Bool = false) -> String {
            let f = DateFormatter()
            f.locale = Locale(identifier: "en_US_POSIX")
            f.calendar = Calendar(identifier: .gregorian)
            if utc { f.timeZone = TimeZone(identifier: "UTC") }
            f.dateFormat = format
            return f.string(from: date)
        }
        let time = event.allDay ? "yyyyMMdd" : "yyyyMMdd'T'HHmmss"
        let kind = event.allDay ? ";VALUE=DATE:" : ":"
        let summary = event.title.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: ";", with: "\\;")
            .replacingOccurrences(of: ",", with: "\\,").components(separatedBy: .newlines).joined(separator: " ")
        let lines = ["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//ivLis Studio//Nearclip//EN", "BEGIN:VEVENT",
                     "UID:" + UUID().uuidString, "DTSTAMP:" + stamp(now, "yyyyMMdd'T'HHmmss'Z'", utc: true),
                     "DTSTART" + kind + stamp(event.start, time), "DTEND" + kind + stamp(event.end, time),
                     "SUMMARY:" + summary, "END:VEVENT", "END:VCALENDAR"]
        return lines.map(fold).joined(separator: "\r\n") + "\r\n"
    }

    /// Lines have at most 75 bytes; longer ones go on after a line break and a space.
    private static func fold(_ line: String) -> String {
        var out = "", count = 0
        for c in line {
            let n = String(c).utf8.count
            if count + n > 73 {
                out += "\r\n "
                count = 1
            }
            out.append(c)
            count += n
        }
        return out
    }
}
