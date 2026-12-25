import Foundation

/// What the devices of a group call themselves over Bluetooth (PROTOCOL.md §16.10; spec/devices.py is the reference). It changes every day, so that
/// nobody can follow a device by it.
public enum NearbyNames {
    public static func day(_ now: Int64 = nowMs()) -> Int64 { now / 86_400_000 }

    /// The UUID of the service that all of them offer.
    static func service(_ groupKey: Data, day: Int64) -> UUID {
        var b = [UInt8](NCCrypto.derive(groupKey, "nearby-\(day)", 16))
        b[6] = b[6] & 0x0F | 0x40
        b[8] = b[8] & 0x3F | 0x80
        return UUID(uuid: (b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7], b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]))
    }

    /// What one of them adds, so that the others know which one it is.
    static func tag(_ groupKey: Data, day: Int64, device: String) -> String { Hex.encode(NCCrypto.derive(groupKey, "nearby-\(day)-\(device)", 4)) }
}
