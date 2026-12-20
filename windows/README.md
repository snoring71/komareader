# Koma Reader for Windows

The Windows version of the comic reader, in C# with WinUI 3 (Windows App SDK). It reads the same
library and the same synced data as the iPad and iPhone app, through iCloud for Windows.

| Path | What |
| --- | --- |
| `src/KomaReader.Core/` | The shared data format ([docs/SCHEMA.md](../docs/SCHEMA.md)): book records, merge rules, ids, page order, tags, lists, settings, and finding the data folder in iCloud Drive. Plain .NET, builds and tests on any OS. |
| `tests/KomaReader.Core.Tests/` | xUnit tests, including the shared cases in [docs/fixtures](../docs/fixtures) that the iPad app's Swift tests check too. |

The WinUI app itself comes next.

## How it finds your data

- **Data folder.** iCloud for Windows shows the app's iCloud folder by its container id
  (`iCloudDrive\iCloud~com~zach~comicreader`) rather than its name ("Comic Reader"), so the app
  looks in `%USERPROFILE%\iCloudDrive` for a folder holding `SCHEMA.md` or `Libraries\*\library.json`
  instead of using a fixed name. It can also be picked by hand.
- **Library.** The iPad names a library after the folder it picked, but that folder can have a
  different name on Windows (an app's iCloud folder is `Documents` on the iPad and `iCloud~…` here).
  So a folder picked on the PC is matched to an existing library by its books: the library whose
  records' paths exist in the folder.
- **Conflicts.** iCloud for Windows may leave a clashing copy beside a file (`tags 2.json`). Copies
  are merged in with the format's merge rules and deleted when the folder is read. Unknown keys from
  a newer iPad app are kept when a file is written back.
- **This PC's reading progress** is saved under a `windows-xxxxxxxx` device key.
- **Network libraries** (Settings › Libraries › Add Network Library), as on the iPad. WebDAV, Komga
  and Kavita books are listed from the server and downloaded when opened, into
  `%LOCALAPPDATA%\KomaReader\Network Libraries\<id>`; Komga and Kavita also give covers and take
  reading progress both ways (kept under the `server` device key). An SMB share is signed in to
  and read in place as `\\server\share\folder`. Each library's `sourceKey` is worked out as the iPad
  does (`webdav://…`, `smb://…`, `komga://…`, `kavita://…`), so one added on both shares its data.
  Passwords and API keys are kept in Windows Credential Manager (`KomaReader/<id>`).

## Building

Needs the .NET 10 SDK.

```sh
cd windows
dotnet test
```
