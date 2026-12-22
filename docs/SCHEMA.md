# Comic Reader data format (schema 1)

Comic Reader keeps all of its own data as plain files in its iCloud Drive folder
(`iCloud Drive/Comic Reader/`). Comic files themselves are never modified, except that the
user may turn on saving book data as ComicInfo.xml inside CBZ files. Any app,
on any platform, may read and write these files by following the rules below.

## Layout

```
Comic Reader/
  SCHEMA.md                         this file
  settings.json                     settings shared by all devices
  Libraries/<libraryId>/
    library.json                    which library folder this data belongs to
    tags.json                       the library's tags, kept even with no books
    lists.json                      reading lists and smart lists
    books/<bookId>.json             one record per book
    covers/<bookId>.jpg             default cover (first page, about 1200 px tall)
    covers/<bookId>.custom.jpg      cover edited by the user, if any
  History/<deviceId>/<yyyy-MM>.json reading sessions, one folder per device
```

## settings.json

```json
{ "schema": 1, "groups": {
  "libraryAppearance": { "updatedAt": "2026-12-11T20:00:00.000Z",
                         "values": { "library.coverShape": "manga", "library.roundedCorners": true } },
  "bookDefaults": { "updatedAt": "...", "values": { "readerDefaults": { "direction": "rightToLeft" } } } } }
```

Settings that follow the user to every device, in groups: `bookDefaults` (Book Defaults and
saved looks), `fileNames` (how series, numbers and authors are read from file names),
`libraryAppearance` (cover shape, corners, shadow), `reading` (Show Cover First, page-turn
sound and haptics), `openingBooks` (Open from the Shelf) and `readingGoals`
(`stats.yearlyBooksGoal`, `stats.dailyMinutesGoal`). A setting left at its built-in value is absent. Each group changes as a
whole: merge two copies group by group, keeping whichever has the later `updatedAt`. Keep
groups you do not know as they are. Settings about one device (Wi-Fi-only cover making, grid
size, pinned items) are not here.

## library.json

```json
{ "schema": 1, "libraryId": "UUID", "folderName": "Comics", "createdAt": "2026-11-08T02:00:00.000Z" }
```

`folderName` is the name of the folder the user chose as their library. A device that
picks a folder with the same name uses the same `libraryId`.

`sourceKey` is optional, and set for libraries whose books are not in a folder picked in
Files: `device:<name>` for a library kept on the device, `webdav://<host>/<path>`,
`smb://<host>/<share>/<path>`, `komga://<host>/...` and so on, or `files:<parent>/<name>` for a
second Files folder whose name another library already uses. When it is set, devices match
by `sourceKey` instead of `folderName`, and it stands in for `folderName` in the id below.

## tags.json

```json
{ "schema": 1, "tags": {
  "sci-fi": { "name": "Sci-Fi", "deleted": false, "updatedAt": "2026-11-15T04:00:00.000Z" },
  "old": { "name": "Old", "deleted": true, "updatedAt": "2026-11-15T04:10:00.000Z" } } }
```

The library's tags, keyed by the lower-cased name, so a tag with no books is kept until the
user deletes it. The library's tags are the entries not marked `deleted`, plus any tag a
book's record has. A deleted tag keeps its entry so an older copy cannot bring it back.
Renaming writes a deleted entry for the old name and a new entry for the new one. Merge two
copies tag by tag, keeping whichever entry has the later `updatedAt`.

## lists.json

```json
{
  "schema": 1,
  "lists": {
    "UUID": { "id": "UUID", "name": "Crossover order", "kind": "reading", "bookIds": ["UUID", "UUID"],
              "position": 1, "deleted": false, "updatedAt": "..." }
  }
}
```

Lists the user makes. A `reading` list holds `bookIds` in the user's order; books whose file
went missing stay in it. A `smart` list holds a `filter` instead, plus an optional `sort`,
`ascending` and `limit`. A `filter` is `{ "match": "all" | "any", "rules": [...], "text": "words" }`;
each rule is `{ "id": "...", "field": "status", "op": "isAnyOf", "values": ["unread"] }`. Fields:
`title`, `series`, `author`, `publisher`, `folder`, `language` (text: `contains`, `is`, `isNot`,
`beginsWith`); `tag`, `genre` (`isAnyOf`, `isAllOf`, `isNoneOf`); `format`, `status` (`isAnyOf`,
`isNoneOf`); `favorite`, `bookmarked`, `downloaded` (`isTrue`, `isFalse`); `year`, `rating`,
`pages` (`atLeast`, `atMost`, `between`, `is`); `added`, `lastRead`, `finished` (`inLast` or
`notInLast` N days, `isSet`, `isNotSet`). Text compares ignoring case, width and kana type.
An app may skip rules it does not know. `position` orders lists in the
sidebar, lowest first. Lists are keyed by `id` and merged one at a time: newest `updatedAt`
wins. A deleted list keeps its entry with `"deleted": true`, so an older copy on another
device does not bring it back.

## books/<bookId>.json

```json
{
  "schema": 1,
  "bookId": "UUID",
  "file": { "path": "Saga/Saga 001.cbz", "size": 48213377, "modified": "2026-10-02T18:11:04.000Z", "fingerprint": null },
  "metadata": { "series": "Saga", "number": "1", "title": null, "writers": [], "year": 2012, "updatedAt": "..." },
  "tags": { "value": ["sci-fi"], "updatedAt": "..." },
  "cover": { "page": 0, "crop": [0.02, 0.0, 0.96, 1.0], "rotation": 0, "updatedAt": "..." },
  "flags": { "favorite": true, "bookmarked": false, "updatedAt": "..." },
  "readerSettings": { "direction": "rtl", "layout": "auto", "updatedAt": "..." },
  "readerOptions": {
    "direction": "rtl", "landscapeLayout": "double", "fit": "width", "background": "#202020",
    "bindingShadow": 0.6, "splitDoublePages": true, "contrast": 0.3, "sharpness": 0.5,
    "paperGrain": 0.4, "paperTint": 0.2,
    "crop": { "left": [0.06, 0.02, 0.9, 0.96], "right": [0.04, 0.02, 0.9, 0.96], "link": "mirrored" },
    "updatedAt": "..."
  },
  "progress": {
    "apple-7a2c91d0": { "page": 14, "pageCount": 24, "finished": false, "updatedAt": "...", "seen": "..." }
  },
  "progressReset": { "updatedAt": "..." },
  "pageBookmarks": { "pages": [3, 17], "updatedAt": "..." },
  "pageTable": { "hidden": [30], "joined": [12], "alone": [], "shift": false, "updatedAt": "..." }
}
```

- `file.path` is relative to the library folder and uses `/`.
- `page` values are zero-based.
- Pages are numbered in this order, so that a page number means the same page in every app:
  entry paths are compared one folder name at a time; within a name, runs of ASCII digits
  compare as numbers ("2" before "10"); otherwise punctuation and spaces come before digits,
  and digits before letters ("_01.jpg" before "01.jpg" before "a.jpg"); case, full-width forms
  and accents are ignored, and katakana sorts with hiragana. This is the order Windows Explorer and Finder show.
- `crop` is `[x, y, width, height]` as fractions of the page after `rotation` (degrees
  clockwise: 0, 90, 180 or 270) is applied. To re-render a cover: rotate the page, then crop.
  `covers/<bookId>.custom.jpg` holds the result. A `cover` of page 0, uncropped and not rotated
  means the user went back to the default cover; there is then no `.custom.jpg`.
  An app making a book's first cover may trim plain white, black or grey margins and save
  that trim as a `cover` of page 0 (plus its `.custom.jpg`).
- `metadata` holds the user's own edits to the book's data. Every field is optional except
  `writers` (always written, possibly empty, for version 0.1): `series`, `number`, `volume`,
  `title`, `count` (books in the series), `summary`, `year`, `month`, `day`, the creator lists
  `writers`, `pencillers`, `inkers`, `colorists`, `letterers`, `coverArtists`, `editors`,
  `translators`, and `publisher`, `imprint`, `genres` (a list), `language` (an ISO code),
  `ageRating`, `isbn`, `web`, and `titleReading`, `seriesReading` and `authorReading` (how
  the title, series and first author are read, in kana, used to sort kanji names and file them
  in the letter index). A missing field, `null` or an empty list means "not edited":
  show what the file's ComicInfo.xml says, else what the file name says. Comic files are never
  changed. Apps ignore keys they do not know, so new fields keep `schema` at 1.
- `flags` holds the user's Favorite and Bookmarked marks.
- `online` holds a match to an online source (`{ "source": "mangabaka", "id": "1234", "url":
  "https://mangabaka.org/1234", "values": { "series": "ARIA", "writers": ["天野こずえ"] },
  "updatedAt": "..." }`). `source` is `mangabaka`, `anilist`, `mangaupdates` or
  `googlebooks` (apps keep sources they do not know); `id` is the series' or volume's id there;
  `values` has the same fields as `metadata` plus `tags` and `rightToLeft`. A book shows the
  user's `metadata` first, then `online.values`, then the file's ComicInfo.xml, then its file
  name. Removing a match writes the group with only `updatedAt`, so the removal wins over an
  older match.
- `rating` (`{ "value": 4, "updatedAt": "..." }`) is the user's star rating, 1 to 5. Removing a
  rating writes the group with no `value`, so the removal wins over an older rating.
- `tags` holds the user's own tags for the book, in the user's spelling. Tags are matched
  ignoring case, and a book lists each tag once. Renaming or deleting a tag rewrites `tags`
  on every book that has it, and updates `tags.json`.
- `removed` (`{ "updatedAt": "..." }`) means the user deleted the book from the library after
  its file went missing. It counts only while its `updatedAt` is later than every other group's
  and every `progress` entry's. An app that lists the book as missing should then drop it. If a
  file turns up at `file.path` again, show it as a new book. The app that deletes a book
  replaces the record with one holding only `file` and `removed`, and deletes its covers.
- A `progress` entry's `seen` is the latest `updatedAt` among the other devices' entries in
  the writer's copy of the record when it wrote the entry (`1970-01-01T00:00:00.000Z` when it
  had none). It tells a position read on a stale copy (a device reopening a book at the page it
  was left on yesterday, before the newer record has arrived) from one read knowing the book
  was finished elsewhere. Entries without `seen`, written by older apps, count as having seen
  everything up to their own `updatedAt`. When writing its entry, an app sets `seen` (keeping
  it no earlier than its previous entry's `seen`); if another device's entry is finished and
  newer than this device's previous `seen` (or its previous `updatedAt` for an entry without
  one; any finish when it had no entry), the book was finished without this device knowing,
  and an unfinished position is written with `finished: true`. When the user chooses to
  read a Read book again, the entry is written unfinished with `seen` set to its `updatedAt`.
- `progressReset` is set when the user resets a book's reading progress (marks it unread).
  Every `progress` entry with an `updatedAt` at or before it is
  ignored, on every device: the book shows as never opened until someone reads it again. An
  app that resets progress also removes the old entries from the file it writes.
- `pageBookmarks.pages` lists the pages the user bookmarked in the reader (zero-based, sorted,
  no duplicates). In a two-page spread a bookmark goes on the first page in reading order. The
  list is one group: the copy with the newest `updatedAt` wins. It is separate from
  `flags.bookmarked`, which marks the whole book.
- `pageTable` changes how the book's pages are laid out in the reader (zero-based image
  indexes, sorted, no duplicates): `hidden` pages are skipped; a page in `joined` shares one
  screen with the next shown page, as a spread, in any layout; in two-page layout a page in
  `alone` stands on its own, so the pairs after it move on by one; `shift: true` makes the
  first page after the cover stand on its own. The table is one group: the newest wins.
- `readerSettings` holds the reading direction as version 0.1 wrote it: `direction` is `ltr` or
  `rtl`; `layout` is `auto`, `single` or `double`. Once a record has `readerOptions`, use that
  instead, but keep `readerSettings.direction` up to date for older versions.
- `readerOptions` holds the book's own reader settings. Every key except `updatedAt` is optional,
  and a key that is left out means "use the app's default for books":
  `direction` (`ltr` or `rtl`); `portraitLayout` and `landscapeLayout` (`single` or `double`);
  `fit` (`screen`, `width` or `height`); `background` (`black`, `gray`, `white`, `dynamic` for
  the colour at the page's edges, or a colour as `#RRGGBB`); `bindingShadow` (0 for none to 1);
  `splitDoublePages` (show an image that holds two pages as two pages); `contrast` (-1 to 1,
  0 unchanged); `sharpness`, `paperGrain` (a printed-paper texture) and `paperTint` (a warm
  paper colour), each 0 for none to 1; `brightness`, `gamma` and `saturation` (-1 to 1, 0
  unchanged); `blackAndWhite`, `autoFix` (white point, black point and tint set from each page),
  `sharperScaling` (Lanczos resizing), `keepColorPages` (colour pages skip black-and-white fixes)
  `upscale` (double the resolution of small scans) and `autoTrim` (trim each page's plain
  border), each `true` or `false`; `descreen` and
  `jpegCleanup` (0 for none to 1); `nightMode` (`off`, `sepia`, `dim` or `invert`) and `nightOnlyInDark` (`true` to use it
  only while the system appearance is dark); `paperStock` (`plain`, `newsprint`, `cream` or
  `glossy`, the paper `paperGrain` draws); `pageTurn` (`slide`, `fade` or `instant`);
  `pageEdges` (`true` to draw the stack of page edges beside the page); and `crop`. Readers should treat an unknown
  `nightMode` as `off` and an unknown `paperStock` as `plain` and an
  unknown `pageTurn` as `slide`.
- `crop` trims the margins of every page. `left` and `right` are `[x, y, width, height]` as
  fractions of a page, for left pages and right pages as they sit in a two-page spread: the
  cover sits on the right (on the left in `rtl` books); after it, pages pair up with the first
  of each pair on the left (right in `rtl`), an image wider than it is tall (more than 1.1
  times) holds both sides and stands alone, and so does a page followed by such an image.
  An image holding both sides takes `left` on its left half and `right` on its right half;
  shown whole, it is cut from its left half's left edge to its right half's right edge, top
  and bottom keeping whatever either side keeps. Splitting it into two pages comes after the
  crop. `link` is `mirrored`, `same` or `separate`: how the two crops were tied while editing.
- Dates are ISO 8601 in UTC; writers should include milliseconds.
- Groups that have never been set are left out.

## History/<deviceId>/<yyyy-MM>.json

Reading sessions, for reading history and stats. Each device writes only the files in its own
folder (named by its device id, the same key as in `progress`), one file per month (UTC, by the
session's `start`), so no two devices write the same file. Read every device's folder to see
all reading, from every library.

```json
{ "schema": 1, "device": "ipad-1a2b3c4d", "deviceName": "iPad",
  "sessions": [
    { "id": "6F1C...", "libraryId": "20E7415A-...", "bookId": "D0E63AF5-...",
      "title": "Saga 001", "series": "Saga", "number": "1",
      "start": "2026-12-16T20:01:00.000Z", "end": "2026-12-16T20:40:12.000Z",
      "seconds": 1830, "pages": 42, "fromPage": 0, "toPage": 41, "pageCount": 44,
      "finished": false } ] }
```

- A session runs from opening a book (or coming back to the app with it open) to closing it
  (or leaving the app). `seconds` is time spent reading: a pause on one page counts for at
  most five minutes. `pages` is how many different pages were on screen.
- `finished` is true for the session in which the book's last page was reached while the book
  was not already read. Marking a book as read by hand writes no session.
- `title`, `series` and `number` are what the book was called at the time, so a session can be
  shown after its book or library is gone.
- A session may be written more than once while it goes on; keep the copy with the later `end`
  (sessions are matched by `id`).
- `deleted` (optional) lists ids of sessions the user deleted on that device, which may be in
  any device's files. Leave every listed session out. Merge two copies of a file by joining
  their `deleted` lists.

## Ids

Two devices can meet the same library or book before iCloud has synced, so new ids are
worked out from names rather than picked at random:

- A new library's `libraryId` comes from its `sourceKey` if it has one, else its `folderName`.
- A book seen for the first time gets its `bookId` from its `file.path`. A book that moves
  keeps the id it already has.

The id is SHA-256 of the UTF-8 text `komareader:library:<folderName>` or
`komareader:book:<path>`, with the name in Unicode NFC. Take the first 16 bytes, set the high
nibble of byte 6 to `8` and the top two bits of byte 8 to `10` (an RFC 9562 version 8 UUID),
and write it as an upper-case UUID string. Ids made earlier at random stay valid.
For example, the folder `Comics` gives `20E7415A-EB37-81FE-87FB-C83F1AF87C00` and the path
`Saga/Saga 001.cbz` gives `D0E63AF5-7548-8B27-8544-DCCDDEB4C6FA`.

If two `library.json` files name the same folder (or the same `sourceKey`), use the one whose `libraryId` is the
worked-out id, else the lowest `libraryId` (compared as text), and merge the other's records into it. If two
records in one library have the same `file.path` and do not disagree on `file.size`, keep the
record whose `bookId` is the worked-out id, else the lowest `bookId`, merge the other into it
(rules below) and delete the other.

## Merge rules

Two devices may change the same record at the same time. When two copies differ
(for example an iCloud conflict copy), merge them like this:

1. For `metadata`, `online`, `tags`, `cover`, `flags`, `readerSettings`, `readerOptions`, `removed`, `progressReset`, `pageBookmarks`, `rating` and `pageTable`, keep whichever copy has the later `updatedAt`.
2. For `progress`, keep every device key; for a key in both copies, keep the later `updatedAt`. Then drop entries no newer than `progressReset`.
3. Write files atomically (write a temporary file, then rename over the original).
   On Windows, write into the existing file instead, opened for this program only: iCloud for
   Windows blocks a rename or replace while it is downloading the file.

When opening a book, resume from the `progress` entry with the latest `updatedAt` (leaving out
entries no newer than `progressReset`), unless that entry is unfinished and another device's
entry is finished with an `updatedAt` later than its `seen`: that finish was unknown to the
writer, so the newest such finished entry counts instead and the book is Read. A finished book
opens on its last page. For `removed` and for when the book was last read, use the latest
`updatedAt` of all the entries.

## Versioning

`schema` is incremented only for changes that older readers cannot ignore. Readers
should ignore keys they do not know.
