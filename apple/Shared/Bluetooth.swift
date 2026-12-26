import CoreBluetooth
import NearclipKit
import Observation
import SwiftUI

/// "Nearby over Bluetooth" (PROTOCOL.md §16.10, DESIGN.md §11.12). Nothing of it exists until the user turns it on: the system asks for the permission as soon as somebody
/// looks at Bluetooth.
@MainActor
@Observable
final class NearbyDevices {
    enum Problem { case off, denied, unsupported }

    /// What keeps it from working.
    private(set) var problem: Problem?
    @ObservationIgnored private let node: NearclipNode
    @ObservationIgnored private var radio: BluetoothRadio?

    init(node: NearclipNode) { self.node = node }

    /// While it is on and, on a phone, while the app is open.
    func run(_ isOn: Bool) {
        guard isOn != (radio != nil) else { return }
        radio?.stop()
        radio = nil
        problem = nil
        guard isOn else { return }
        radio = BluetoothRadio(node: node) { [weak self] state in
            Task { @MainActor in
                guard let self, self.radio != nil else { return }
                switch state {
                case .poweredOff: self.problem = .off
                case .unauthorized: self.problem = .denied
                case .unsupported: self.problem = .unsupported
                default: self.problem = nil
                }
            }
        }
    }
}

/// Offers this device to the others of the group and looks for them. The bridge of the engine carries what goes over the connections.
private final class BluetoothRadio: NSObject {
    private static let toAdvertiser = CBUUID(string: "565e3c95-d789-4111-a0a4-c9bc1471e5e3")
    private static let fromAdvertiser = CBUUID(string: "7e1e7ff5-a826-4d92-8337-16901388f425")
    /// The most a characteristic can hold.
    private static let mostBytes = 512
    private static let patience: TimeInterval = 12

    private let queue = DispatchQueue(label: "studio.ivlis.nearclip.bluetooth")
    private let node: NearclipNode
    private let changed: (CBManagerState) -> Void
    private var bridge: NearbyBridge!
    private var central: CBCentralManager!
    private var peripheral: CBPeripheralManager!
    private var timer: DispatchSourceTimer?
    private var plan: NearbyPlan?
    /// Members that were seen, and connections to them that are being made or stand.
    private var found: [String: CBPeripheral] = [:]
    private var calls: [UUID: Call] = [:]
    /// What this device offers, and who has subscribed to it.
    private var offered: (service: UUID, from: CBMutableCharacteristic)?
    private var visitors: [UUID: Visitor] = [:]
    private var ticks = 0

    init(node: NearclipNode, changed: @escaping (CBManagerState) -> Void) {
        (self.node, self.changed) = (node, changed)
        super.init()
        bridge = NearbyBridge(node: node, queue: queue) { [weak self] member, done in
            guard let self else { return done(nil) }
            self.queue.async { self.call(member, done) }
        }
        bridge.met = { [weak self] in self?.met($0, $1) }
        queue.async { [self] in
            central = CBCentralManager(delegate: self, queue: queue, options: [CBCentralManagerOptionShowPowerAlertKey: false])
            peripheral = CBPeripheralManager(delegate: self, queue: queue, options: [CBPeripheralManagerOptionShowPowerAlertKey: false])
            bridge.start()
            let timer = DispatchSource.makeTimerSource(queue: queue)
            timer.schedule(deadline: .now() + 0.5, repeating: 3, leeway: .milliseconds(300))
            timer.setEventHandler { [weak self] in self?.look() }
            timer.resume()
            self.timer = timer
        }
    }

    func stop() {
        queue.async { [self] in
            timer?.cancel()
            timer = nil
            bridge.stop()
            follow(nil)
            for call in calls.values { call.end(nil) }
            (calls, found, visitors) = ([:], [:], [:])
            central.delegate = nil
            peripheral.delegate = nil
        }
    }

    // MARK: Finding each other

    /// Every three seconds: other members, another key, the next day.
    private func look() {
        ticks += 1
        follow(node.nearbyPlan())
    }

    private func follow(_ new: NearbyPlan?) {
        plan = new
        if peripheral.state == .poweredOn { offer(new) }
        guard central.state == .poweredOn else { return }
        guard let new, !new.missing.isEmpty else {
            if central.isScanning { central.stopScan() }
            return
        }
        // Each one is only reported once in a search, and the engine wants to know whether it is still there.
        if central.isScanning, ticks % 3 != 0 { return }
        central.stopScan()
        central.scanForPeripherals(withServices: new.members.keys.map { CBUUID(nsuuid: $0) })
    }

    private func offer(_ new: NearbyPlan?) {
        guard new?.service != offered?.service else { return }
        peripheral.stopAdvertising()
        peripheral.removeAllServices()
        offered = nil
        guard let new else { return }
        let service = CBMutableService(type: CBUUID(nsuuid: new.service), primary: true)
        let to = CBMutableCharacteristic(type: Self.toAdvertiser, properties: .write, value: nil, permissions: .writeable)
        let from = CBMutableCharacteristic(type: Self.fromAdvertiser, properties: .notify, value: nil, permissions: .readable)
        service.characteristics = [to, from]
        offered = (new.service, from)
        peripheral.add(service)
        // The system has no place for the tag but the name.
        peripheral.startAdvertising([CBAdvertisementDataServiceUUIDsKey: [service.uuid], CBAdvertisementDataLocalNameKey: new.tag])
    }

    // MARK: Connecting to a member

    /// A connection that is being made: everything has to be there before the engine may speak.
    private final class Call {
        let device: CBPeripheral
        private var done: ((NearbyLink?) -> Void)?
        var link: Caller?

        init(_ device: CBPeripheral, _ done: @escaping (NearbyLink?) -> Void) { (self.device, self.done) = (device, done) }

        func end(_ link: Caller?) {
            self.link = link
            done?(link)
            done = nil
        }
    }

    private func call(_ member: String, _ done: @escaping (NearbyLink?) -> Void) {
        guard central.state == .poweredOn, let device = found[member], calls[device.identifier] == nil else { return done(nil) }
        let call = Call(device, done)
        calls[device.identifier] = call
        device.delegate = self
        central.connect(device)
        queue.asyncAfter(deadline: .now() + Self.patience) { [weak self, weak call] in
            if let self, let call, call.link == nil { self.hangUp(call) }
        }
    }

    /// Without a tag it was a guess which member this device is.
    private func met(_ link: NearbyLink, _ member: String) {
        guard let device = calls.values.first(where: { $0.link === link })?.device else { return }
        for (other, its) in found where other != member && its.identifier == device.identifier { found[other] = nil }
        found[member] = device
    }

    private func hangUp(_ call: Call) {
        guard calls[call.device.identifier] === call else { return }
        calls[call.device.identifier] = nil
        if let link = call.link { bridge.closed(link) }
        call.end(nil)
        central.cancelPeripheralConnection(call.device)
    }

    /// The end of the one that called.
    private final class Caller: NearbyLink {
        let capacity: Int
        private let device: CBPeripheral
        private let to: CBCharacteristic
        private let hangUp: () -> Void
        private var waiting: ((Bool) -> Void)?

        init(_ device: CBPeripheral, _ to: CBCharacteristic, hangUp: @escaping () -> Void) {
            // Longer values would be sent in parts, each with an answer of its own.
            capacity = min(device.maximumWriteValueLength(for: .withoutResponse), BluetoothRadio.mostBytes)
            (self.device, self.to, self.hangUp) = (device, to, hangUp)
        }

        func send(_ value: Data, done: @escaping (Bool) -> Void) {
            guard device.state == .connected else { return done(false) }
            waiting = done
            device.writeValue(value, for: to, type: .withResponse)
        }

        func answered(_ isThere: Bool) {
            let done = waiting
            waiting = nil
            done?(isThere)
        }

        func close() { hangUp() }
    }

    // MARK: Called by a member

    /// The end of the one that was called.
    private final class Visitor: NearbyLink {
        let central: CBCentral
        private weak var radio: BluetoothRadio?
        private var waiting: (value: Data, done: (Bool) -> Void)?
        var capacity: Int { min(central.maximumUpdateValueLength, BluetoothRadio.mostBytes) }

        init(_ central: CBCentral, _ radio: BluetoothRadio) { (self.central, self.radio) = (central, radio) }

        func send(_ value: Data, done: @escaping (Bool) -> Void) {
            guard let radio, radio.visitors[central.identifier] === self else { return done(false) }
            if radio.notify(value, central) { done(true) } else { waiting = (value, done) }
        }

        /// There is room again.
        func goOn() {
            guard let (value, done) = waiting else { return }
            waiting = nil
            send(value, done: done)
        }

        /// Only the other one can disconnect. A value without anything in it asks for that.
        func close() {
            guard let radio, radio.visitors[central.identifier] === self else { return }
            radio.visitors[central.identifier] = nil
            waiting = nil
            _ = radio.notify(Data([0]), central)
        }
    }

    private func notify(_ value: Data, _ central: CBCentral) -> Bool {
        guard let offered else { return false }
        return peripheral.updateValue(value, for: offered.from, onSubscribedCentrals: [central])
    }
}

extension BluetoothRadio: CBCentralManagerDelegate, CBPeripheralDelegate {
    func centralManagerDidUpdateState(_ central: CBCentralManager) {
        changed(central.state)
        if central.state == .poweredOn { return look() }
        for call in Array(calls.values) { hangUp(call) }
        found = [:]
    }

    func centralManager(_ central: CBCentralManager, didDiscover device: CBPeripheral, advertisementData: [String: Any], rssi: NSNumber) {
        guard let plan else { return }
        let services = (advertisementData[CBAdvertisementDataServiceUUIDsKey] as? [CBUUID] ?? []) + (advertisementData[CBAdvertisementDataOverflowServiceUUIDsKey] as? [CBUUID] ?? [])
        let data = advertisementData[CBAdvertisementDataServiceDataKey] as? [CBUUID: Data] ?? [:]
        for (service, members) in plan.members {
            let id = CBUUID(nsuuid: service)
            guard services.contains(id) || data[id] != nil else { continue }
            let tag = data[id].map { $0.map { String(format: "%02x", $0) }.joined() } ?? (advertisementData[CBAdvertisementDataLocalNameKey] as? String)?.lowercased()
            // Without a tag it is one of those that nobody has seen, and the engine finds out which one.
            guard let member = tag.flatMap({ members[$0] }) ?? found.first(where: { $0.value.identifier == device.identifier })?.key
                    ?? plan.missing.filter({ found[$0] == nil }).min() else { continue }
            found[member] = device
            node.noteNearby(member)
        }
    }

    func centralManager(_ central: CBCentralManager, didConnect device: CBPeripheral) {
        device.discoverServices(plan.map { $0.members.keys.map { CBUUID(nsuuid: $0) } })
    }

    func centralManager(_ central: CBCentralManager, didFailToConnect device: CBPeripheral, error: Error?) { calls[device.identifier].map(hangUp) }
    func centralManager(_ central: CBCentralManager, didDisconnectPeripheral device: CBPeripheral, error: Error?) { calls[device.identifier].map(hangUp) }

    func peripheral(_ device: CBPeripheral, didDiscoverServices error: Error?) {
        guard let service = device.services?.first else { return calls[device.identifier].map(hangUp) ?? () }
        device.discoverCharacteristics([Self.toAdvertiser, Self.fromAdvertiser], for: service)
    }

    func peripheral(_ device: CBPeripheral, didDiscoverCharacteristicsFor service: CBService, error: Error?) {
        guard let from = service.characteristics?.first(where: { $0.uuid == Self.fromAdvertiser }), service.characteristics?.contains(where: { $0.uuid == Self.toAdvertiser }) == true else {
            return calls[device.identifier].map(hangUp) ?? ()
        }
        device.setNotifyValue(true, for: from)
    }

    func peripheral(_ device: CBPeripheral, didUpdateNotificationStateFor characteristic: CBCharacteristic, error: Error?) {
        guard let call = calls[device.identifier], call.link == nil else { return }
        guard error == nil, characteristic.isNotifying, let to = characteristic.service?.characteristics?.first(where: { $0.uuid == Self.toAdvertiser }) else { return hangUp(call) }
        call.end(Caller(device, to) { [weak self, weak call] in if let call { self?.hangUp(call) } })
    }

    func peripheral(_ device: CBPeripheral, didUpdateValueFor characteristic: CBCharacteristic, error: Error?) {
        guard let link = calls[device.identifier]?.link, let value = characteristic.value else { return }
        bridge.received(value, on: link)
    }

    func peripheral(_ device: CBPeripheral, didWriteValueFor characteristic: CBCharacteristic, error: Error?) { calls[device.identifier]?.link?.answered(error == nil) }

    func peripheral(_ device: CBPeripheral, didModifyServices invalidated: [CBService]) { calls[device.identifier].map(hangUp) }
}

extension BluetoothRadio: CBPeripheralManagerDelegate {
    func peripheralManagerDidUpdateState(_ peripheral: CBPeripheralManager) {
        offered = nil
        for visitor in Array(visitors.values) { leave(visitor) }
        if peripheral.state == .poweredOn { look() }
    }

    func peripheralManager(_ peripheral: CBPeripheralManager, central: CBCentral, didSubscribeTo characteristic: CBCharacteristic) {
        if let earlier = visitors[central.identifier] { leave(earlier) }
        let visitor = Visitor(central, self)
        visitors[central.identifier] = visitor
        bridge.accept(visitor)
    }

    func peripheralManager(_ peripheral: CBPeripheralManager, central: CBCentral, didUnsubscribeFrom characteristic: CBCharacteristic) { visitors[central.identifier].map(leave) }

    private func leave(_ visitor: Visitor) {
        visitors[visitor.central.identifier] = nil
        bridge.closed(visitor)
    }

    func peripheralManagerIsReady(toUpdateSubscribers peripheral: CBPeripheralManager) { for visitor in visitors.values { visitor.goOn() } }

    func peripheralManager(_ peripheral: CBPeripheralManager, didReceiveWrite requests: [CBATTRequest]) {
        for request in requests {
            if let visitor = visitors[request.central.identifier], let value = request.value { bridge.received(value, on: visitor) }
        }
        // One answer is for all of them.
        if let first = requests.first { peripheral.respond(to: first, withResult: .success) }
    }
}

// MARK: - In the settings

/// The switch with what it says under it.
struct NearbyToggle: View {
    let model: AppModel

    var body: some View {
        Toggle(isOn: Binding(get: { model.settings.nearby }, set: { model.setNearby($0) })) {
            HStack(spacing: 6) {
                Text("Nearby over Bluetooth")
                BetaMark()
            }
            Text("Without a shared network, texts, codes and small images go to devices close by over Bluetooth. Turn it on on both.")
            #if os(iOS)
            Text("Works while Nearclip is open.")
            #endif
        }
        .accessibilityIdentifier("nearby.toggle")
    }
}

struct BetaMark: View {
    var body: some View {
        Text("Beta")
            .font(.system(size: 10, weight: .semibold))
            .foregroundStyle(Brand.iris)
            .padding(.horizontal, 6)
            .padding(.vertical, 1.5)
            .background(Capsule().fill(Brand.iris.opacity(0.14)))
            .fixedSize()
    }
}

/// What keeps it from working, or that it is looking. Nothing while everybody is connected.
struct NearbyStatus: View {
    let model: AppModel
    let openSettings: () -> Void

    @MainActor
    static func isNeeded(_ model: AppModel) -> Bool {
        model.settings.nearby && (model.nearbyDevices.problem != nil || model.connectedCount < model.otherMembers.count && !model.settings.paused)
    }

    var body: some View {
        HStack(spacing: 10) {
            switch model.nearbyDevices.problem {
            case .off: Label { Text("Bluetooth is off.") } icon: { warning }
            case .unsupported: Label { Text("This device can’t do that.") } icon: { warning }
            case .denied:
                Label { Text("Nearclip isn’t allowed to use Bluetooth.") } icon: { warning }
                Spacer(minLength: 8)
                Button("Open System Settings", action: openSettings)
            case nil:
                ProgressView().controlSize(.small)
                Text("Looking for your devices…").foregroundStyle(.secondary)
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("nearby.status")
    }

    private var warning: some View { Image(systemName: "exclamationmark.circle.fill").foregroundStyle(Brand.warning) }
}
