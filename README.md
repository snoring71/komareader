# Comic Reader

A native comic and manga reader for iPad and iPhone (iOS 26+, Liquid Glass), built in SwiftUI. The
iPad app also runs on Apple Silicon Macs.

- Your library is any iCloud Drive folder you pick (for example `iCloud Drive/Comics`). Books
  show up whether or not they are downloaded, and you can download or remove each one from the
  device without touching the file in iCloud.
- Reads CBZ, CBR, CB7, CBT (via the system libarchive), PDF and folders of images, with fit to
  screen, width or height, page thumbnails on the scrubber, and an offer to jump ahead when
  another device has read further.
- Reader settings per book, with defaults for every book in Settings › Book Defaults: reading
  direction, single or two pages in portrait and in landscape, fit, background (black, gray,
  white, a colour you pick, or matched to the page), a binding shadow between two pages, splitting
  images that hold two pages (after cropping), and a crop for the whole book (left and right pages,
  mirrored or separate) to trim wide margins.
- Browse by folder, series (worked out from file names until metadata editing arrives), status,
  Favorites and Bookmarked, with a letter index and pinch to resize the grid.
- Edit any book's cover (pick a page, crop, rotate) from Book Info. Covers for books that are only
  in iCloud are made in the background, one book at a time, and pause on Low Data Mode, Low Power
  Mode, a low battery or off Wi-Fi (see Settings).
- A Quick Look extension shows comic covers in the Files app.
- App data (covers, reading progress, settings) is stored as plain JSON and JPEG files in
  `iCloud Drive/Comic Reader/`, in an open format documented in [docs/SCHEMA.md](docs/SCHEMA.md),
  so other apps (such as a future Windows version) can share it.

## Layout

| Path | What |
| --- | --- |
| `App/` | SwiftUI app: library sidebar and grid, reader, glass controls |
| `Packages/ComicKit/` | Swift package: `ComicCore` (data format, merge rules), `ArchiveKit` (book formats, image decoding), `LibraryKit` (iCloud scanning, local GRDB index, covers) |
| `ThumbnailExtension/` | Quick Look thumbnail extension for comic archives in Files |
| `UITests/` | UI test that runs the app on a demo library and saves screenshots |
| `project.yml` | XcodeGen definition of the Xcode project |

## Building

On a Mac with Xcode 26:

```sh
brew install xcodegen
xcodegen generate
open ComicReader.xcodeproj
```

To run on a real iPad with a free Apple ID (no paid developer account), generate with
`FREE_ACCOUNT=1 xcodegen generate`. That leaves out iCloud, which free accounts cannot sign, so the
app keeps its data on the device instead of syncing it; picking a comics folder in iCloud Drive
still works. Free-account builds expire after 7 days. Run plain `xcodegen generate` to turn iCloud
back on.

### Turning on iCloud sync (paid developer account)

Once the Apple Developer Program membership is active:

1. Generate the project with your team and without `FREE_ACCOUNT`:
   `DEVELOPMENT_TEAM=<your 10-character team id> xcodegen generate` (the team id is under
   developer.apple.com › Account › Membership details).
2. Open the project, pick your paid team under Signing & Capabilities for **ComicReader** and
   **ComicThumbnails** if Xcode asks, and run on the iPad. Automatic signing registers the app id
   and the `iCloud.com.zach.comicreader` container the first time. If Apple says the bundle id or
   container is taken, change `com.zach` in `project.yml` (bundle ids, the container and
   `NSUbiquitousContainers`) to a prefix of your own.
3. The paid build replaces the free one and keeps its data: progress, covers and settings a
   free build kept on the iPad are merged into iCloud once, on first launch.
4. Settings › iCloud Sync shows whether sync is on and what is still uploading or downloading.
   `Files › iCloud Drive › Comic Reader` shows the data folder.

Sync covers reading progress, Read/Favorite/Bookmarked, tags, ratings, edits, lists and covers
(per library, in `Libraries/<libraryId>/`), and Book Defaults, file-name rules and library
appearance (`settings.json`). Grid size, pinned items, sort orders and the cover-making policy
stay per device.

Package tests run with `swift test` in `Packages/ComicKit`. Launch the app with the `-demo`
argument to use a generated sample library; add `-demoCount 10000` for 10,000 extra small books
to test the grid at scale (Product › Scheme › Edit Scheme › Arguments).

## iPhone and Mac

The same app runs on iPhone (#143) and, as a "Designed for iPad" app, on Macs with Apple Silicon
(#145). There is no separate Mac app.

- **iPhone:** pick an iPhone (or an iPhone simulator) as the run destination in Xcode. The
  library starts with smaller covers (three columns in portrait), search sits at the top, and the
  reader's menu bar splits into two rows when it doesn't fit across.
- **Mac:** pick **My Mac (Designed for iPad)** as the run destination. A free Apple ID can run it
  on your own Mac with `FREE_ACCOUNT=1 xcodegen generate`, as on an iPad. Right-click opens the
  library's long-press menus, a trackpad pinch resizes the grid, and the reader takes the keyboard
  (#144): ← and → turn pages like taps on that side, Space and Shift-Space go forward and back,
  and Escape closes a panel or the book.
- **App Store and TestFlight:** iPhone comes with the same build. For Macs, App Store Connect ›
  the app › Pricing and Availability › "iPhone and iPad Apps on Apple Silicon Macs" must be on
  (it is by default); TestFlight builds then install on a Mac through the TestFlight Mac app.

## CI

- **CI** (`.github/workflows/ci.yml`) runs on every push and pull request on a GitHub macOS runner:
  package tests, then the app's UI test on an iPad simulator, then a short iPhone screenshot test
  (`PhoneScreenshotTests`) on an iPhone simulator. Screenshots are attached to the run
  as the `screenshots` artifact.
- **TestFlight** (`.github/workflows/testflight.yml`) archives, signs and uploads a build on every
  push to `main` once the App Store Connect secrets are set. Until then it skips. It also needs the
  signing certificate secrets (step 5 below) and fails with a note if they are missing.

### Setting up TestFlight

1. Run the app once from Xcode with the paid team (above), so the app id and iCloud container exist.
2. In App Store Connect › Apps, add a new app: platform iOS, bundle id `com.zach.comicreader`,
   any SKU (for example `comicreader`).
3. In App Store Connect › Users and Access › Integrations › App Store Connect API, create a team
   key with the **Admin** role. (App Manager is not enough: signing in the cloud needs Admin, or the export fails with "Cloud signing permission error".) Note the Key ID and the Issuer ID, and download the `.p8`
   file (it can only be downloaded once).
4. In GitHub › Settings › Secrets and variables › Actions, add four repository secrets:
   `APPLE_TEAM_ID` (team id), `ASC_KEY_ID`, `ASC_ISSUER_ID`, and `ASC_KEY_P8_BASE64`, the key
   file base64-encoded: `base64 -i AuthKey_XXXXXXXXXX.p8 | pbcopy` on the Mac, then paste.
5. Give CI one signing certificate to reuse (otherwise every run makes a new one and the account
   soon hits Apple's certificate limit):
   1. At developer.apple.com › Certificates, revoke the **Development** certificates (CI made one
      per build). Revoking the one your Mac uses is fine: Xcode makes a new one in the next step.
      Leave Distribution certificates alone.
   2. On the Mac, open Xcode › Settings › Accounts › the paid team › Manage Certificates, and if
      there is no Apple Development certificate for this Mac, click + › Apple Development
      (or just build to the iPad once with automatic signing).
   3. Open Keychain Access › login › My Certificates, right-click
      "Apple Development: <your name> (…)" for the paid team › Export, save as `signing.p12` and
      choose a password.
   4. Add two more repository secrets: `SIGNING_CERT_P12_BASE64`, from
      `base64 -i signing.p12 | pbcopy`, and `SIGNING_CERT_PASSWORD`, the password from step 3.
      Then delete `signing.p12`.
6. Run the TestFlight workflow (Actions › TestFlight › Run workflow), or push to `main`. The build
   appears in App Store Connect › TestFlight after Apple processes it (about 10 to 30 minutes);
   install it on the iPad with the TestFlight app. TestFlight builds last 90 days and update
   themselves; the build number is the workflow's run number.
