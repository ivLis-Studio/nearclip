# Nearclip interop tests

`run.py` starts the headless peer of each implementation (PROTOCOL.md §9) on localhost and runs, for
every ordered pair of implementations:

* **pair-qr+sync** — QR pairing, live text both ways (Korean + emoji), a 2.6 MB image (3 chunks),
  delete propagation, catch-up after the joiner restarts with the same state, removal → `left`.
* **pair-code** — numeric comparison: one decline, then accept; catch-up of an earlier clip; rename gossip.
* **add-device** — initiate from an existing member, verify decline and a wrong code leave the group intact,
  then add a third member and test forwarding and restart.
* **merge** — join two pairs by code and QR, test both confirmations, history isolation, four-way membership and direct
  communication between the original outer peers after restart.
* **merge-away**, **merge-known**, **merge-removed**, **rejoin** — merging while a member is away (it follows when it
  reconnects, whichever side dials), with a device that was removed earlier or is still listed in a group it left, the
  old key stopping as soon as someone who knows it is removed, and pairing a member that missed a key rotation.
* **mesh forward** — A ⇄ B ⇄ C where A and C never connect directly: clips and deletes must be
  forwarded by B (every permutation of three implementations).
* **readd** — A removes C and adds it again while B is offline; when C later meets B, which still holds C's old
  tombstone, C must stay in the group (PROTOCOL §4.3).
* **remote** — X and Y pair on the LAN with remote connection off, then restart with it on and new ports. They must
  find each other through the tailnet (a throwaway control server, `tailnet/out/nctestcontrol`), report the session
  route as `remote` and carry clips both ways. Needs `tailnet/build.sh desktop testcontrol`: the Swift CLI links the
  bridge statically, the Kotlin and C# CLIs load `tailnet/out/desktop/libnctailnet.dylib`.

Section 12 of PROTOCOL.md (1.4) adds, for every ordered pair:

* **clear** — X clears history while Y holds a clip X never had; after they meet again it is gone on both, the pinned
  clip stays, X does not take the cleared clips back, and a later clip still syncs.
* **clear-pins** — Y pins a clip while X is offline and X then clears: after they meet, Y keeps the clip pinned (X's clear
  tombstones stay out of its inventory for Y) and loses its unpinned one, and deleting a pinned clip on purpose still
  removes it on Y.
* **pins** — pin and unpin live, a pin made while Y is offline arrives with catch-up, a snippet arrives pinned and not
  live, and verification codes cannot be pinned.
* **refused** — Y turns off receiving from X: X's manual clip shows the refusal, a retry after turning it back on is
  delivered; the same for images.
* **rich** — html and rtf travel with the text; an oversized html is dropped while the text still arrives.
* **sensitive** — X's CLI answers every case of `spec/sensitive-vectors.json`; a card number arrives marked `card` and
  cannot be pinned.
* **fileclip** — a copied batch of two files arrives with `apply` and identical bytes; a 31 MB batch waits for approval
  and, after a newer clip, arrives without `apply`.
* **repair** — a member that was offline while another member was removed is reported as needing pairing again until
  it pairs again.

Section 13 (1.6):

* **open** — X asks Y to open a link: opened, tap, refused by the setting, by the policy and after ten requests, `tel:` only
  on phones, nothing but web links otherwise, and a failure when Y is not connected. No link becomes a clip.
* **battery** — a level arrives, a change of 2 % does not, and a new session starts with the current level.
* **photo** — a JPEG arrives without its location (`spec/image-location-vectors.json`), and unchanged with the setting off.
* **image-text** — on A - B - C a result reaches C through B, also after C was away. The first result stays, card numbers
  are dropped, long texts are cut.
* **check** — connected, off, back again, needing pairing again and following a merge.
* **text-tools** — every CLI gives the results of `spec/text-tools.json`.

```sh
python3 tools/interop/run.py                 # auto-detects built CLIs
python3 tools/interop/run.py --only swift,kotlin
python3 tools/interop/run.py --scenarios remote
python3 tools/interop/run.py --impl dotnet="dotnet /path/Nearclip.Cli.dll"
```

## Building the peers

| Implementation | Build | Auto-detected path |
|---|---|---|
| Swift (reference) | `cd apple/NearclipKit && swift build -c release` | `apple/NearclipKit/.build/release/nearclip-cli` (or `debug`) |
| Kotlin | `cd android && ./gradlew :cli:installDist` | `android/cli/build/install/cli/bin/cli` |
| C# | see `windows/README.md` | `windows/artifacts/cli/Nearclip.Cli` or `windows/src/Nearclip.Cli/bin/{Release,Debug}/net10.0/Nearclip.Cli` |

Any other location works with `--impl name=command`.

