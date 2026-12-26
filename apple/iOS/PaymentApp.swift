import NearclipKit
import UIKit

/// An app that sends money to an account at a Korean bank (DESIGN.md §12.6, PROTOCOL.md §17.1).
enum PaymentApp: CaseIterable {
    case toss, kakaoPay

    var name: String {
        switch self {
        case .toss: return String(localized: "Toss")
        case .kakaoPay: return String(localized: "KakaoPay")
        }
    }

    /// Info.plist has these schemes too, or the system does not tell.
    @MainActor
    var isInstalled: Bool {
        #if DEBUG
        // A simulator has neither of them.
        if ProcessInfo.processInfo.environment["NC_PAY"] != nil { return true }
        #endif
        return URL(string: self == .toss ? "supertoss://" : "kakaotalk://").map(UIApplication.shared.canOpenURL) ?? false
    }

    /// Opens it with the bank and the number filled in.
    func link(to account: BankAccount) -> URL? { self == .toss ? account.tossLink : account.kakaoPayLink }
}

extension AppModel {
    /// The number is on the clipboard of this phone as well, for the day when the app changes its links.
    func pay(_ account: BankAccount, with app: PaymentApp) {
        copyHere(account.digits)
        guard let link = app.link(to: account) else { return }
        UIApplication.shared.open(link) { [weak self] opened in
            if !opened { self?.show(String(localized: "Couldn’t open \(app.name). The account number is copied."), symbol: "exclamationmark.circle", tone: .warning) }
        }
    }
}
