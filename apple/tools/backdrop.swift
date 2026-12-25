// backdrop <RRGGBB>: lies over the wallpaper of all displays in one color, for as long as it runs. For store_screens_mac.py: what is see-through looks as it does over a calm desktop.
// backdrop cut <picture> <window alone> <result>: gives the picture of a window, taken with what is behind it, the outline of the window alone.
import AppKit
import ImageIO
import UniformTypeIdentifiers

func image(_ path: String) -> CGImage {
    guard let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil), let image = CGImageSourceCreateImageAtIndex(source, 0, nil) else { fatalError("no picture \(path)") }
    return image
}

func pixels(_ image: CGImage, width: Int, height: Int) -> [UInt8] {
    var data = [UInt8](repeating: 0, count: width * height * 4)
    data.withUnsafeMutableBytes { bytes in
        let context = CGContext(data: bytes.baseAddress, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
    }
    return data
}

let arguments = Array(CommandLine.arguments.dropFirst())
if arguments.first == "cut" {
    let picture = image(arguments[1]), width = picture.width, height = picture.height
    var colors = pixels(picture, width: width, height: height)
    let outline = pixels(image(arguments[2]), width: width, height: height)
    // The middle of a see-through window may not be opaque in its own picture. It is here: only the edge counts.
    let inside = max(1, Int(outline[(height / 2 * width + width / 2) * 4 + 3]))
    for at in stride(from: 0, to: colors.count, by: 4) {
        let alpha = min(255, Int(outline[at + 3]) * 255 / inside)
        for channel in 0..<3 { colors[at + channel] = UInt8(Int(colors[at + channel]) * alpha / 255) }
        colors[at + 3] = UInt8(alpha)
    }
    let context = CGContext(data: &colors, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    let result = CGImageDestinationCreateWithURL(URL(fileURLWithPath: arguments[3]) as CFURL, UTType.png.identifier as CFString, 1, nil)!
    CGImageDestinationAddImage(result, context.makeImage()!, nil)
    exit(CGImageDestinationFinalize(result) ? 0 : 1)
}

let value = Int(arguments.first ?? "F2F1EC", radix: 16) ?? 0xF2F1EC
let color = NSColor(srgbRed: CGFloat(value >> 16 & 255) / 255, green: CGFloat(value >> 8 & 255) / 255, blue: CGFloat(value & 255) / 255, alpha: 1)
let app = NSApplication.shared
app.setActivationPolicy(.accessory)
let windows = NSScreen.screens.map { screen in
    let window = NSWindow(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
    window.level = NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) + 1)
    window.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
    window.backgroundColor = color
    window.ignoresMouseEvents = true
    window.orderFrontRegardless()
    return window
}
app.run()
