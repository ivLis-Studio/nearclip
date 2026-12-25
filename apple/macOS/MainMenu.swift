import AppKit

/// A menu bar app shows no menus, but ⌘C, ⌘V, ⌘Z and the like only work in text fields when a menu has them: the search, names,
/// snippets and the password of a backup.
@MainActor
enum MainMenu {
    static func install() {
        let bar = NSMenu()
        func menu(_ items: [(Selector, String, NSEvent.ModifierFlags)]) {
            let menu = NSMenu()
            for (action, key, flags) in items {
                let item = NSMenuItem(title: "", action: action, keyEquivalent: key)
                item.keyEquivalentModifierMask = flags
                menu.addItem(item)
            }
            let entry = NSMenuItem()
            entry.submenu = menu
            bar.addItem(entry)
        }
        menu([(Selector(("undo:")), "z", .command), (Selector(("redo:")), "z", [.command, .shift]),
              (#selector(NSText.cut(_:)), "x", .command), (#selector(NSText.copy(_:)), "c", .command), (#selector(NSText.paste(_:)), "v", .command),
              (#selector(NSText.selectAll(_:)), "a", .command)])
        menu([(#selector(NSWindow.performClose(_:)), "w", .command), (#selector(NSWindow.performMiniaturize(_:)), "m", .command)])
        NSApp.mainMenu = bar
    }
}
