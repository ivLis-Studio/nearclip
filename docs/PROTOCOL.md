# Nearclip Protocol v1

Nearclip keeps the clipboard and clipboard history in sync between a user's own devices
(macOS, Windows, Android, iOS). By default it works **on the local network only**: devices discover
each other with DNS-SD (Bonjour/mDNS) and talk directly over TCP. Optionally (section 10) each app runs
an embedded Tailscale node so the same devices also reach each other across networks; Nearclip itself
never runs or needs a server.
All application data is end-to-end encrypted with keys that only paired devices hold.

This document is normative. The Swift (`apple/`), Kotlin (`android/`) and C# (`windows/`)
implementations MUST follow it byte for byte; `spec/test-vectors.json` pins every
cryptographic step and `tools/interop/` runs live cross-implementation tests.

## 0. Conventions

* Integers on the wire are **big-endian**.
* `b64u(x)` = base64url **without padding** (RFC 4648 §5). Decoders MUST accept input with or without padding.
* `hex(x)` = lowercase hexadecimal.
* `utf8("...")` = the UTF-8 bytes of a string literal, no terminator.
* `||` = byte concatenation.
* Times are Unix epoch **milliseconds** (int64). The time of a change that comes from another device or a file (pins, folders, rules,
  member records) counts only from 1 to 2⁵³ − 1. An item with another one is ignored. A local change on top of the latest time stays at
  2⁵³ − 1.
* IDs (device ids, clip ids, group ids) are **lowercase** RFC 4122 UUID strings, 36 chars,
  e.g. `3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10`. Implementations MUST lowercase UUIDs they generate
  (Swift's `uuidString` is uppercase) and SHOULD lowercase ids they receive before comparing.
* JSON is UTF-8, RFC 8259. Unknown fields MUST be ignored. Optional fields MAY be omitted; `null`
  MUST be treated as omitted. Non-ASCII characters MAY be escaped or raw.
* Crypto primitives (all available natively on every platform):
  * ECDH over **P-256** (secp256r1). Public keys are **uncompressed X9.63** (65 bytes, `0x04||X||Y`).
    The shared secret `Z` is the raw 32-byte X coordinate (CryptoKit `sharedSecretFromKeyAgreement`,
    .NET `DeriveRawSecretAgreement`, Java `KeyAgreement("ECDH").generateSecret()`).
    Implementations MUST reject public keys that are not 65 bytes / not on the curve.
  * **HKDF-SHA256** (RFC 5869).
  * **HMAC-SHA256**, **SHA-256**.
  * **AES-256-GCM** with 12-byte nonces and 16-byte tags, empty AAD.
  * A CSPRNG for all random values.

`derive(K, label, n)` is shorthand for `HKDF-SHA256(ikm = K, salt = utf8("nearclip-v1"), info = utf8(label), L = n)`.

## 1. Device identity and the group

Every installation has:

| Item | Description |
|---|---|
| `deviceId` | UUID generated on first launch, never changes. |
| `deviceName` | User-visible, editable (≤ 64 chars). Defaults to the OS device/computer name. |
| `platform` | `mac`, `win`, `android`, `ios` (`cli` for test tools). |

Every installation always belongs to exactly **one group**. On first launch it creates a solo group:

| Item | Description |
|---|---|
| `groupId` | UUID |
| `groupKey` K | 32 random bytes. Secret. Store in Keychain / Android Keystore-wrapped / DPAPI. |
| `groupTag` | `hex(derive(K, "group-tag", 8))` — 16 hex chars, public, used in discovery. |
| `authKey` | `derive(K, "auth", 32)` — used as HKDF salt for member sessions. |

Pairing (section 5) copies an existing group's `groupId` + `groupKey` to the new device, which then
abandons its previous group. Every device of a group can add more devices.

### 1.1 Member records

Each device keeps the list of members of its group (including itself):

```json
{"id":"<deviceId>","name":"MacBook Pro","platform":"mac","model":"Mac15,7","app":"1.0.0",
 "addedAt":1792800000000,"updatedAt":1792800000000,"removed":false}
```

`model` and `app` are optional. Records are merged **last-writer-wins by `updatedAt`** (ties: prefer
the record with `removed: true`, otherwise keep the existing one). A record with `removed: true` is a
tombstone: that device may no longer open member sessions (4.3). A device that learns that its own
record is removed **leaves the group**: it wipes `groupKey`, creates a new solo group and keeps its
local history.

A record whose `id` is no UUID is ignored. A device takes no new ones beyond 1,000 and cuts names and models to 256 characters.

## 2. Discovery (DNS-SD)

* Service type **`_nearclip._tcp`**, domain `local.`.
* Instance name: the device name (DNS-SD may append " (2)" etc. on conflict). Never use the
  instance name as an identity.
* Port: the TCP listener port. Preferred port **45821**; if it is taken, use any free port (the
  SRV record carries the real one).
* TXT record keys (all values UTF-8 strings):

| Key | Value |
|---|---|
| `v` | `1` |
| `id` | deviceId |
| `nm` | device name, truncated to ≤ 60 UTF-8 bytes on a character boundary |
| `pf` | platform |
| `gt` | groupTag |
| `pm` | `1` while the device shows its "Add device" UI (pairing mode); otherwise absent or `0` |

A device advertises while its listener runs and browses continuously while it is active (mobile:
while in the foreground; Android also while its background service runs).

Discovered services whose `gt` equals our groupTag are **members**; the others are **nearby
devices** (candidates for code pairing).

mDNS is often unreliable (guest Wi-Fi, VLANs, emulators, VMs), so implementations MUST also dial
explicit `host:port` endpoints: the addresses in a pairing QR code, the addresses a peer reported in
`welcome.addrs` (remembered per member), addresses the user types in and, with remote connection on,
the members found in the tailnet (10.2).

## 3. Transport and framing

* One TCP connection per session. The dialer is the **client (C)**, the listener the **server (S)**.
* Every frame is `u32 length || payload` with `1 ≤ length ≤ 17 825 792` (17 MiB). A receiver MUST
  close the connection on a length outside that range.
* **Handshake frames** are plaintext UTF-8 JSON objects (sections 4 and 5).
* After the handshake every frame is **encrypted**: `payload = ciphertext || tag` from AES-256-GCM
  with the direction key and `nonce(counter)`, empty AAD.
  * Each direction has its own key (`kC2S` for frames the client sends, `kS2C` for frames the server
    sends) and its own 64-bit counter that starts at **0** and increments by 1 after every frame.
  * `nonce(counter) = 0x00000000 || u64(counter)` (12 bytes).
  * A frame that fails to decrypt is fatal: close the connection.
* Encrypted plaintext starts with a **type byte**:
  * `0x01` JSON message: `0x01 || utf8(json)`.
  * `0x02` blob chunk: `0x02 || clipId (36 ASCII bytes) || u32(chunkIndex) || data` with
    `1 ≤ len(data) ≤ 1 048 576` (1 MiB).
  * Unknown type bytes MUST be ignored.
* Keep-alive: each side sends `{"t":"ping"}` when it has sent nothing for **15 s** and answers every
  `ping` with `{"t":"pong"}`. A side that has received nothing for **45 s** closes the session.
  TCP keep-alive and `TCP_NODELAY` SHOULD be enabled.

## 4. Member sessions

### 4.1 Handshake

1. C generates an ephemeral P-256 key pair `(eC, EC)` and 16 random bytes `NC`, then sends
   `helloC = {"t":"hello","v":1,"mode":"member","id":<C id>,"gt":<groupTag>,"e":b64u(EC),"n":b64u(NC)}`
2. S compares `gt` with its own groupTag. On mismatch it sends the plaintext frame
   `{"t":"error","code":"group_mismatch"}` and closes. Otherwise it generates `(eS, ES)` and `NS` and sends
   `helloS = {"t":"hello","v":1,"mode":"member","id":<S id>,"gt":<groupTag>,"e":b64u(ES),"n":b64u(NS)}`
3. Both compute, from the **exact payload bytes** of the two hello frames as sent/received (never
   re-serialize):
   * `TH = SHA-256(helloC_bytes || helloS_bytes)`
   * `Z = ECDH(own ephemeral private key, peer ephemeral public key)`
   * `okm = HKDF-SHA256(ikm = Z, salt = authKey, info = utf8("nearclip-session") || TH, L = 64)`
   * `kC2S = okm[0..32)`, `kS2C = okm[32..64)`
4. From now on all frames are encrypted. The **first** encrypted message of each side MUST be
   `welcome` (4.2). A device without the group key derives different keys and fails here.
5. A side MUST close the connection if the peer's hello `id` equals its own deviceId.

### 4.2 welcome

```json
{"t":"welcome","device":{<own member record>},"members":[<all member records it knows>],
 "addrs":[{"h":"192.168.0.12","p":45821}]}
```

`addrs` lists the sender's reachable listener endpoints (IPv4, no loopback, no link-local). The
receiver merges `members` (1.1), remembers `addrs` as the peer's endpoints, then sends its inventory (6.2).
With remote connection on, `addrs` also contains the sender's tailnet endpoint (10.2). A server MAY also
remember the remote address of the TCP connection, but never a loopback address that came from its own
tailnet bridge (10.1).

### 4.3 Removed devices

Both sides always exchange `welcome` first and merge the received records (1.1). Only **after** merging the
peer's `welcome`, a side whose record of the peer is (still) a tombstone sends
`{"t":"bye","reason":"removed"}` and closes. Merging first matters: a device that was removed and later
re-added carries a newer record of itself than a member that was offline during the re-add, so the stale
tombstone loses; a device that was removed while it was offline still loses against the newer tombstone.
A side that receives an **encrypted** `bye` with reason `removed` leaves the group (1.1). Only a group
member can produce that frame.

### 4.4 One session per peer

If a session with peer P completes while another session with P is open, keep the session whose
**client has the lexicographically smaller deviceId** and close the other after sending
`{"t":"bye","reason":"duplicate"}`. Both sides apply the same rule and therefore agree.
A session over Bluetooth (16.10) always gives way to one over a network.

Changes to the members go to the sessions a side has kept. A side that keeps a session therefore sends on it, in a
`members` message (6), whatever has changed since its own `welcome` there and the peer has not said itself. Otherwise a
device that connects while another one is being added would not hear of that until it connects again.

### 4.5 Dialing policy (SHOULD)

* On discovering a member that is not connected: dial at once if `ownId < peerId`, otherwise dial
  if it is still not connected 3 s later.
* Every 20 s, dial disconnected members at their remembered endpoints (exponential back-off per
  member up to 5 min; reset when discovery sees the member again).
* A dial attempt starts **all** candidate endpoints of the member at once (the discovered service,
  every remembered endpoint, tailnet candidates) and keeps the first connection that opens; the other
  attempts are cancelled. Tailnet candidates (10.3) start 400 ms after the others so a reachable LAN
  path wins. Pairing connections (section 5) race their targets the same way.
* Remember up to 6 LAN endpoints and up to 2 tailnet endpoints per member (newest first).
* On a network change (interface up/down, Wi-Fi ↔ cellular, wake from sleep, app back in the
  foreground): close sessions that received nothing for 20 s, reset all back-off and dial at once.
* Never dial tombstoned members.

## 5. Pairing

In ordinary pairing the new device (the **joiner**, the TCP client) gets the group credentials of an
existing member (the **inviter**, the TCP server). Section 5.3 covers the reverse direction. Pairing connections are separate from member
sessions and are closed once the result is delivered; the joiner then opens a normal member session.

### 5.1 QR pairing

The inviter creates a **ticket**: 16 random bytes `T`, valid for 10 minutes, single use. Only the
most recent ticket is valid. It shows a QR code with the URI (since 1.9 with the address of a page, and valid for 30
minutes: 16.9)

```
nearclip://pair?v=1&id=<inviter id>&nm=<name>&pf=<platform>&h=<ip1>,<ip2>&p=<port>&s=<b64u(T)>
```

(query values percent-encoded; `h` is a comma-separated list of IPv4 addresses and may be empty).
With remote connection on, `h` also lists the inviter's tailnet IPv4 (its tailnet node listens on `p`
as well, 10.1), so a joiner in the same tailnet can pair from another network.

1. The joiner dials one of the addresses (or the discovered service with that `id`) and sends
   `helloC = {"t":"hello","v":1,"mode":"pair-qr","id":<joiner id>,"e":b64u(EC),"n":b64u(NC)}`
2. Without a valid ticket the inviter answers `{"t":"error","code":"no_ticket"}` and closes; otherwise
   `helloS = {"t":"hello","v":1,"mode":"pair-qr","id":<inviter id>,"e":b64u(ES),"n":b64u(NS)}`.
3. `TH = SHA-256(helloC_bytes || helloS_bytes)`,
   `okm = HKDF-SHA256(ikm = Z, salt = T, info = utf8("nearclip-pair-qr") || TH, L = 64)` → `kC2S || kS2C`.
4. Joiner → inviter (encrypted): `{"t":"pair_request","device":{<joiner member record>}}`.
   If it fails to decrypt (wrong `T`) the inviter closes; after 10 failures the ticket is revoked.
5. Inviter → joiner (encrypted):
   `{"t":"pair_accept","group":{"id":<groupId>,"key":b64u(K)},"device":{<inviter record>},"members":[...]}`
   The ticket is consumed. The inviter adds the joiner's record (`addedAt = updatedAt = now`) and
   broadcasts `members`. No confirmation is needed: scanning the QR code proves physical presence.

### 5.2 Code pairing (numeric comparison)

For computers or whenever scanning is impossible. The joiner picks a *nearby device* (section 2) or
enters `host:port`.

1. Joiner: `helloC = {"t":"hello","v":1,"mode":"pair-code","id":<id>,"e":b64u(EC),"nm":<name>,"pf":<platform>}`
2. The inviter generates `NS` (16 random bytes) and replies
   `helloS = {"t":"hello","v":1,"mode":"pair-code","id":<id>,"e":b64u(ES),"c":b64u(commit),"nm":<name>,"pf":<platform>}`
   with `commit = SHA-256(utf8("nearclip-commit") || ES || EC || NS)`.
   An inviter already handling a code request answers `{"t":"error","code":"busy"}` and closes.
3. Joiner → inviter (plaintext): `{"t":"pair_nonce","n":b64u(NC)}` (`NC`: 16 random bytes).
4. Inviter → joiner (plaintext): `{"t":"pair_nonce","n":b64u(NS)}`. The joiner verifies `commit` and
   aborts on mismatch.
5. Both compute
   * `TH = SHA-256(helloC_bytes || helloS_bytes || NC || NS)`
   * `sas = u32(SHA-256(utf8("nearclip-sas") || TH)[0..4)) mod 1 000 000` — six digits with leading
     zeros, displayed as `123 456`
   * `okm = HKDF-SHA256(ikm = Z, salt = utf8("nearclip-pair-code"), info = TH, L = 64)` → `kC2S || kS2C`
6. Joiner → inviter (encrypted): `{"t":"pair_request","device":{<joiner record>}}`
7. The inviter asks its user *"'Pixel 9' wants to join. Make sure it shows 123 456."* [Decline] [Pair];
   the joiner shows the same number and waits. Timeout 120 s.
8. Inviter → joiner (encrypted): `pair_accept` (as in 5.1) or `{"t":"pair_decline"}`.

The commitment prevents an active attacker from choosing keys that make the numbers match (success
probability 10⁻⁶ per attempt). Inviters SHOULD handle one code request at a time and at most 10 per minute.

### 5.3 Keeping an existing group and merging two groups

Joining another group must never cut off the devices a device already has. *Others* below means its
active (non-removed) members apart from itself and the device it is pairing with, offline ones included.

**What the initiator sends**

| Situation on the initiator | First encrypted message |
|---|---|
| The peer is not an active member and there are no others | `pair_request` (5.1, 5.2) |
| The peer is not an active member and there are others | `pair_offer` |
| The peer is an active member that missed a key rotation installed here (12.8) | `pair_offer` |
| The peer is another active member (repairing a connection) | `pair_request`. With others, it also carries `group` and `roster` |

```json
{"t":"pair_offer","device":{<initiator record>},"group":"<initiator groupId>","roster":[<its active members without the peer>]}
```

The group key is never part of an offer. Versions before 1.5 do not understand `pair_offer` and close the
connection. In that case start pairing from the new device. 1.5.0 does not send `group`.

**What the recipient does**

* A `pair_request` with a `group` other than its own and more than one `roster` entry is handled as an offer. The
  sender still lists this device as a member although it has moved on, and would lose its others by joining here.
* An offer from its **own** group id means that this device is the one without the current key. It rejoins that
  group. Lists are not merged, so a device removed in the meantime stays removed.
* Without others it joins the initiator's group. With others the two groups merge.
* It leaves the initiator out of its own list in all of these decisions. A device that offers another group is
  not in this one, whatever an old record says.

**Approval.** For code pairing the recipient compares the code and accepts, then sends a `pair_request` with a fresh
history token on the same channel. Only after confirmation on the initiator does it send `pair_accept`. The
initiator keeps its group and dials the new member at the address that answered the request. For a QR target
without others, show the QR code on the existing member instead (`invite_here`).

**Merging**

* Both prompts display the union of the two lists. For QR pairing each side displays the same comparison code
  computed from the QR transcript hash. A scanned QR alone never authorizes a merge. The accepting side
  includes its `roster` (without the initiator) with a new history token for each member in the `pair_request`.
* The initiating group keeps its id and key. Members of the moving group do **not** have to be connected. The
  accepting side's prompt names the ones that will follow later.
* The initiator adds the received records. An id that is already an active member keeps the history token and
  `addedAt` known here, with the newer of the two records, because that device may be in either group. Every other
  id, also one with a tombstone, is added with `addedAt = now` and `updatedAt = max(now, received, known + 1)`.
  Then it gossips the changes.
* Both sides recheck their list before committing and answer `group_changed` when it no longer matches what was
  approved. The accepting device also checks that the final active members are exactly the approved union and
  that the tokens it issued are unchanged for members that were not in both lists.
* It persists the new group and sends `group_merge` over its registered sessions with `merge1`. The message has the
  fields of `rekey` with the prior group tag in `previous` and the destination id in `groupId`. Receivers check the
  source session, the old tag and that they are an active member of the new list, then reconnect with the
  new credentials. Members of the old group that the new list does not know, because they were added while the
  approving device was away, are kept with a new history token.
* History from the previous group remains local.

**Members that were away.** Every device that moves keeps the key of the group it left as a *previous group*, with that
group's `members` and the ones still `waiting`, which it has not seen in the new group yet.

* A member `hello` whose `gt` is the tag of a previous group and whose `id` is waiting there is answered with that
  group's tag and `authKey`. A dialer whose waiting member answers `group_mismatch`, or shows a previous group's tag
  in DNS-SD, dials it with that group's tag.
* This session only hands over the group: a `welcome` with an empty `members` list, then, if the peer's `welcome` has
  `merge1`, a `group_merge` with that tag in `previous` and the **current** id, key and members, then `bye`. Everything
  else that arrives on it is ignored, and the peer is not reported as connected. 1.5.0 understands this
  `group_merge`, so only the device that moved needs a newer version.
* After 6 handovers within an hour without the member showing up in the new group, answer `group_mismatch` again.
* A dialer whose member was added less than 10 s ago and answers `group_mismatch` tries again after a second: that
  member may still be storing the group it was given.
* A previous group and its key are deleted when nobody is waiting, 30 days after the merge, when this device
  leaves or joins another group by pairing, and **at once when one of its `members` is removed**: the removed device
  knows that key and could otherwise ask for the current one. Since 1.9 members show who they are instead (16.2).

**Errors.** `group_changed`: a list changed between offer and approval, try again. `busy`: a pairing is already in
progress. `group_conflict` comes from 1.5.0, which refuses a merge when a member of the moving group is offline, was
removed there before or is in both lists. Apps then ask to update the other device.

The merge is not a distributed transaction. A device that is interrupted between approval and `pair_accept` can
require pairing again.

### 5.4 After pairing

The joiner stores the new group, adopts the received `members`, remembers the inviter's endpoints and
dials a member session. It keeps its local history, but clips that belong to its previous group are
never advertised to the new group (each locally stored clip remembers its `groupId`).

## 6. Messages inside member sessions

All are JSON messages (type byte `0x01`); `t` is the message type.

### 6.1 Clips

```json
{"t":"clip","live":true,"ageMs":0,"clip":{"id":"<uuid>","ts":1792800000000,"src":"<origin id>","kind":"text","text":"hello"}}
```

| Field | Kind | Meaning |
|---|---|---|
| `id` | all | clip id (UUID), globally unique |
| `ts` | all | creation time at the origin |
| `src` | all | origin deviceId |
| `kind` | all | `text` or `image` (unknown kinds MUST be ignored) |
| `text` | text | the text, ≤ 4 MiB UTF-8 |
| `otp` | text | `true`: a verification code found in a message (6.7); optional, absent otherwise |
| `mime` | image | `image/png` or `image/jpeg` |
| `size` | image | blob length in bytes, 1 … 33 554 432 (32 MiB) |
| `sha` | image | `hex(SHA-256(blob))` |
| `w`, `h` | image | pixel size (optional) |
| `historyFor` | all | tokens for members that requested sync only from pairing and were known when the clip was created (optional on older clips) |
| `receipt` | all | `true` requests delivery confirmation for a manually selected recipient (optional) |
| `html` | text | the same content as HTML, ≤ 2 MiB UTF-8 (optional, 12.5) |
| `rtf` | text | b64u of the same content as RTF, ≤ 2 MiB decoded (optional, 12.5) |
| `sensitive` | text | kind of sensitive information the origin found: `card`, `token`, `privatekey`, `rrn` (optional, 12.6) |
| `snippet` | text | `true`: text the user saved in the app rather than copied (optional, 12.4) |

For `image` the `clip` message is followed (possibly interleaved with other messages) by
`ceil(size / 1 MiB)` chunk frames with indexes `0 … n-1` in order (smaller ones over Bluetooth, 16.10). The receiver assembles them, checks
`size` and `sha`, and only then accepts the clip. If the session closes mid-transfer the partial blob
is discarded.

In catch-up the `clip` message of an image goes out right before its chunks. When an image is sent again, the new attempt follows
one that is still on its way. A receiver ignores chunks above 0 until the first chunk of the new attempt has come.

A code is nothing else, and a snippet is never sensitive: the other fields are ignored. An image has no `text`. A clip with more
than 1,000 tokens in `historyFor` is ignored.

`live: true` marks a clip that was just copied; `live: false` marks history catch-up.

**Receiving** a clip whose `id` is neither known nor tombstoned:
1. Store it in history (associated with the current group).
2. Forward it to every *other* open member session with the same `live` value — this makes partially
   connected meshes converge.
3. If it is `live` and at least as recent as the last clipboard action on this device, apply it according to
   the platform’s auto-apply setting (DESIGN.md). Mobile clients may apply recent catch-up clips when
   their “copy latest on open” setting is enabled.

Senders include an optional outer `ageMs` measured from their local copy or normalized receive time.
The receiver subtracts the clamped age (0–30 days) from its local time at receipt. A relay preserves
this age and adds the time the clip spent on the relay. This timestamp orders clipboard activity and
history locally. The origin’s `ts` is preserved for compatibility and verification-code expiry. When an
older sender omits `ageMs`, use the lesser of its `ts` and local receive time.

Known or tombstoned ids do not trigger another clip application or forward. A stored clip may be acknowledged again.

### 6.2 Inventory and catch-up

Right after the `welcome` exchange each side sends

```json
{"t":"inv","clips":[{"id":"…","ts":1792800000000}],"dels":[{"id":"…","ts":1792800000000}]}
```

with its newest ≤ 200 clips of the current group that are ≤ 7 days old and its tombstones ≤ 30 days
old. The receiver applies `dels` (6.3) and requests the clips it neither has nor has tombstoned with
`{"t":"want","ids":["…"]}`, which is answered with `clip` messages (`live: false`). Images larger
than 16 MiB are skipped during catch-up for older peers. If the requesting peer advertised `file1`, the
catch-up limit is 30,000,000 bytes. A requester MUST NOT re-request an image in the same session.
One `want` names at most 500 ids. A device that lacks more sends several.

**What was just copied** is no history yet (1.8, Android before that). A device answers with `live: true` when it is asked for the clip that was
copied on it last, less than 60 s ago, and nothing else has come onto its clipboard since. The app of an iPhone only connects when it is
opened, so what the user sends in the first moment comes before any session is open, and belongs on the other clipboards all the same. Receivers
need nothing for it: rule 3 of 6.1 applies it, unless their own clipboard has changed later. It also covers a copy that went out on a session which
4.4 closed.

With `freshhistory1`, the joiner may include a new UUID as its `device.historyToken` in `pair_request`.
It preserves that token for the membership lifetime and advertises it again in each member
`welcome`. The native apps use this mode by default. Selecting “Import recent clipboard history”
omits the token. A new copy records the tokens for known active members in `historyFor` at creation.
Senders only offer or forward matching clips to a member with a token, and that member checks the
token before accepting content. This also covers offline catch-up after pairing. With an older
peer, a protected joiner accepts only direct live clips within the pairing time window.

When both peers advertise `clipreceipt1`, the named recipient responds with
`{"t":"clip_receipt","id":"<uuid>"}` after storing a manual clip with `receipt: true`. For images, this
follows complete receipt and checksum verification. The origin accepts the receipt only on the
addressed member’s current session and persists it on the corresponding history item. A retry
uses the original clip id. An existing clip can be acknowledged during inventory catch-up.

### 6.3 Deletion

```json
{"t":"del","items":[{"id":"…","ts":1792800000000}]}
```

`ts` is the deletion time. The receiver deletes the clips, records tombstones (section 7) and
forwards the message to its other sessions if at least one id was new to it. Clearing history is
described in 12.2 (peers without `clear1` receive the resulting `del`). Pins sync between `pin1` peers
(12.4); older peers keep them local.

An item counts when its id is a UUID. A time in the future counts as now. A device remembers the 20,000 newest deletions, and passes on
only what it remembers or what took a clip away there.

### 6.4 Members

`{"t":"members","members":[<changed member records>]}` is sent whenever records change (pairing,
rename, removal). Receivers merge (1.1) and forward when something changed. Removing a device sets
`removed: true` and `updatedAt = now`; members then send `{"t":"bye","reason":"removed"}` on any open
session with it and close. Current clients additionally rotate the group key as described in section 11.
Offline and earlier clients require re-pairing after rotation.

### 6.5 Other

* `{"t":"ping"}` / `{"t":"pong"}` — keep-alive (section 3).
* `{"t":"bye","reason":"removed|duplicate|leaving|shutdown"}` — sent before an orderly close.
* `{"t":"error","code":"…","msg":"…"}` — plaintext before the handshake, encrypted after it. Codes:
  `group_mismatch`, `no_ticket`, `busy`, `bad_request`, `version`.

### 6.6 Images on their way

A large image takes a moment to encode on the device that copied it and to arrive. So that the other devices can show
it coming ("Receiving an image from iPhone…" with a progress bar) instead of nothing, the sender MAY announce it:

```json
{"t":"incoming","id":"<uuid>","kind":"image"}
{"t":"incoming","id":"<uuid>","cancel":true}
```

* Right after a live image is copied, before reading or encoding it, the sender sends `incoming` on its member
  sessions and then sends the clip (6.1) with the **same** `id`. If the image is not sent after all (unreadable, too
  large, replaced by a newer copy, syncing paused, images turned off) it sends the `cancel` form. Announcements are
  not forwarded; a sender forgets ids it has not used after 5 minutes.
* Receivers take the progress from the `clip` message (`size`) and the chunks that follow it. Only `live` image clips
  report progress, catch-up does not. Implementations that do not know `incoming` ignore it and just receive the clip.

One transfer per clip id, on the receiving device:

| State | When |
|---|---|
| `preparing` | `incoming` arrived; the size is not known yet |
| `receiving` | the `clip` message arrived (`total` = `size`), then after every chunk (`received`) |
| (done) | the clip is accepted (6.1): the transfer ends with the clip itself |
| `failed` | `cancelled` (the announcement was cancelled before the clip message, or the clip was already known), `disconnected` (every session bringing it closed), `corrupt` (bad chunk or checksum), `timeout` (no progress for 60 s) |

A cancel only counts before the clip message; after it the chunks decide. When the same clip comes over several
sessions (forwarding), the transfer fails only when none of them is bringing it any more.

The apps (DESIGN.md) show a transfer only if it is still running 0.3 s after it started, so quick images go straight to
"Copied from …"; when the image is in, the same toast, card or notification turns into "Copied from …" (or "Image from
… · Saved to history" when it was not copied), and failures other than `cancelled` say where to copy it again.

### 6.7 Verification codes

A phone that finds a verification code in a new text message (Android: also KakaoTalk) can send just the code to the
other devices, so that it can be pasted on the computer where it is asked for:

```json
{"t":"clip","live":true,"ageMs":0,"clip":{"id":"<uuid>","ts":1792800000000,"src":"<phone id>","kind":"text","text":"482915","otp":true}}
```

* A code clip is an ordinary text clip (6.1) with `otp: true`: it is stored, forwarded with the flag, deleted and
  caught up like any other. `otp` is only meaningful on text clips; receivers drop it from other kinds.
* Receivers MUST NOT write a code clip to the clipboard on their own (no auto-apply in 6.1, no mobile "copy latest
  on open"). Instead the apps offer it: "A verification code arrived from Junseo's iPhone. Copy it?" with Copy and
  Not now. A live code is offered when it arrives; a caught-up one only while it is less than 3 minutes old. "Copy"
  writes it to that device's clipboard only.
* Implementations that do not know `otp` treat the clip as an ordinary live text clip (Nearclip 1.0 copies it).
* Only the code travels: the message, its sender and other notification content never leave the phone. The text is
  exactly the code's digits, 4 to 8 of them.

Finding the code (the phones; `spec/otp-vectors.json` holds the cases both implementations agree on): the message
must contain a word that says it carries a code (`인증`, `코드`, `code`, `verification`, `OTP`, `passcode`, …). The
code is the 4–8 digit number (or two groups of 3 joined by a space or a hyphen) nearest to such a word, a number set
off by brackets, a colon or "is" winning ties; numbers that are part of a word, an amount (currency signs, units such
as 원), a phone number, a date or a time, or a longer number are never taken. A message without a keyword has no code.

Sources: Android reads new notifications of the default SMS app, Google Messages, Samsung Messages and KakaoTalk
through notification access; Android 15+ hides codes from listeners it does not trust until the shell allows app op
`RECEIVE_SENSITIVE_NOTIFICATIONS` (with Shizuku from Settings, or `adb shell cmd appops set <package>
RECEIVE_SENSITIVE_NOTIFICATIONS allow`). iOS lets no app read other apps' notifications: a Shortcuts automation on
Message runs the app's "Send Verification Code" action with the message text (text messages only).

### 6.8 File transfers

Peers advertise `file1` in `welcome.features`. A transfer belongs to one pair of devices in the current group.
Every message goes over their registered member session, using the same encryption over LAN and Tailscale.
Peers only send offers and file data to the selected recipient. File transfers are not included in history
inventory and are never forwarded by other group members.

```json
{"t":"file_offer","id":"<uuid>","name":"Archive.zip","size":45000000,"sha":"<lowercase hex SHA-256>"}
{"t":"file_pull","id":"<uuid>","index":0}
{"t":"file_status","id":"<uuid>","status":"completed"}
```

File names travel in Unicode NFC (macOS hands out decomposed names): senders normalize before offering and receivers
normalize what they store and show. Receivers also take out the marks
that hide or reorder text (14.2).

1. The sender stages the file and persists its manifest before sending the offer. It repeats the offer on
   reconnect while the transfer is pending. The receiver stores the offer without binary data.
2. The receiver checks storage and device policy before accepting. It can automatically accept files up to a
   limit the user sets (14.6, 30,000,000 bytes by default and in versions before 1.7). A larger file stays
   pending until the user accepts it from the transfer list.
3. The receiver requests a chunk beginning at `index`. When both peers advertise `filewindow1`, it may
   request up to four consecutive chunks with `"count":4`. The sender replies in order with a chunk frame
   (section 3) for each requested index that exists. With a legacy peer, omit `count` and request one chunk.
   Chunks are 1 MiB except for the last one. No payload is sent before the receiver requests it. The receiver
   persists the contiguous prefix. After a reconnect it requests the next whole chunk from that prefix.
   An empty file needs no chunks.
4. After receiving exactly the advertised size and checking SHA-256, the receiver persists completion and
   replies with `completed`. Only this reply means the receiver stored the file. The receiver repeats its
   receipt if it gets another offer with the same ID, size and checksum.
5. Other terminal replies are `declined` (receiver declined), `cancelled` (either peer cancelled) and
   `failed` (storage or verification failed). A cancelled transfer is not resumed. A failed sender can
   create a fresh offer with a new ID. Unfinished bytes are never exposed as a received file.

A `filewindow1` peer may send `{"t":"file_pause","id":"<uuid>"}` when its send or receive policy
turns off for an active transfer. The sending peer reoffers when its send policy turns back on. The
receiving peer resumes pulls when its receive policy turns back on. If a requested window makes no
progress, receivers can request it again with backoff. Ignore duplicates before the current prefix.

The sender's staged original and the receiver's partial or verified file are encrypted locally in
authenticated records with a device-local key. A file can be exported after verification. Received files
remain available in the local library after a group change. Hiding a transfer row leaves the file in the
library. Deleting a library file removes the local copy and keeps an acknowledgment long enough to avoid
receiving it again after reconnect.

Apps display a per-device request, resume and completion state. Large clipboard images are staged as files so
they can be saved at full quality. Smaller clipboard images follow section 6.1. File size is a 64-bit byte
count bounded by the chunk index space and available storage. No Nearclip server stores the payload.

## 7. Limits

| Limit | Value |
|---|---|
| Text clip | 4 MiB UTF-8 (larger copies are not synced; the UI says so) |
| Image clip | 32 MiB; send PNG, or JPEG (quality 0.9) when the PNG exceeds the limit |
| Catch-up images | ≤ 30,000,000 bytes for peers advertising `file1`, otherwise ≤ 16 MiB |
| Automatic file reception | user settings (14.6), by default ≤ 30,000,000 bytes and ≤ 10,000,000 bytes over mobile data. Larger files require approval. |
| Inventory | newest 200 clips ≤ 7 days old |
| Tombstones | listed for 30 days and kept 365 days (before 1.9: 30 days) |
| Local history | default 30 days (user setting, separate for images since 1.7). At most 10,000 texts with links, 100,000,000 bytes of text without its formats, and 1,000 images, pinned ones not counted (before 1.9: 1,000 clips) |
| Formatted text | `html` ≤ 2 MiB UTF-8, `rtf` ≤ 2 MiB decoded; larger formats are dropped, the plain text still syncs |
| Sensitive text | deleted 10 minutes after its local ordering time on every device |
| Copied files | a batch of ≤ 20 files and ≤ 200,000,000 bytes; receivers take a batch automatically up to the limits of 14.6 |
| Synced pins | inventory carries ≤ 500 pinned or recently changed entries beyond the regular 200 |

## 8. Security notes

* Clip content, member records and pairing results only travel inside AES-GCM frames whose keys come
  from ephemeral ECDH (forward secrecy) bound to the group key (members) or to the pairing secret.
* Visible on the network: hello frames (ephemeral public keys, nonces, device ids, group tag; device
  name and platform in code pairing) and DNS-SD records (name, platform, id, group tag).
* QR tickets expire after 30 minutes (before 1.9: 10 minutes) and are single use.
* With "Nearby over Bluetooth" on, others can see that a device is there, under a name that changes every day (16.10).
* Items that password managers mark as concealed/transient MUST NOT be synced: macOS
  `org.nspasteboard.ConcealedType` / `org.nspasteboard.TransientType` / `org.nspasteboard.AutoGeneratedType`;
  Windows `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory` = 0,
  `CanUploadToCloudClipboard` = 0; Android `ClipDescription.EXTRA_IS_SENSITIVE`.

## 9. Interop CLI (test-harness contract)

Every implementation ships a headless peer that `tools/interop/run.py` drives:

```
<cli> --state <dir> --name <name> [--port <n>]     # port 0 = OS-assigned; no DNS-SD
      [--tailnet <dir> [--tailnet-control <url>]]  # remote connection (section 10) with its own state dir
```

The Swift CLI also takes demo flags: `--platform <mac|win|android|ios>` and `--model <name>` (look like that device, the others take these two as well),
`--remote-only` (neither dial nor advertise LAN endpoints, like a phone on mobile data) and `--pace <bytes/s>`
(send image chunks at that rate, like a slow network, so the receiving side's progress can be seen).

It prints one JSON object per line on **stdout** (events, flushed immediately) and reads one JSON
object per line on **stdin** (commands). stderr is free-form logging.

| Event | Fields |
|---|---|
| `ready` | `id`, `port`, `group`, `gt` |
| `ticket` | `uri` |
| `pair_sas` | `sas` (initiator side, 6 digits, no space), `confirmOffer: true` when the initiator must approve adding the peer or merging groups |
| `pair_prompt` | `peer`, `name`, `sas` (inviter side), `waiting`: names of members that follow later when groups merge (5.3) |
| `paired` | `group`, `peer` (the other side's id) — emitted by both sides |
| `pair_failed` | `reason`: `declined`, `no_ticket` (QR ticket expired/used/wrong — the inviter closed after the hellos), `busy`, `commit`, `timeout`, `unreachable` (no address answered), `io` (other connection errors) |
| `peer_up` / `peer_down` | `id` (+ `name` and `route`: `lan` or `remote` for `peer_up`) |
| `tailnet` | `state`, `ip`, `peers` (number of Nearclip nodes seen in the tailnet) — whenever one of them changes |
| `clip` | `id`, `src`, `kind`, `live`, `ts` + `text` (text; `otp: true` on a code, 6.7) or `size`, `sha`, `mime` (image) |
| `transfer` | `id`, `from`, `state` (`preparing`, `receiving`, `failed`), `received`, `total` (+ `reason` when failed) — a live image on its way (6.6); it ends with `clip` |
| `announced` | `id` — answer to `announce_image` |
| `deleted` | `id` |
| `members` | `members` (the full current list) |
| `history` | `clips`: `[{id,ts,src,kind,text?,sha?,size?,delivered?}]`, newest first |
| `clip_retried` | `ok` — result of `retry_clip` |
| `left` | `reason` (this device left its group, e.g. `removed`) |
| `error` | `msg` |

| Command | Fields | Effect |
|---|---|---|
| `ticket` | | create a QR ticket, emit `ticket` |
| `pair_qr` | `uri`, optional `includeHistory` (default `true`) | join via a QR URI (dial `h` / `p`) |
| `pair_code` | `host`, `port`, optional `includeHistory` (default `true`) | join via code pairing: emit `pair_sas`, then `paired` or `pair_failed` |
| `confirm_offer` | `sas`, the code shown on the initiator after the other side approves |
| `cancel_join` / `leave` | cancel a pending connection / explicitly leave the current group |
| `accept` / `decline` | `peer` | answer a `pair_prompt` |
| `connect` | `host`, `port` | dial a member session |
| `send_text` | `text`, optional `peer`, `receipt`, and `otp` (6.7) | new live text clip from this device |
| `send_image` | `path`, `mime`, optional `peer`, `receipt`, and `id` from `announce_image` | new live image clip (the file bytes are the blob) |
| `retry_clip` | `id` | retry an unconfirmed manual clip for the same recipient |
| `announce_image` | | announce a live image (6.6), emit `announced` |
| `cancel_image` | `id` | cancel an announcement |
| `delete` | `id` | delete a clip everywhere |
| `remove` | `peer` | tombstone a member |
| `rename` | `name` | rename this device (bumps its record, broadcasts `members`) |
| `list` | | emit `history` |
| `members` | | emit `members` |
| `tailnet` | | emit `tailnet` |
| `quit` | | send `bye` (shutdown) on all sessions and exit 0 |

The CLI keeps all state (identity, group, members, known endpoints, history, blobs, tombstones) in
`--state`, so it can be restarted to test catch-up. It never touches a system clipboard. What was just copied (6.2) goes out
as history, unless `--live-retry <seconds>` says for how long it does not.

Section 12 adds these commands and fields (every implementation's CLI supports them):

| Command | Fields | Effect |
|---|---|---|
| `send_text` | optional `html`, `rtf` (b64u) | formats travel with the clip (12.5); the CLI always runs the sensitive-text detector (12.6) |
| `clear` | | clear history on every device (12.2); pinned clips stay |
| `pin` | `id`, `pinned` | pin or unpin a stored clip (12.4) |
| `snippet` | `text` | save a snippet (12.4), emit `snippet` with its `id` |
| `copy_files` | `paths` (array) | offer the files as one copied batch (12.7), emit `batch_queued` with `batch` and `ids` |
| `accept_batch` | `batch` | accept every offered file of a copied batch, emit `file_answered` per file |
| `usage` | | emit `usage` |
| `detect` | `text` | emit `detected` with `kind` (or `null`), without sending anything |

| Event | Fields |
|---|---|
| `clip` | additionally `html`, `rtf`, `sensitive`, `snippet`, `pinned` when present |
| `history` | each entry additionally carries `pinned`, `sensitive`, `snippet`, `refused`, `html`, `rtf` when present |
| `members` | each member additionally carries `repair`: `rekey` or `mismatch` when it needs pairing again (12.8) |
| `file_batch` | `batch`, `from`, `apply`, `files`: `[{id,name,size,sha,path}]` — every file of a copied batch arrived (12.7); `path` is a decrypted export the CLI writes into `--state` |
| `usage` | `files`, `fileBytes`, `images`, `imageBytes` |

Section 13 adds these commands and events:

| Command | Fields | Effect |
|---|---|---|
| `open` | `peer`, `url` | ask a device to open a link (13.2), emit `open_result` with `result`: `opened`, `tap`, `refused` or `failed` |
| `open_answer` | `result` | how this CLI answers from now on: `opened` (default) or `tap` |
| `open_links` | `on` | the setting "Open links from my devices" |
| `battery` | `level`, `charging` | the level this device reports (13.3) |
| `image_text` | `id`, `text` | store recognized text for an image clip (13.4), as if this device had read it |
| `photo_location` | `remove` | the setting of 13.5; the CLI starts with it on |
| `check` | | run a connection check (13.6), emit `check` |
| `text_tools` | `fn`: `link`, `color`, `fill` or `actions`, `text`, and `values` or `today` | emit `text_tools` with `out` in the form of the vectors (13.7) |

| Event | Fields |
|---|---|
| `open_request` | `from`, `url`: a link this device is asked to open |
| `peer_status` | `id`, `battery`, `charging` |
| `image_text` | `id`, `text`: a result was stored, from here or from another device |
| `check` | `members`: `[{id,state,route?}]` |
| `history` | each image entry additionally carries `imageText` when it has a result |

Section 14 adds these commands and events:

| Command | Fields | Effect |
|---|---|---|
| `send_text` | optional `app` | the app the text was copied from (14.1) |
| `edit_snippet` | `id`, `text` | replace a snippet, emit `snippet` with the new `id` |
| `folder` | `ids` (array), `name` | put clips into a folder, or out of theirs with an empty name (14.3) |
| `title` | `id`, `title` | store the title of a link, as if this device had read it (14.4) |
| `rule` | `device`, optional `kinds`, `when` | set what a device gets (14.5) |
| `rules` | | emit `rules` |
| `local_time` | `weekday`, `minute`, `second` | from now on this device's clock says it is this local time (it keeps running); without fields the real one. `--local-time 1,540,0` does it at the start |
| `retention` | `text`, `images` | days to keep, 0 for ever (14.1). `--retention 0,0` does it at the start (since 1.9), before anything is dropped |
| `auto_receive` | `wifi`, `mobile` | bytes taken without asking, 0 for none, `null` for any size (14.6) |
| `metered` | `on` | treat every session as one over mobile data |
| `backup` | `path`, `password`, optional `images` (default `true`) | write a backup (14.7), emit `backup` |
| `restore` | `path`, `password` | restore one, emit `restored` |
| `vector` | `fn` and its arguments | run a function of 14.2 to 14.6, emit `vector` with `out` |

| `fn` | Arguments |
|---|---|
| `folder_name`, `is_link`, `to_read` | `text` |
| `clean_rule` | `rule` |
| `allows` | `rule`, `kind`, `weekday`, `minute`, `slack` |
| `reception` | `size`, `metered`, `wifi`, `mobile` |
| `older` | `app`, `than` |
| `page_title` | `body` (base64), `type` |

| Event | Fields |
|---|---|
| `clip`, `history` | additionally `app`, `replaces`, `folder` (not empty) and `title` when present; `history` also `restored: true` (14.7) |
| `folder` | `id`, `name`: the folder of a stored clip changed, here or on another device |
| `title` | `id`, `title`: a title was stored |
| `rules` | `items`: the rules this device keeps, as in the message. Also emitted when one changes |
| `backup` | `clips`, `images`, or `error` |
| `restored` | `added`, `known`, `skipped`, or `error`: `format`, `version`, `password` or `damaged` |
| `files` | each entry additionally carries `wait`: `wifi` while it waits for an ordinary connection (14.6) |

Section 15 adds these commands and events:

| Command | Fields | Effect |
|---|---|---|
| `keywords` | `ids` (array), `words` (array) | give clips these keywords, or none with an empty list (15.2) |
| `link_picture` | `id`, `data` (base64) | store the picture of a link, as if this device had read it (15.3) |

| `fn` of `vector` | Arguments |
|---|---|
| `clean_keywords` | `words` |
| `find` | `word`, `text` |
| `rank` | `query`, `keywords`, `fields` |
| `page_picture` | `body` (base64), `type`, `page` |
| `picture_address` | `text`, `page` |

| Event | Fields |
|---|---|
| `clip`, `history` | additionally `keywords` (not empty) and `linkPicture` (the SHA-256 of the JPEG in hex) when present |
| `keywords` | `id`, `words`: the keywords of a stored clip changed, here or on another device |
| `link_picture` | `id`, `sha`: a picture was stored |

Section 16 adds these commands and events:

| Command | Fields | Effect |
|---|---|---|
| `delete` | optional `back` | take the item back (16.8) |
| `whole_history` | | get the whole history of the others on a device that joined without it (16.3) |
| `autofolder` | `rule` | set a rule, or delete it when it has no `folder` (16.4), emit `autofolders` |
| `autofolders` | | emit `autofolders` |
| `sort_history` | `id` | apply a rule to what is there already, emit `sorted` with `count` |
| `fill` | `count`, `days` | store that many short texts as if they had been copied here, spread evenly over the last `days` days. Nothing is sent. Emit `filled` with `count` |
| `fill` | `items` | the same with these items: `text`, or `path` with `mime`, `w` and `h` for an image, then `ts`, and optionally `app` and `src`, the id of the member it was copied on. Emit `filled` with `count` and `ids`, in the same order |
| `count` | | emit `count` |

| `fn` of `vector` | Arguments |
|---|---|
| `kinds`, `pieces`, `read_pairing_link` | `text` |
| `clean_autofolder`, `autofolder_key` | `rule` |
| `choose_autofolder` | `rules`, `item`, with the id of the rule or `null` as `out` |
| `terms` | `query`, `today`, `first` |
| `rank_item` | `query`, `item`, `today`, `first`: `rank` of `spec/meaning.py` |
| `digests` | `clips` |
| `proof` | `private`, `transcript` (hex), `ephemeral` (b64u) |
| `pairing_link` | `uri` |
| `nearby` | `key` (hex), `day`, `device`, with `service` and `tag` in `out` |

| Event | Fields |
|---|---|
| `ticket` | additionally `link`, the content of the QR code (16.9). `uri` keeps the old form |
| `members` | each member additionally carries `waiting: true` while it follows by itself (5.3, 16.2) |
| `history_progress` | `peer`, `received`, `total` while the history of another device comes in (16.3), with `done: true` at the end |
| `taken_back` | `ids`: this device clears them from its clipboard (16.8) |
| `autofolders` | `items`: the rules this device keeps, as in the message. Also emitted when one changes |
| `count` | `texts`, `images`, `pinned` (the first two without pinned ones) and `x`, the `all` of 16.3 over everything in the history |

With `--tailnet`, the CLI starts the embedded node as soon as its listener is up (node state in the given
directory, verbose node logs in `<dir>/tailnet.log`). `--tailnet-control` points it at a test control
server (`tailnet/out/nctestcontrol`, which approves every node) and enables the node's test mode.

## 10. Remote connections (embedded Tailscale)

Optional, **off by default**. When the user turns on *Remote connection*, the app runs an embedded
Tailscale node (`tailnet/`, built on tsnet) and the user signs in to Tailscale with the **same account on
each device**. Tailscale's coordination service distributes WireGuard keys and endpoints; devices then
connect directly (NAT traversal) or, when no direct path exists, through Tailscale's DERP relays. Nearclip
runs no server. Nearclip frames stay end-to-end encrypted exactly as on the LAN (sections 3–6);
WireGuard is an additional outer layer, and DERP relays only ever see WireGuard ciphertext.

### 10.1 The node and the bridge

* Hostname `nearclip-<slug>-<id8>`: `slug` = the device name in lowercase with every run of characters
  outside `a–z 0–9` replaced by `-` (≤ 40 chars, may be empty), `id8` = the first 8 hex digits of the
  deviceId. Reference: `tailnet/bridge/hostname.go`.
* The node's state (its keys and login) lives in an app-private directory that is excluded from backups.
  No logs are uploaded to Tailscale (`TS_NO_LOGS_NO_SUPPORT`).
* The node accepts tailnet TCP connections on port **45821** and on the device's LAN listener port and
  relays each to the engine's **loopback listener** (`127.0.0.1`, any port). Engines treat sessions accepted
  there as remote and never remember their (loopback) remote address.
* Outbound, the engine connects to the bridge proxy `127.0.0.1:<proxyPort>` and sends one ASCII line
  `NCTN1 <token> <tailnet-ip>:<port>\n` (`proxyPort` and `token` come from the node status). The bridge
  answers one byte: `0` = connected (from now on the socket is a plain TCP stream to the peer), `1` = bad
  request (wrong token or not a tailnet address), `2` = unreachable, `3` = node not running; on non-zero it
  closes. The proxy only reaches tailnet addresses.
* Mobile apps stop the node whenever their networking pauses (backgrounded) and start a fresh one when they
  become active: iOS reclaims the sockets of suspended apps (tailscale/tailscale#20060).
* Android apps report the device's interfaces and default route to the node
  (`NCTailnetSetNetwork`), because Go cannot enumerate them inside the Android app sandbox
  (tailscale/tailscale#17311).

### 10.2 Addresses and discovery

* A **tailnet address** is an address in `100.64.0.0/10` or `fd7a:115c:a1e0::/48`. While its node runs, a
  device adds `{"h":<its tailnet IPv4>,"p":45821}` to `welcome.addrs` and its tailnet IPv4 to QR `h` lists.
* **Tailnet discovery:** the node lists the other nodes of the tailnet. A node whose hostname is a Nearclip
  hostname with an `id8` equal to the first 8 hex digits of a member's id is a candidate `<ip>:45821`
  for that member. (Presence flags are not required; dialing an absent node simply fails.)

### 10.3 Dialing through the tailnet

* Tailnet candidates (remembered tailnet endpoints and discovered nodes) start 400 ms after the LAN
  candidates of the same attempt (4.5).
* Each tailnet candidate is dialed through the bridge proxy when the node is running, and additionally
  directly when the device itself has a tailnet address on an OS interface (the Tailscale app is
  installed and connected to the same tailnet).
* A session is **remote** when it runs over the tailnet (proxied, dialed at a tailnet address, accepted on
  the loopback listener or accepted from a tailnet address) and **lan** otherwise. Apps show the route of
  every connected device.

### 10.4 Network changes

In addition to 4.5, a network change tells the node (`NCTailnetNetworkChanged`; on Android
`NCTailnetSetNetwork` with the current interfaces) so it re-binds its sockets and finds new paths at once.



## 11. Policy and privacy extensions (2026-10-28)

`welcome.features` advertises `policy1` and `rekey1`. An absent array means neither extension is supported; the v1 handshake and existing cryptographic vectors remain unchanged.

`clip.recipients`, when present, is an allowlist of destination device UUIDs chosen by the origin. The origin device is implicitly authorized so its own share-extension submissions can return to its history. Any other peer must not store, apply or forward the clip if it is not a recipient. A sender must not send such a clip to a peer without `policy1`, including during inventory/want catch-up. A relay preserves this field. Local per-peer preferences additionally gate outgoing content and incoming content by its original `src`. Policy changes cannot recall data already stored on another device.

All implementations expire `otp` text clips at `ts + 180000`, even when pinned, and refuse codes with `ts > now + 60000`. Pruning broadcasts ordinary deletion tombstones. Receipt, forwarding, inventory and copy actions also enforce expiry rather than depending on a timely timer tick. Clients predating these checks cannot provide this guarantee.

Device removal rotates the group key. A `rekey` message contains `previous` (the old group tag), `groupId`, `key` (base64url of the new 32-byte key) and the updated `members`. It travels only inside an already registered member session. A receiver checks the old tag and group, verifies it remains a member, persists the key, forwards the message to eligible registered sessions excluding removed peers, installs the new derived tag/auth key, then closes old sessions. Fresh handshakes use the new key. Members that were offline get it later when they can show who they are (16.2). Others, among them all peers from before 1.9, require re-pairing. Group members remain trusted administrators; this does not make previously shared information retractable.

The local disk envelope is unrelated to the wire protocol: `NCV1 || nonce[12] || ciphertext || tag[16]`, AES-256-GCM with the file's basename as associated data. Each installation uses its own local-history key, separate from the rotatable sync key.

## 12. History, formats and copied files (2026-12)

### 12.1 Features

`welcome.features` additionally advertises `clear1` (12.2), `receipt2` (12.3), `pin1` (12.4) and `fileclip1` (12.7).
Formatted text (12.5) and sensitive text (12.6) are optional clip fields that older peers ignore (section 0), so they
need no feature. A sender only uses a featured message or field with a peer that advertised it.

Several rules below compare an **elapsed time** (`ageMs`) instead of two devices' clocks: a receiver turns an age into
its own clock with `now - clamp(ageMs, 0, 30 days)`, and a relay adds the time it held the value. Clocks that are minutes
apart therefore still agree on which clips came first.

### 12.2 Clearing history (`clear1`)

"Clear history" removes every **unpinned** clip of the current group on all devices, including clips the clearing
device never received. Pinned clips (12.4) stay.

```json
{"t":"clear","id":"<uuid>","ageMs":0}
```

* Every device keeps at most one **clear marker** per group: `{id, at}` with `at` in its own clock, persisted, dropped after
  30 days (365 since 1.9, 16.3) or on a group change.
* The clearing device creates `{id: new UUID, at: now}` and applies it. **Applying** a marker deletes every unpinned clip of
  the current group whose local ordering time (6.1) is ≤ `at`, records tombstones with `ts = now`, stores the marker, and
  sends `{"t":"clear","id":…,"ageMs":now - at}` to every other open `clear1` session and
  `{"t":"del","items":[the new tombstones]}` to every session without `clear1`.
* The tombstones that applying a marker records are **clear tombstones**, persisted as such and dropped with the
  tombstone. `inv` to a `clear1` peer leaves them out of `dels`: that peer applies the marker instead, which keeps the
  clips pinned there. `inv` to a peer without `clear1` lists them like any tombstone. A clip pinned on a device the clearing
  device had not heard from yet therefore stays there, while the clearing device keeps its tombstone and does not take
  the clip back until that tombstone expires.
* Receiving `clear`: ignore it when `id` equals the stored marker's id or `now - clamp(ageMs)` ≤ the stored `at`. Otherwise
  apply `{id, at: now - clamp(ageMs)}` (forwarding excludes the session it came from).
* `inv` sent to a `clear1` peer carries the stored marker as `"clear":{"id":…,"ageMs":now - at}` and an `ageMs`
  (`now -` local ordering time) on every `clips` entry. A receiver processes `inv.clear` before `dels` and `clips`.
* Applying `inv.dels`, a receiver keeps a clip that is pinned here and whose local ordering time is ≤ its marker's `at`
  (no tombstone, no forward). Such a tombstone comes from a clear on a device that had not seen the pin yet (1.4.0 listed
  clear tombstones to every peer). A deliberate deletion of a pinned clip still reaches online devices as `del` (6.3).
* A device never requests (`want`) an inventory entry, and never stores a received `clip`, whose ordering time in its
  own clock (`now - ageMs`, or `min(ts, now)` without `ageMs`) is ≤ its marker's `at`, unless the entry or message says the
  clip is pinned (12.4). A live clip that was just copied is always newer than any marker.

### 12.3 Refused delivery (`receipt2`)

When both peers advertise `receipt2`, the named recipient of a manual clip (`receipt: true`, `recipients` = only the
recipient, `src` = the sending peer) that does **not** store it because of its own settings replies

```json
{"t":"clip_receipt","id":"<uuid>","refused":"policy"}
```

| `refused` | Meaning |
|---|---|
| `policy` | the recipient turned off receiving from this device, or receiving this kind (images, codes) from it |
| `images` | the recipient does not sync images at all |

The recipient stores nothing (no tombstone), so the same clip can still arrive later. The origin accepts a refusal like a
receipt (only on the addressed member's current session, only for its own unconfirmed manual clip), persists the
reason on the history item and shows it. Retrying the clip clears the reason; a later positive receipt replaces it.
Unknown `refused` values are shown as a generic refusal.

### 12.4 Synced pins and snippets (`pin1`)

Every stored clip has `pinned` and `pinTs` (the time of the last pin change, 0 when never changed).
A clip that was pinned before pins synced (1.3, no `pinTs`) loads with `pinTs = 1`, the oldest possible pin change: it
reaches the other devices, and any later pin or unpin there still wins.

```json
{"t":"pin","items":[{"id":"<uuid>","pinned":true,"ts":1792800000000}]}
```

* A local pin change sets `pinTs = max(now, pinTs + 1)` and sends the item to every `pin1` session that may receive
  the clip (the rules of 6.1, 6.2 and section 11 for recipients, `historyFor` and policies).
* An incoming item **wins** when `ts > pinTs`, or `ts == pinTs` and it pins a clip that is unpinned here. A winning item
  for a stored clip is applied, persisted and forwarded to the other `pin1` sessions. Items for clips that are not stored
  are remembered (at most 1,000, for 30 days) and applied when the clip arrives.
* `clip` messages to a `pin1` peer carry the stored pin state as `"pin":{"pinned":true,"ts":…}` next to `live` when
  `pinTs > 0`; the receiver applies it like an item.
* `inv` to a `pin1` peer adds `"pinned"` and `"pinTs"` to entries with `pinTs > 0`, and lists, beyond the regular
  200 entries, every pinned clip of the current group and every clip whose `pinTs` is ≤ 30 days old (at most 500 more,
  newest pin changes first). The receiver applies pin state for stored clips and requests pinned clips it lacks even
  when they are older than its retention or the 7-day window.
* Retention never removes pinned clips; clearing history keeps them (12.2); `del` deletes them everywhere. Verification
  codes and sensitive text (12.6) cannot be pinned: such items are ignored.
* A **snippet** is text the user saves in the app. It is a text clip with `"snippet":true`, created pinned
  (`pinTs = now`) and sent to every session as `{"t":"clip","live":false,"ageMs":0,…}` (older peers store it as an
  ordinary history item). It is never written to another device's clipboard, does not count as a clipboard action, and
  is never classified as sensitive. Editing a snippet deletes it and saves a new one.

### 12.5 Formatted text

A text clip may carry the same content as `html` (an HTML fragment or document, ≤ 2 MiB UTF-8) and as `rtf` (b64u of
RTF bytes, ≤ 2 MiB decoded). `text` stays the plain-text version: history, duplicate detection, verification codes and
sensitive-text detection use only `text`. A sender includes the formats the copied item offered and drops any that
exceed the limit; a receiver ignores malformed or oversized formats and keeps the clip. Writing a clip to a clipboard
writes the plain text plus every format the platform can represent: macOS and iOS `public.html` and `public.rtf`;
Windows `HTML Format` (CF_HTML) and `Rich Text Format`; Android HTML through `ClipData.newHtmlText`. Windows senders
use the CF_HTML fragment (between `StartFragment` and `EndFragment`) as `html`; Windows receivers wrap `html` in a CF_HTML
envelope, using the inner `<body>` of a full document as the fragment. Code clips (6.7) never carry formats.

### 12.6 Sensitive text

When the user's "Detect sensitive info" setting is on (default), the origin runs the detector below on every text it
copies and sets `"sensitive":"<kind>"` on the clip when it matches. Receivers never classify clips themselves, so all
devices agree. Every device:

* shows sensitive clips masked (history, toasts, notifications, widgets) until the user reveals one;
* deletes them 10 minutes after their local ordering time, broadcasting ordinary `del` tombstones; receipt, forwarding,
  inventory, catch-up and copy actions enforce the expiry without waiting for a timer;
* never pins them and never puts them in widgets.

A live sensitive clip is otherwise an ordinary clip (6.1) and is applied to the clipboard as usual. Unknown kinds are
masked as generic sensitive information.

**Detector** (`spec/sensitive.py` is the reference implementation; `spec/sensitive-vectors.json` holds the cases every
implementation must pass). Patterns are case-sensitive and use ASCII `[0-9]`, never Unicode digit classes.

1. `t` = the text without leading and trailing U+0009–U+000D and U+0020. Empty `t` or more than 8,192 UTF-8 bytes: none.
2. `privatekey` when `t` contains a match of `-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----`.
3. `token` when `t` contains a match of `(?<![A-Za-z0-9_-])(?:` *alternatives* `)(?![A-Za-z0-9_-])` with the
   alternatives `sk-[A-Za-z0-9_-]{20,}`, `gh[pousr]_[A-Za-z0-9]{36,}`, `github_pat_[A-Za-z0-9_]{22,}`,
   `glpat-[A-Za-z0-9_-]{20,}`, `xox[abprs]-[A-Za-z0-9-]{10,}`, `(?:AKIA|ASIA)[A-Z0-9]{16}`, `AIza[A-Za-z0-9_-]{35}`,
   `ya29\.[A-Za-z0-9_-]{20,}`, `(?:sk|rk)_(?:live|test)_[A-Za-z0-9]{16,}`, `npm_[A-Za-z0-9]{36}`,
   `pypi-[A-Za-z0-9_-]{50,}`, `hf_[A-Za-z0-9]{30,}`, `SG\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}`,
   `eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}` and `[0-9]{8,10}:AA[A-Za-z0-9_-]{33}`.
4. `card` when a **candidate** has 13–19 digits once separators are removed, passes the Luhn check and its digits start
   with `4`, `5[1-5]`, `2[2-7]`, `3`, `6` or `9`. Candidates are the matches, in `t`, of
   `(?<![0-9A-Za-z])[0-9]{13,19}(?![0-9A-Za-z])`,
   `(?<![0-9A-Za-z])[0-9]{4}(?:S[0-9]{4}){2,3}(?:S[0-9]{1,4})?(?![0-9A-Za-z])` and
   `(?<![0-9A-Za-z])[0-9]{4}S[0-9]{6}S[0-9]{4,5}(?![0-9A-Za-z])`, each with `S` once a space and once a hyphen.
5. `rrn` (Korean resident or foreigner registration number) when `t` contains a match of
   `(?<![0-9])[0-9]{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12][0-9]|3[01])-[1-8][0-9]{6}(?![0-9])`.

The first matching rule wins. Passwords are not detected: password managers already mark them (section 8).

### 12.7 Copied files (`fileclip1`)

Files copied in Finder or File Explorer reach the other computers ready to paste. Desktop apps watch the clipboard for
file URLs (macOS `public.file-url`, Windows `CF_HDROP`); a copied folder is sent as `<name>.zip`. A copy forms one
**batch** of at most 20 files and 200,000,000 bytes (larger copies are not sent) while syncing is on and the user's "Send
copied files" setting is on (default on). The batch is offered with section 6.8 to every member that is connected at copy
time, advertises `fileclip1` and passes the send policy; each `file_offer` carries

```json
{"t":"file_offer","id":"<uuid>","name":"Report.pdf","size":123,"sha":"…","clip":{"batch":"<uuid>","count":2,"total":4567,"ageMs":0}}
```

with `ageMs` measured from the copy each time the offer is (re)sent.

* The receiver remembers `batch`, `count`, `total` and `copiedAt = now - clamp(ageMs)` with each file. It accepts all
  files of a batch automatically when the receive policy allows it, its "Receive copied files automatically" setting is on
  (default on for computers, off for phones and tablets), `total` is within its limit (14.6) and the storage check passes.
  Otherwise the files wait for the user, who accepts or declines the batch as a whole.
* Only the newest waiting batch of a member matters. When a batch from a member starts waiting, the receiver SHOULD
  decline that member's older batches whose files all still wait, and SHOULD decline a new batch that is older
  (`copiedAt`) than one already waiting. Declining tells the sender, which closes those files too, so copies nobody
  opens fill neither journal (a phone that asks first would otherwise refuse every file once its journal is full).
* When every file of a batch is complete, the receiver reports the batch with `apply = true` if `copiedAt` is at least
  as recent as its last clipboard action (6.1) and syncing is on. Computers then export the files to an app-owned temporary
  folder and write them to the clipboard as files (marked as Nearclip's own write, so they are not sent back); that counts
  as a clipboard action. Phones keep them in the received-files list.
* Copied files never enter clipboard history, inventory or forwarding.

### 12.8 Devices that need pairing again

After a key rotation (section 11) a member that missed it can no longer connect. Implementations SHOULD report a
member as needing pairing again (`repair`) while it is not connected and either

* `rekey`: this device installed a rotated key at `rekeyedAt`, the member has not had a session since, and at least 30 s
  have passed (so devices that only reconnect are not flagged); or
* `mismatch`: DNS-SD shows a service with the member's id and a different group tag, unless it is the tag of a previous
  group or an old key and the member is still waiting there (5.3, 16.2).

Apps show "Reconnect needed" with a way to pair it again. The state clears when the member connects.

### 12.9 Storage

Apps show the local storage used by received files (6.8) and by images in history, and let the user delete all
received files on that device. This is local; nothing is sent.

## 13. Additions in 1.6

### 13.1 Features

`welcome.features` additionally advertises `open1` (13.2), `status1` (13.3) and `imgtext1` (13.4). These messages travel only
on the registered session with a peer that advertised the feature. Only `imgtext` is forwarded. A device whose "Search text
in images" is off does not advertise `imgtext1`.

### 13.2 Opening a link on another device (`open1`)

```json
{"t":"open","id":"<uuid>","url":"https://example.com/article","ageMs":0}
{"t":"open_result","id":"<uuid>","result":"opened"}
```

* Sent to one connected device the user picked. It is not a clip: nothing is stored or relayed.
* `url` is at most 8,192 bytes of UTF-8 without whitespace or control characters. Either absolute `http` / `https` with a
  non-empty host, or `tel:` followed by 3–20 characters of `0-9 + * #`.
* The receiver answers `refused` when the URL is not valid, "Open links from my devices" is off, its policy for the
  sender has receiving off, `clamp(ageMs)` is over 60 s, or the sender asked more than 10 times in a minute. Computers
  refuse `tel:`. Otherwise the app opens the link and the answer is `opened`, `tap` when the user has to tap a
  notification first (Android in the background), or `failed` when the system could not open it.
* An `id` seen in the last 10 minutes gets the same answer again and is not opened twice.
* The sender reports a failure when no answer arrives within 5 s, the session closes or `result` has any other value.

### 13.3 Battery level (`status1`)

```json
{"t":"status","battery":82,"charging":true}
```

Devices with a battery send this after the `welcome` exchange and again when `charging` changes or `battery` (0–100) moved by
5 or more since the last message, at most once a minute per session: a change within that minute is sent when it is over.
Receivers keep it in memory while the session is open and ignore levels outside 0–100. Devices without a battery send
nothing.

### 13.4 Text in images (`imgtext1`)

Devices recognize the text of image clips locally, so that history search finds it. The result is stored with the clip,
encrypted like the rest of the history, and shared with the other devices so that phones do not repeat the work.

```json
{"t":"imgtext","items":[{"id":"<clip uuid>","text":"Invoice 2024-113\nTotal 42,000"}]}
```

* `text` is at most 8,192 bytes of UTF-8 (cut at a character boundary), lines joined with `\n`. The empty string means
  that the image was read and has no usable text. A message carries at most 50 items.
* When the sensitive-text detector (12.6) matches the whole text or any of its lines, the text is replaced by the empty
  string before it is stored or sent.
* A new result goes to every `imgtext1` session that may receive the clip (6.1, section 11, `historyFor`). A receiver
  stores an item when the clip is an image of the current group and has no result yet, or, since 1.7, an empty one while the item
  has a text (another device may read more languages), and then forwards it to its other `imgtext1` sessions. Everything else is ignored.
* `inv` entries (6.2) for `imgtext1` peers carry `"txt":true` on images that have a result (since 1.7 `"txt":false` when it is empty). After
  processing an `inv`, a device sends its results for the listed images without `txt`, and its texts for the ones with
  `"txt":false`. After sending the last chunk of an image clip to an
  `imgtext1` peer, it sends the result if it has one.

### 13.5 Photos without their location

With "Remove location from photos" on (default), the origin removes GPS metadata from an image clip **before** computing
`size` and `sha`. `spec/image_location.py` is the reference and `spec/image-location-vectors.json` has the vectors: the
EXIF GPS directory is emptied in place, XMP packets that mention GPS are dropped, and metadata that cannot be parsed is
dropped as a whole. The picture data is copied unchanged, so nothing is recompressed. Stray bytes and a cut-off end, which
programs overlook, do not bring back a location that was found. A copied image that is too large for
a clip and goes as a file transfer instead is treated the same way. Other files (6.8, 12.7) are never changed. Apps that
compare a copied image with the newest clip by its bytes compare the image without its location.

### 13.6 Connection check

A check forgets all back-off, dials every disconnected member at once and reports after all are connected or 6 s have
passed. The state of a member is the first that applies:

| State | Meaning |
|---|---|
| `connected` | has a session (with its route) |
| `waiting` | follows a merge when it connects (5.3) |
| `pairing` | reported by 12.8, or it answered `group_mismatch` during the check |
| `blocked` | DNS-SD shows it with this group's tag, but no connection opened |
| `missing` | nothing answered at any known address |

### 13.7 Text tools

`spec/text_tools.py` is the reference for four functions that have to give the same result on every platform, with the vectors
in `spec/text-tools.json`.

* **links**: a text that is one `http(s)` link, without tracking parameters. The rest of the link is not re-encoded. With
  "Remove tracking from links" on (default off), a link copied on this device is cleaned before it is compared with the
  newest clip and becomes a clip itself, without its HTML and RTF, which would still carry the original link.
* **colors**: `#RGB`, `#RGBA`, `#RRGGBB`, `#RRGGBBAA`, `rgb()`, `rgba()`, `hsl()` and `hsla()` as HEX, RGB and HSL.
* **placeholders**: `{date}`, `{time}`, `{weekday}` and `{clipboard}` in snippets. They are stored and synced as written and
  replaced on the device that copies the snippet, in its language. `{clipboard}` is the newest text in the history of the
  current group that is neither a snippet, a code nor sensitive.
* **actions**: links, email addresses, phone numbers, Korean road addresses and dates in a text. Apps may add addresses
  that the operating system recognizes.

## 14. Additions in 1.7

### 14.1 Features

`welcome.features` additionally advertises `folder1` (14.3), `title1` (14.4) and `rules1` (14.5). These messages travel only on the
registered session with a peer that advertised the feature. Older peers ignore the new fields below (section 0).

New fields of a clip (6.1):

| Field | Kind | Meaning |
|---|---|---|
| `app` | all | name of the app it was copied from, at most 60 code points (14.2). Absent when unknown, on codes, sensitive text and snippets, and with "Remember the app" off at the origin |
| `replaces` | text | on a snippet: the id of the snippet this one is an edit of. A device moves what it keeps for that id (keyboard shortcuts) to the new one. An edit saves the new snippet first and then deletes the old one |

`inv` entries (6.2) of image clips carry `"k":"image"`, so that a device can apply its own retention for images before it asks for them.
Retention is a setting per kind, text with links and images. A device that drops a caught-up clip because it is older than its
retention remembers the id while it runs and does not ask for it again.

### 14.2 Names

`one_line(text, n)` in `spec/group_rules.py`: Unicode NFC, every run of white space as one space, without control characters and without the
marks that hide or reorder text, cut to n code points, no spaces at the ends. Folder names use n = 40, app names 60, titles 200.
Of a very long text only the beginning counts, at least 8 · n visible characters. Senders and receivers both apply it. The vectors are in
`spec/group-rules.json`.

### 14.3 Folders for pinned items (`folder1`)

A folder is a name that pinned clips carry. It exists as long as a pinned clip is in it, so folders need no list of their own and
two devices that make the same folder have made one. Every stored clip has `folder` (a name, empty for none) and `folderTs` (the time of its
last change, 0 when never changed), separate from the pin state.

```json
{"t":"folder","items":[{"id":"<uuid>","name":"Work","ts":1792800000000}]}
```

* A local change sets `folderTs = max(now, folderTs + 1)` and sends the item to every `folder1` session that may receive the clip. Renaming a
  folder is a change of every clip that carries its name, pinned or not, sent in messages with at most 200 items each. Deleting a folder
  empties the name.
* An incoming item **wins** when `ts > folderTs`, or `ts == folderTs` and its name is greater in UTF-8 byte order. A winning item for a stored
  clip of the current group is applied, persisted and forwarded to the other `folder1` sessions. Items for clips that are not stored are
  remembered like pins (12.4: at most 1,000, for 30 days).
* `clip` messages to a `folder1` peer carry `"folder":{"name":…,"ts":…}` next to `live` when `folderTs > 0`. `inv` entries carry `"folder"` and
  `"folderTs"` then. The receiver applies both like an item.
* Unpinning keeps the folder, and a clip that is pinned again returns to it. Codes and sensitive text are in no folder. Apps show folders of pinned clips only. An edited snippet
  is created with the folder of the old one.

### 14.4 Titles of links (`title1`)

With "Show titles of links" on (default **off**), a device reads the title of the page behind a link that was copied **on it**. Other devices
get the result and never open the page.

* `spec/link_titles.py` is the reference, with vectors in `spec/link-titles.json`. `to_read` gives the address to open: the link without tracking
  parameters (13.7), and only when it is `https` on the usual port of a public name and nothing in it looks as if it worked only once,
  such as a password reset, a sign-in, an invitation or a long key. `page_title` finds `og:title`, else `twitter:title`, else `<title>`.
* The request is one `GET` without cookies, credentials, referrer or cache, with `Accept: text/html`, the user's languages in `Accept-Language` and
  `User-Agent: Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)`. It runs no scripts and loads nothing else. At
  most 5 redirects, each to an address that passes the same check without the step that removes tracking, 8 s in all and 2 MiB
  of the body (1 MiB before 1.8). Only status 200 with `text/html` or `application/xhtml+xml` counts. A device SHOULD stop reading once it has
  `og:title` and a picture (15.3), because the rest of a page can be a megabyte.
* The host has to pass the check twice: as it is written, and in the ASCII form in which the system looks it up. There a full-width digit is a
  digit and a soft hyphen nothing. A public name that leads into the local network needs no check of its own, because no request is sent
  before the server has shown a valid certificate for that name.
* When the network fails it is tried once more after 60 s. A title that is empty or says no more than the link or its host is no title. The
  scheme, a leading `www.` and a slash at the end make no difference there.

```json
{"t":"title","items":[{"id":"<clip uuid>","title":"Nearclip: one clipboard for your devices"}]}
```

* A message carries at most 50 items. A new title goes to every `title1` session that may receive the clip. A receiver applies
  `one_line(…, 200)` and stores it when the clip is a link (`is_link` in `spec/group_rules.py`) of the current group and has no title yet, and
  then forwards it to its other `title1` sessions. Everything else is ignored.
* `inv` entries for `title1` peers carry `"ttl":true` on clips with a title. After processing an `inv`, a device sends its titles for the
  listed clips without `ttl`. After sending a `clip` to a `title1` peer, it sends the title if it has one.

### 14.5 What a device gets (`rules1`)

A **rule** says which kinds one device of the group gets and at what times. The user sets it on any device and every device keeps to it.

```json
{"t":"rules","items":[{"device":"<id>","ts":1792800000000,"kinds":["link"],"when":{"days":[1,2,3,4,5],"from":540,"to":1080}}]}
```

* `kinds`: any of `text`, `link` (`is_link`), `image`, `file` (copied files, 12.7) and `code` (6.7). Absent: all of them. `when`: days (1 = Monday) and
  the minutes of the day between which something has to be copied, `to` not included. `to` before `from` ends on the next day, and equal values
  mean 24 hours. Absent: always. An item with neither removes the rule. `clean_rule` in `spec/group_rules.py` drops unknown kinds and rejects
  malformed items. A later version that adds kinds needs a feature of its own.
* Every device keeps the rules of the active members and sends them all right after `welcome`, before `inv`, and a changed one at once. The
  rule with the greater `ts` wins, of two with the same `ts` the one with the greater `rule_key` (`spec/group_rules.py`), and is forwarded to the
  other `rules1` sessions. A local change sets `ts = max(now, ts + 1)`. Rules of devices that are not in the group are dropped. A device that
  joins or merges into a group takes the union.
* Before a device sends a clip, an inventory entry, an announcement (6.6) or a copied batch to a peer, and before it forwards pins,
  folders, texts or titles of a clip, it asks `allows(rule of the peer, kind, weekday, minute)` with the local ordering time of the clip in its own
  time zone. The answer stays the same later, so what was copied outside the hours never follows. Snippets are not copied, so
  only their kind counts.
* A device also applies its own rule to clips and copied batches it receives, with 2 minutes of slack at both ends of the hours, because a
  sender may be older. It drops them without a tombstone. Local policies (section 11) apply in addition.
* What the user sends to one device by hand (`receipt`, file transfers that are no copied batch, links to open) goes there whatever the rule says.
* When the excluded member's record says an `app` version before 1.7.0 or none, the origin also leaves it out of the clip's `recipients`
  (section 11), so that a relay without `rules1` does not pass the clip on.

### 14.6 Files that arrive by themselves

This replaces the fixed limit of 30,000,000 bytes in 6.8 and 12.7. A device has two limits, the largest size it takes without asking on an
ordinary connection (default 30,000,000 bytes) and over mobile data (default 10,000,000 bytes). Each can be 0 (never) or unlimited.
`reception` in `spec/group_rules.py` decides for the bytes that are still missing, of a file or of a whole copied batch:

| Result | Meaning |
|---|---|
| `accept` | taken at once, when the storage check passes |
| `wifi` | it would be taken on an ordinary connection. It stays offered and is accepted as soon as the connection is one |
| `ask` | waits for the user |

* The connection counts as mobile data when the operating system reports the default network as metered (Android), expensive (Apple) or
  fixed or variable in cost (Windows) **and** the session with the sender is `remote` (section 10). Files between devices on the same network never use it.
* The decision is repeated when the network or the session changes. A file that is on its way and would now be `wifi` pauses (`file_pause`, 6.8)
  and continues by itself. A file the user accepts while it would use mobile data goes on over mobile data. One that was accepted on an ordinary
  connection pauses on mobile data unless what is missing fits the limit there.
* For a copied batch counts what its first offer announced. Files beyond that count or size, and offers of the same batch that announce something
  else, are declined, because the limit or the user took it for less.
* Nothing changes for the sender.

### 14.7 Backup

A backup is one file (`.nearclip`) with history, pinned items, snippets and their folders, locked with a password. It has no keys, no members, no settings
and no received files, and leaves out codes, sensitive text and images whose file is missing. `spec/backup.py` is the reference and `spec/backup-vectors.json`
has the vectors. Of several copies of the same content it holds the pinned one, else the newest.

```
file      = "NCBK" || 0x01 || u32(length of header) || header || record …
header    = {"kdf":"pbkdf2-sha256","iterations":600000,"salt":b64u(16 random bytes)}      at most 4,096 bytes
key       = PBKDF2-HMAC-SHA256(NFC of the password in UTF-8, salt, iterations, 32 bytes)   at most 5,000,000 iterations
record    = u32(length) || AES-256-GCM(key, nonce = 0x00000000 || u64(number of the record from 0), aad = header, plaintext)
plaintext = 0x01 || JSON   or   0x02 || clip id (36) || u32(chunk index) || at most 1 MiB of the picture
```

Records in this order: `{"t":"backup","v":1,"created":…,"app":…,"platform":…,"clips":n,"pinned":n,"images":n}`, then for every item
`{"t":"clip","clip":{…},"at":<local ordering time>,"pin":{"pinned":…,"ts":…},"folder":{"name":…,"ts":…},"title":…,"imageText":…,"srcName":…,"srcPlatform":…}`
with the chunks of an image right after it, and at last `{"t":"end","clips":n}`. `clip` has the fields of 6.1 without `historyFor`, `recipients` and
`receipt`. Fields without a value are left out.

Reading fails with `format` (no backup), `version` (a newer one), `password` (the first record does not open) or `damaged` (anything else). The whole file is
checked before anything is restored.

**Restoring** an item:

1. Codes and sensitive text are skipped. When the id is in the history, or an item with the same text or image, it counts as **known**: nothing is
   added, and a pinned item pins the one that is there.
2. An id with a tombstone gets a new UUID. The user deleted that item on some device, and restoring it is the newer wish. The same happens
   when such a deletion only arrives after the restore, in a `del` or an `inv`, with a `ts` before the moment the item was restored. This is done
   once per item: nobody knew the new id before, so a deletion of it always counts.
3. The item belongs to the current group, with the tokens of the current members in `historyFor`, and keeps its ordering time. Retention counts from
   the moment it was restored. The clear marker (12.2) does not keep it out, but a later "Clear history" includes it. Restored items do not count
   toward the limits of section 7, so that they do not push out what is there. A device may keep as many of them again.
4. Pinned items are sent like new snippets (12.4) with their pin and folder. `pinTs` is the one of the backup, or now for a new id. Other
   restored items stay on this device: they are not in `inv` and are not sent. One that is pinned later is sent as a whole.

### 14.8 Clearing the clipboard

A code that Nearclip wrote to a clipboard is cleared from it when the code expires (section 11). Sensitive text (12.6) is cleared 3 minutes after Nearclip
wrote it or, on the device where it was copied, after it was copied. Only a clipboard that still holds it is cleared, which means that the system reports
no change since. When the same text is copied again, its time starts again. A device that cannot see its clipboard in the background looks again when it
can. "Clear them from the clipboard too" turns this off for sensitive text (default on).

## 15. Additions in 1.8

### 15.1 Features

`welcome.features` additionally advertises `keyword1` (15.2) and `linkpic1` (15.3). These messages travel only on the registered session with a
peer that advertised the feature. Older peers ignore the new fields below (section 0).

### 15.2 Keywords (`keyword1`)

A keyword is a word the user gives an item so that the search (15.4) finds it, whatever is in it: "account" for a number, "map" for a picture.
Every stored clip has `keywords` (a list, empty for none) and `keywordsTs` (the time of its last change, 0 when never changed), separate from the pin
state and the folder.

```json
{"t":"keywords","items":[{"id":"<uuid>","words":["account","bank"],"ts":1792800000000}]}
```

* `clean_keywords` in `spec/search.py` makes the list as it is stored and sent: names (14.2) of at most 20 code points without a `#` in front, none
  twice in the sense of the search, and at most 8. Senders and receivers both apply it. The vectors are in `spec/search.json`.
* A change replaces the whole list. A local one sets `keywordsTs = max(now, keywordsTs + 1)` and sends the item to every `keyword1` session that may
  receive the clip, in messages with at most 200 items each.
* An item with keywords is one the user wants to keep. A local change that leaves a clip with keywords therefore also pins it, as in 12.4, when it
  is not pinned. Devices from before 1.8 keep it for the same reason. Unpinning keeps the keywords, but the clip then ages like any other, and
  taking all keywords away does not unpin it.
* An incoming item **wins** when `ts > keywordsTs`, or `ts == keywordsTs` and its `keywords_key` (`spec/search.py`) is greater in UTF-8 byte order. A
  winning item for a stored clip of the current group is applied, persisted and forwarded to the other `keyword1` sessions. It changes no pin. Items
  for clips that are not stored are remembered like pins (12.4: at most 1,000, for 30 days).
* `clip` messages to a `keyword1` peer carry `"keywords":{"words":[…],"ts":…}` next to `live` when `keywordsTs > 0`. `inv` entries carry `"words"` and
  `"wordsTs"` then. The receiver applies both like an item.
* Codes and sensitive text have no keywords: such items are ignored. An edited snippet is created with the keywords of the old one.
* A backup (14.7) has `"keywords":{"words":[…],"ts":…}` in its records of clips. A restored item gets them like its folder. One that is there
  already gets them, with their time, when the backup has it pinned and it never had any here, whether or not it was pinned here.

### 15.3 Pictures of links (`linkpic1`)

With "Show previews of links" on (the setting of 14.4 under a new name, still **off** by default), a device that reads the title of a page also gets the
picture the page offers for previews. Other devices get the result and never ask for it.

* `page_picture` in `spec/link_titles.py` finds the address: `og:image:secure_url`, else `og:image`, `og:image:url`, `twitter:image` or
  `twitter:image:src`, completed with the address the page came from after redirects. It has to be `https` on the usual port of a public name, checked
  twice like the one of the page (14.4). It may look like a key, because the page gives it to every visitor. The vectors are in `spec/link-titles.json`.
* The request is one `GET` like the one for the page, with `Accept: image/jpeg,image/png,image/webp,image/gif` and without `Accept-Language`. At most 5
  redirects, each to an address that passes the same check, 8 s in all and 5 MiB. Only status 200 with one of these four types counts, and a picture that
  is cut off is none. It is not tried again for this copy. When the picture could not be loaded, a later copy of the link tries once more.
* The device decodes it with the decoder of the operating system, at a reduced size and only when its header says at most 50 million pixels and both
  sides have at least 64. What it keeps is a new JPEG on white with at most 640 pixels on the longer side and 80,000 bytes, the first frame of a moving
  picture. Metadata does not come along.

```json
{"t":"linkpic","id":"<clip uuid>","data":"<b64u of the JPEG>"}
```

* A new picture goes to every `linkpic1` session that may receive the clip. A receiver stores it when the clip is a link of the current group and has no
  picture yet, and `data` has at most 100,000 bytes and begins with `FF D8 FF`. It then forwards it to its other `linkpic1` sessions. Everything else is
  ignored. The picture is stored like the images of the history, encrypted and next to it, and goes with the clip.
* `inv` entries for `linkpic1` peers carry `"pic":true` on clips with a picture. After processing an `inv`, a device sends its pictures for the listed clips
  without `pic`, after everything else it has to send for this `inv`. After sending a `clip` to a `linkpic1` peer, it sends the picture if it has one.
* A device remembers on its own that a page has no picture. A link that is copied again gets the title and the picture of the earlier copy when that was
  read, and the page is not opened again.
* Pictures of links are in no backup and do not count as images: retention, rules (14.5) and storage treat the clip as the link it is.

### 15.4 Search

`rank` in `spec/search.py` decides which items a search shows and which come first, and `find` which piece of a text a word stands for. The vectors are in
`spec/search.json`. The fields of an item are its text (what is shown of it while it is masked), title, app, folder, the name of its device, the
text in an image when "Search text in images" is on, and the word for its kind when it is an image. A link has one more, its address with letters in place of
their codes (`legible` in `spec/link_titles.py`): "대한민국" finds `https://ko.wikipedia.org/wiki/%EB%8C%80%ED%95%9C%EB%AF%BC%EA%B5%AD`.

* Every word of the search has to be in one of the keywords or fields. Capitals and full-width forms make no difference. A `#` in front of a word is
  left out where keywords are compared, because they are shown with one.
* Korean is compared the way it is typed. The last syllable stands for everything it can still become, so "계ㅈ" and "계조" find "계좌" and "각" finds
  "가구". A consonant stands for every syllable that begins with it: "ㄱㅈ" finds "계좌". The two letters of "ㄳ" count one by one.
* Items with a keyword that is exactly the search come first, then those with one that begins with it, then the others, each in their usual order.

## 16. Additions in 1.9

### 16.1 Features

`welcome.features` additionally advertises `identity1` (16.2), `days1` (16.3) and `autofolder1` (16.4). The messages of 16.3 and 16.4 travel only on the registered
session with a peer that advertised the feature. Older peers ignore the new fields below (section 0).

### 16.2 Members that were away when the key changed (`identity1`)

Removing a device changes the key of the group (section 11). Until 1.8 every member that was off at that moment had to be paired again. The removed device
knows the old key, so knowing it is not enough to be given the new one: a member also has to show who it is.

* Every installation has a P-256 key pair, its **identity**. It is made at the first start and kept like the group key. The public key is in the member record as
  `"key"` (b64u of the 65 bytes).
* Merging records (1.1) treats `key` by itself. The one that is known stays. Only a record with a later `addedAt` brings another one, which means that the device was
  paired again. A record without a key takes none away. A key that was not known is taken from any record of that device, also from one that is not newer, and is
  passed on with the record: versions before 1.9 leave it out when they pass records on. A device that hears of another key of its own sends its record with a later
  `addedAt` and `updatedAt`, at most once a minute.
* Every `welcome` carries `"proof"`: `proof` in `spec/devices.py` of the own identity key, the ephemeral key of the peer and `TH` (4.1), with vectors in
  `spec/devices.json`. On a session that uses an old key it also carries `"gt"`, the tag of the sender's current key, when that is another one, and `"moved":true` when that
  is the key of another group.
* **Shown keys.** A key that a member has shown with the right `proof` on a session with the current key of the group is its key, whatever is known, and no record brings
  another one after that. The device keeps this for itself. So whoever says that a member has another key cannot come back as that one where the real one has been seen.
* **Paired here.** A device also remembers whom it was itself paired with, on either side, and the key that one had then, until it is removed, or the device leaves the group or joins another one
  by pairing. When the whole group moves to another one (5.3), it stays.
* **Keys in doubt.** When a shown key, or the one in a record, takes the place of another one, the device was set up anew, or somebody who still is in the group speaks for it to come back as
  that one after its own removal. Nobody can tell. Until the member shows the same key again on a session with the current key at least 30 days later, or is paired here, the device leaves that
  key out of the records it sends, because the others would take it for certain, and does not give a new key for it. The one from when the member was paired here still counts. `repair` (12.8) names
  such a member when it has missed a new key.
* **Old keys.** A device that installs a new key for its group keeps the tag and the `authKey` of the one before, with `waiting`, the members of the new list without
  itself, and `gone`, the ones that the new list removes. A member leaves `waiting` when it opens a session with the current key, and for good when it is removed. Nobody
  comes back into a `waiting`, whatever a record says.
* A member `hello` with the tag of an old key is answered with that key when the member is waiting there and its `key` is known. A waiting member with a known key that answers
  `group_mismatch`, or shows another tag than the current one in DNS-SD, is dialed with it. As in 5.3, the session only hands over the group: a `welcome` with an empty `members` list,
  then, **if the `proof` in the peer's `welcome` is right** for the key known here or the one from when it was paired here, a `rekey` with the old tag in `previous` and the current
  key and members, then `bye`. It is a `group_merge` when this device has moved to another group in the meantime. Its list has everybody who is `gone` from the old key of the session
  on as removed, also those that the group does not know. The limit of 6 handovers in an hour counts what was given, and no session without the right proof.
* The peer sees `gt` in the `welcome`. It does not count the session as a connection, waits up to 15 s for the message and takes it when it is an active member of the list, the sender
  is one, too, and has shown the key that it has in the list. A `group_merge` on such a session can also be for the group that the peer is in already, when both have left the one of the
  old key for it.
* When both `welcome`s of a session with an old key have the tag of the current key of the other one, somebody else has given it to the member meanwhile. Its tag in DNS-SD can still be the
  one from before. The session ends with `bye`, and the two connect again with the current key, whatever is advertised.
* **Both have a new key**, because each removed a device while the other was away. Then both `welcome`s have `gt`. When exactly one of them has `moved`, that one sends its group, or
  else the one with the greater tag in byte order. The other one takes it as above.
* **The members that come with a key.** Somebody who was removed can have told a device anything before it heard of that: that a member has another key, that there is one more, or that
  it was added again itself. So the list that a device gets while it waits for a key replaces its records, whatever the times say, and it forgets what it was shown and what it doubted. Of the
  members that the list lacks only those stay that were paired here, with the key they had then. A member that is removed in the list is removed here, with a time after the one known here, also
  in the list of an ordinary `rekey`.
* When both had a new key, only those stay who are active in both lists, with the key that both have or else the one from when they were paired here, and those who were paired here. Whoever is
  `gone` from the old key of the session on is out. Members of another group that are not known here come back through the devices they were paired with. Then the key is always **changed once
  more**, because one of them can know the one that has just come. When nobody is `gone` here and the other one has moved to another group, it is only that move (5.3), and the key stays.
* A key that comes from a device that was away, or goes to one, is not passed on to the members that are connected at that moment. Their sessions end, and they come back and show who
  they are. In any case a `rekey` or `group_merge` only goes to members that have shown the key that is known of them, or have none.
* A record that brings a removed member back with a time more than 2 days ahead is refused: the removal gets a later time and goes back to the sender.
* An old key is deleted when nobody waits for it, after 365 days, and when the device leaves or joins another group by pairing. At most 16 are kept. The previous groups of 5.3 are
  no longer deleted when one of their members is removed: from then on they need a proof as well.
* `repair` (12.8) does not name members that are waiting and have a known key. They come back by themselves.

### 16.3 The whole history (`days1`)

An inventory (6.2) covers the last days. Devices with `days1` also compare everything else, so that a device that was away for long, or a new one, gets all of it. The day of a
clip is `floor(ts / 86,400,000)`, from its time at the origin, which is the same everywhere.

* `inv` carries `"all"`, the value `all` of `digests` in `spec/devices.py` (vectors in `spec/devices.json`), over every clip that the sender could send to the peer as history:
  of the current group, allowed for the peer (6.2, section 11, 14.5), no restored item that stays here (14.7) and no image above the limit for catch-up.
* After everything else for an `inv`, a device compares `all` with the same value over what it could send to the peer, and with the last one of this peer it has finished with. If it is
  neither, it looks for what is missing:

```json
{"t":"want_days"}
{"t":"days","items":[{"d":20812,"n":34,"x":"1931cff225970927"}]}
{"t":"want_days","list":[20812,20811]}
{"t":"day","d":20812,"clips":[{"id":"…","ts":1798200000000,"ageMs":4200000}],"last":true}
{"t":"want","ids":["…"],"mark":7}
{"t":"wanted","mark":7}
```

* `want_days` without a list is answered with the days, newest first and at most 5,000. The device leaves out the days before its retention begins, and those whose `x` is its own for
  that day or the one it has finished with. Of the others it asks for at most 14 at a time, with at most 1,000 clips together or one day, the newest first.
* `day` has the entries of an inventory, at most 1,000 in a message and `last` in the last one of the day. They are treated like those of an `inv`, with two differences. An id with a
  tombstone is answered with a `del`, so that a deletion also reaches a device that was away for longer than tombstones are listed. That does not go for a clear tombstone (12.2): the clip is
  still pinned there. And a device whose history is full (section 7) does not ask for unpinned clips that are older than all it has of that kind.
* What is missing is requested with `want`, with a `mark` of the device's choice in the last one. The peer answers `wanted` with it after the last clip of that message. Only then the
  device asks for the next days. What was finished with is remembered while the app runs.
* What the device has requested from this session, and an image that is on its way in it, is not requested again, neither for a day nor after another `inv`. When the session ends before all of it has
  come, the device forgets what it has finished with for this peer.
* Clips that come this way are not forwarded (6.1). When something new came, the device sends its other `days1` sessions a new `inv` in the end.
* Between `days1` peers, ages (6.1, 12.1) count up to 3,650 days instead of 30. Tombstones and the clear marker are kept for 365 days. `inv` still lists the tombstones of the last 30
  days, and a marker that is older only goes to `days1` peers, because others would take it for one of 30 days ago.
* **A new device** that joins without a `historyToken` (6.2) gets the whole history this way. One that joined with a token can drop it later: it sends its record without the token to all sessions,
  and then `want_days`.

### 16.4 Folders that fill themselves (`autofolder1`)

A rule puts what is copied into a folder (14.3), and pins it: colors into "Colors", links with "github.com" into "Work".

```json
{"t":"autofolders","items":[{"id":"<uuid>","ts":1798200000000,"at":1798200000000,"folder":"Work","kinds":["link"],"words":["github.com"],"apps":["Safari"],"src":["<device id>"]}]}
```

* `kinds`, `words`, `apps` and `src` (devices it was copied on) are optional, and at least one is there. All that are there have to fit, of each list one thing. `ts` is the time of the last change,
  `at` the one when the rule was made. An item without `folder` says that the rule was deleted.
* `clean_autofolder`, `autofolder_key`, `fits_autofolder` and `choose_autofolder` in `spec/kinds.py` are the reference, with vectors in `spec/kinds.json`. Of several rules that fit counts the one that
  names more, then the one that was made first.
* Every device keeps the rules and sends them all right after those of 14.5, and a changed one at once. The one with the greater `ts` wins, of two with the same `ts` the one with the greater
  key, and is forwarded to the other `autofolder1` sessions. A local change sets `ts = max(now, ts + 1)`. A device keeps at most 200, and deleted ones for 365 days. A device that joins or
  merges into a group takes the union.
* The device on which something is copied applies them, before it sends the clip: a folder and a pin of that moment, which travel with the clip like any others (12.4, 14.3). What it learns later
  about its own clips, the text in an image or the title of a link, counts too, unless the pin or the folder was changed since. Codes, sensitive text and snippets are left alone.
* A user can apply a rule to what is there already. That is a change of the pin and the folder of every clip that follows this rule and never was in a folder.

### 16.5 What a text is

`kinds` in `spec/kinds.py`: a text is a `link`, or it is `text` and can also be or contain a `color`, an `email` address, a `phone` number, an `address`, a `date` and the number of a bank
`account` (Korean ones next to the name of a bank or a word such as "계좌", and IBANs). The search (16.7), the filters and the rules of 16.4 use it. The kind of an image is `image`. Nothing of it is sent.

### 16.6 Pieces of a text

`pieces` in `spec/kinds.py` takes a text apart for pasting in order (DESIGN 9.1): with tabs in it into its cells, row by row, otherwise into its lines, without the empty ones.

### 16.7 Words that mean something in the search

`terms` and `rank` in `spec/meaning.py`, with vectors in `spec/meaning.json`, add to 15.4 that words and phrases can stand for a kind ("전화번호", "phone number") or for days ("어제", "last week",
"12월 24일"), in all languages of the app at once. An item fits when every word is found as before, or its kind or its day is the one that is meant. Items that only fit this way come after the
others. The day of an item is the one of its ordering time in the time zone of the device, and a week begins as in the user's calendar.

### 16.8 Taking back

"Take back" deletes items on all devices and also clears them from the clipboards that still hold them. The items in `del` carry `"back":true` then, and so do their tombstones in `inv`, so that a
device that connects later does the same. A device keeps the mark with the tombstone and passes it on.

A receiver clears its clipboard when it holds one of these items: the last thing Nearclip put there or, on the device where it was copied, the last thing that was copied, and the system reports
no change since (14.8). Where it knows what was there before (DESIGN 8.3), it puts that back. This counts also when the history no longer has the item. Versions before 1.9 only delete the item.

### 16.9 One QR code

A phone without Nearclip can do nothing with `nearclip://`. The QR code of 5.1 therefore holds the address of a page, with the same values behind the `#`, where no server gets them:

```
https://ivlis-studio.github.io/nearclip/pair/#v=1&id=…&nm=…&pf=…&h=…&p=…&s=…
```

* The page offers the app for the phone and a button that opens `nearclip://pair?…` with these values. It loads nothing from elsewhere and sends nothing.
* Scanners inside the apps, and everything else that takes a pairing address, take both forms (`read_pairing_link` in `spec/devices.py`). Scanners of versions before 1.9 only know the old one. With them the
  camera app of the phone works, which opens the page.
* A ticket is valid for 30 minutes instead of 10, because the app may have to be installed first.

### 16.10 Nearby over Bluetooth

Optional, **off by default** and marked as beta. Members that share no network can reach each other over Bluetooth Low Energy when they are close, for texts, codes and small images. It is
another way for the bytes of section 3, so everything on it is encrypted as always. Bluetooth itself pairs nothing.

**Finding each other.** Times are days of UTC, `day = floor(now / 86,400,000)`.

* A device advertises a connectable GATT service with the UUID `nearby_service(groupKey, day)` (`spec/devices.py`). It changes every day, so that nobody can follow a device by it. With it goes its tag
  `nearby_tag(groupKey, day, deviceId)`, 8 hex digits: as the service data of that UUID (the 4 bytes), or as the local name where the system offers nothing else (Apple).
* It looks for the services of yesterday, today and tomorrow, and finds the member by the tag. One without a tag is connected to find out.
* Phones and tablets only do any of this while the app is open, except that Android also advertises, at low power, while its background service runs and a member is missing. Computers look while a
  member is not connected. A device looks and advertises only while its setting is on and it has other members.

**The connection.** The one that looks is the client. The service has two characteristics:

| Characteristic | UUID | Properties |
|---|---|---|
| to the advertiser | `565e3c95-d789-4111-a0a4-c9bc1471e5e3` | write with response |
| from the advertiser | `7e1e7ff5-a826-4d92-8337-16901388f425` | notify |

* After connecting, the client asks for a large MTU where it can, subscribes to the second one and starts with its `hello`. The bytes of the TCP stream of section 3 are cut into values of at most
  `min(MTU - 3, 512)` bytes, of which the first is a counter from 0 that starts again after 255. When the counter jumps, the connection is closed.
  A value with nothing behind the counter, or an empty one, ends the connection: an advertiser cannot do that itself on every system. The client then disconnects.
* The apps connect it to the engine like the tailnet (10.1): the bridge for Bluetooth listens on a port of the loopback address. A line `NCBT1 <token> <member id>\n` asks for a connection to a member that
  was found, with the answers of 10.1, and what others open arrives at the engine's own loopback listener.
* Such a session has the route `nearby`. The dialing policy of 4.5 applies, but it is dialed on its own, 2 s after the networks: somebody else can answer at an address that the member had, and would
  win a race with it. Of two devices that have just seen each other the one with the greater `deviceId` waits 3 s, so that the other one calls first. The 15 s for the handshake begin when the
  connection stands. It is only for members: a `hello` for pairing is answered with the error `bad_request`.
* When a member has another session, the one over Bluetooth is closed as `duplicate`, whoever opened it (4.4). A device that is called this way then asks with a `ping` on the other session, and ends
  that when nothing comes for 5 s: whoever calls over Bluetooth has lost it. When the same device calls a second time, the newer session stays: an advertiser tells connections apart by who calls. A
  member that is only connected this way is still dialed on networks like one that is not connected.
* A device without a tag is a guess. When the `hello` says that it is another member, the engine tells the bridge, which remembers it as that one.

**What goes over it.** Texts and images of at most 200,000 bytes that were copied in the last hour, also when they are passed on from another device. HTML and RTF only when the text and they stay within that size
together. `inv` lists at most 20 clips and the deletions, both of the last hour, and has no `all`. File transfers, copied files and pictures of links wait
for a network. What was left out arrives with the next session on one. What a `want` asks for goes one clip at a time, each followed by a `ping`, and the next one after the `pong`: so something that is copied
meanwhile does not wait behind all of it. The chunks of an image have 16 KiB. A long text is one frame, which can take a slow phone a minute, so such a session ends after 120 s of silence and not after 45.

**Between Apple devices** the listener, the browser and the connections also use the peer-to-peer Wi-Fi of the system (`includePeerToPeer`) for 60 s after an Apple member was found over Bluetooth, and
while a session uses it. Everything goes over such a session as on any network.

## 17. Additions in 1.10

No message changes and `welcome.features` has nothing new.

### 17.1 Accounts in a text

`accounts` in `spec/kinds.py` finds the numbers of accounts at Korean banks in a short text, each with the code that the banks use among themselves ("088" for 신한), at most three. The bank is the one whose name stands right
before or after the number, or else the only one that the text names. A number without a bank does not count. The phones offer to send money with it (DESIGN 12.6):

| App | Installed when | Opens |
|---|---|---|
| Toss | `viva.republica.toss` · `supertoss:` | `supertoss://send?bank=<name>&accountNo=<digits>&origin=qr` with the names of `TOSS` in `spec/kinds.py` |
| KakaoPay | `com.kakao.talk` · `kakaotalk:` | `https://link.kakaopay.com/t/money/to/bank?bank_code=<code>&bank_account_number=<digits>` |

These are the links of QR codes for receiving money. Both were tried on a phone, but nobody promises that they stay, so the number is on the clipboard as well.

### 17.2 Updates of direct downloads

The Mac app and the Windows ZIP from GitHub can replace themselves (DESIGN 12.3). They ask `https://api.github.com/repos/ivLis-Studio/nearclip/releases/latest`, without anything about the device or its user. The answer counts when it is
neither a draft nor a prerelease and `tag_name` is `v` and three numbers. It is newer when the numbers are greater, compared one by one: 1.10.0 is newer than 1.9.1.

The files are `Nearclip-macOS.zip`, `Nearclip-Windows-x64.zip` and `Nearclip-Windows-arm64.zip` of that release. Only `https` addresses are followed. Nothing in the answer is trusted, and nothing of a download runs before all of
this holds:

* `SHA256SUMS.txt` of the release has a valid signature in `SHA256SUMS.txt.sig` (ECDSA P-256 with SHA-256, DER in Base64) by the key whose public half is in the apps, and the ZIP has the SHA-256 that stands there next to its name, once.
  Before that the ZIP is not opened. On Windows no path in it leaves its folder.
* **Mac:** the app in the ZIP has a valid signature, down to every file in it, with a Developer ID of the team 7NT8ZLSW2P and the identifier `studio.ivlis.nearclip`.
* The version in the app that was downloaded is the one of the release and newer than the one that runs. So nobody can pass off an old version, which is signed too, as a new one.

The old version is moved aside first and comes back when the new one cannot take its place.
