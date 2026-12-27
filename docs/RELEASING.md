# Releasing Nearclip

Releases are built by [.github/workflows/release.yml](../.github/workflows/release.yml).

| How | What happens |
|---|---|
| Push a tag: `git tag v1.4.0 && git push origin v1.4.0` | Once the repository variable `RELEASE_ON_TAG` is `true`: every edition is built and a **draft** GitHub release gets the APK, IPA, Mac zip, Windows zips and SHA256SUMS.txt. With `UPLOAD_ON_TAG=true`, the same tag also uploads drafts to all three stores. Without `RELEASE_ON_TAG=true`, tags do nothing. |
| Actions › Release › Run workflow with `version`, `stores` (`google-play,app-store,microsoft-store`), `play_track` and `submit` | The same builds, uploaded to the chosen stores. With `submit` off they stay drafts (Play draft release, App Store Connect build without submission, Partner Center submission not committed). With `submit` on they go to review. |

Before running it, bump the version everywhere (the first job checks): `MARKETING_VERSION` and `CURRENT_PROJECT_VERSION`
in apple/project.yml, `versionName` and `versionCode` in android/app/build.gradle.kts, `Version` in
windows/packaging/Package.appxmanifest (`1.4.0.0`). Write the notes:

| File | Used for |
|---|---|
| docs/releases/<version>.md | GitHub release notes |
| docs/releases/<version>/play/whatsnew-<locale> | Google Play "What's new" (≤ 500 characters each) |
| docs/releases/<version>/microsoft/whatsnew-<locale> | Microsoft Store "What's new" (≤ 1,500 characters each), same locale names. Without this folder the Google Play texts are used |
| docs/releases/<version>/app-store/<locale>.txt | App Store "What's New" for iOS and macOS. No other companies' platforms in there (guideline 2.3.10). When the news of one of them are others, they are in the folder `IOS` or `MAC_OS` beside these files |

## Before it goes to the stores

Google Play and the Microsoft Store can publish an update within the hour, so look at the real files first:

1. Actions › Release › Run workflow with `stores` = `none`. This builds everything and drafts the GitHub release.
2. Actions › Release check › Run workflow with the number of that run and the release before. It installs the APK over that release and works it on two
   emulators, works the Mac app of the download on three versions of macOS, and installs the package for the Microsoft Store and works it with its share
   sheet. validate.yml works builds for development and sees none of that. `only` repeats one part of it.
   To see the downloads for the Mac and Windows replace themselves, give it a higher version as well (`newer`): run Release with `stores` = `none` from a branch
   where the version is one higher, use the number of that run, and delete its draft and the branch afterwards.
3. When both are fine, run Release again with the stores, `selected_only` and `submit`.

## Texts and pictures of the listings

They go to the stores with the release, in every language, when it is submitted:

| Store | Texts | Pictures, made by promo/stores.sh |
|---|---|---|
| App Store | docs/store/app-store.json | promo/out/app-store/{iphone-69,iphone-63,ipad-13,mac}/\<language\> |
| Google Play | docs/store/google-play.json | promo/out/google-play/{phone,tablet-7,tablet-10,feature}/\<language\> |
| Microsoft Store | docs/store/microsoft-listing.json | promo/out/store/{screenshots/\<language\>,art,trailer} |

The pictures are not in the repository. To send new ones, run Release from a branch that has them: `git add -f` the three folders on top of the commit
that is released, push that as a branch of its own, and use it as `--ref` with `selected_only`. Delete the branch afterwards. Without the folders the stores
keep the pictures they have.

## One-time setup: repository secrets

Set them with `gh secret set NAME --repo ivLis-Studio/nearclip` (paste the value when asked, or pipe a file into it).

| Secret | Value |
|---|---|
| `ANDROID_KEYSTORE_B64` | `base64 -i ~/.config/nearclip/android-release.jks` (the upload key Google Play knows) |
| `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_PASSWORD` | the keystore and key passwords (macOS Keychain item "Nearclip Android release key") |
| `ANDROID_KEY_ALIAS` | `nearclip` |
| `PLAY_SERVICE_ACCOUNT_JSON` | JSON key of a Google Cloud service account invited in Play Console › Users and permissions, for Nearclip only, with "Release to production, exclude devices, and use Play App Signing" and, for the texts and pictures, "Manage store presence" |
| `ASC_KEY_ID`, `ASC_ISSUER_ID`, `ASC_KEY_P8` | an App Store Connect team API key (Users and Access › Integrations): App Manager with appropriate signing access. Export can use the distribution identities below or Xcode cloud signing. The same API key authenticates notarization for the direct Mac zip when configured. |
| `ASC_DISTRIBUTION_P12_B64`, `ASC_INSTALLER_P12_B64`, `ASC_SIGNING_PASSWORD` | For accounts without cloud signing, use base64-encoded Apple Distribution and Mac Installer Distribution PKCS#12 identities with a shared export password. The installer is imported only on the Mac job. The temporary keychain is removed after archive and export, including on failure. The API key still handles App Store Connect. |
| `DEVELOPER_ID_P12_B64`, `DEVELOPER_ID_P12_PASSWORD` | optional: the "Developer ID Application" certificate exported as .p12, base64. Without it the direct-download Mac app is signed ad hoc, as with apple/scripts/build-release.sh on a Mac without the certificate. |
| `MS_TENANT_ID`, `MS_CLIENT_ID`, `MS_CLIENT_SECRET` | a Microsoft Entra application added in Partner Center › Account settings › User management › Microsoft Entra applications with the Manager role |
| `UPDATE_SIGNING_KEY` | `~/.config/nearclip/update-signing-key.pem`, an ECDSA P-256 key. The Mac app and the Windows ZIP from GitHub only replace themselves with a version whose `SHA256SUMS.txt` is signed with it (PROTOCOL.md 17.2). Its public half is in the apps, so with another key the versions that are out there never update themselves again: keep a copy |
| `MS_SELLER_ID` | Partner Center › Account settings › Legal info › Developer › Seller ID |

Store identifiers are in the workflow: App Store app 6826568136 (one record for iPhone, iPad and Mac), Google Play
studio.ivlis.nearclip, Microsoft Store 9PNQ3Z9S83QS.

Before the first iOS upload with widgets, register `group.studio.ivlis.nearclip` in Apple Developer and assign it to the app, share extension and widget bundle identifiers. For manual signing, issue App Store profiles for all three iOS identifiers and a Mac App Store profile for the main identifier. Select the same Apple Distribution certificate as the P12 for all four profiles. Renew the profiles when the signing certificate or entitlements change. The runner downloads active profiles with the App Store Connect API, checks the team, bundle, certificate and iOS App Group, and uses them for both archive and export. If no P12s are configured, Xcode uses automatic cloud signing instead. A successful unsigned simulator build does not verify distribution signing.

## Automatic uploads

Configure the signing and store credentials above in GitHub Actions secrets. Then set
the repository variables `RELEASE_ON_TAG=true` and `UPLOAD_ON_TAG=true`. Push a new
`vX.Y.Z` tag on the validated commit. Neither a normal push to main nor a dependency PR
triggers a release. The version job checks the required secret names before any store
upload. It cannot check account permissions or prevent a partial success if one store
rejects a package. Retry only the failed jobs. For a fresh run after a fix, set `selected_only=true` and list only the failed stores. For App Store retries, also select IOS or MAC_OS with `apple_platform` if the other upload already succeeded. This skips the other platforms and the GitHub draft. Download the artifacts from each successful job to assemble the release.

A tag leaves Play in draft, uploads iOS and macOS builds without submitting to App Review,
and sends the Windows MSIX bundle to Partner Center with `--noCommit`. Review the drafts
in the consoles before submission. A manual run with `submit` enabled can submit a new
build directly. Avoid uploading an already used build number.

## What each store step does

* **Google Play** — builds the embedded Tailscale library with its symbol table, builds the bundle and APK, signs them
  with the upload key, and uploads the bundle with the R8 mapping. The bundle carries the native debug symbols, so Play
  no longer warns that they are missing. When the version is there and only the texts or the pictures failed, run Actions ›
  Google Play listing from the branch with the pictures: the same version cannot be uploaded twice.
* **App Store** — archives NearclipiOS and NearclipAppStore, exports them with tools/release/ExportOptions-AppStore.plist
  (destination upload), then tools/release/appstore_submit.py waits for processing, copies the export-compliance answer of
  the previous build, creates or reuses the App Store version, sets "What's New" and submits both platforms. Run it with
  `--dry-run` first to see what it would change. App Store Connect takes one version on its way per platform: an earlier one
  that was rejected or never submitted becomes this one, and so does one that still waits for review, whose submission is taken
  back first. While an earlier version is in review the job stops. Retry it with `selected_only` when that version is out.
  To replace it at once, choose Cancel Submission in App Store Connect, then run the two commands below. The new version waits
  in the queue from the beginning. When versions were left out in between, the folder MAC_OS or IOS beside the notes has a text
  for that platform alone, about everything since the version that is public there.
  A build number cannot be uploaded twice. When the build is there and only the texts, the pictures or the submission failed, run
  the two commands of the step "Submit to App Review" on a Mac with the API key. They go on where they stopped.
* **Microsoft Store** — publishes the direct-download zips, packs the Store MSIX bundle with windows/scripts/package-msix.ps1
  and uploads it as a draft with the Microsoft Store CLI (`msstore publish --noCommit`). tools/release/microsoft_listing.py
  then sets "What's new" in every listing language from docs/releases/<version>/microsoft (or play), and `msstore submission
  publish` submits the draft when asked. If only the texts fail, the package is still released and the job shows a warning.

Every job keeps its outputs as workflow artifacts, and the last job attaches the direct downloads to the draft GitHub release, with `SHA256SUMS.txt` and its signature. When the draft is
published, the apps from GitHub offer it within a day. A version without both files is offered to nobody.

Publishing that draft creates its tag. With `RELEASE_ON_TAG=true` this would start a second run that uploads the same build
numbers again, so set the variable to `false` while publishing a release that was built by a manual run, and back afterwards.

## In June 2027: the form about the local network

The Android app is built for Android 17 since 1.10 and has `ACCESS_LOCAL_NETWORK`. Google Play wants to know why. The form comes to Play Console › App content in
June 2027, and from August 25, 2027 on it has to be there ([Google](https://support.google.com/googleplay/android-developer/answer/16935362)). The answers:

* Use case: *Peer-to-peer (P2P) interaction*.
* Why a picker is not enough: "Nearclip keeps the clipboard of the user's own devices the same. Once they are paired, the devices find each other on the network by themselves (mDNS,
  _nearclip._tcp) and hold encrypted connections to each other, in both directions, also in the background and after one of them has another address. The picker of NsdManager opens
  one service that the user picks on the screen. It cannot connect again by itself, and it does not let the other devices connect to this phone."

## By hand

* **Mac zip** — `SIGN_IDENTITY="Developer ID Application: …" SIGN_KEYCHAIN=<keychain> NOTARY_PROFILE=<profile>
  NOTARY_KEYCHAIN=<keychain> apple/scripts/build-release.sh`. SIGN_KEYCHAIN matters when a locked keychain in the search
  list holds the same identity. Without NOTARY_PROFILE the zip is signed but not notarized, and macOS asks for
  "Open Anyway" on the first launch.
* **Sideload source** — the Website workflow rebuilds website/public/altstore.json when a release is published, waiting
  until `releases/latest` names the new release. If the page still shows the previous version, run the workflow by hand.

