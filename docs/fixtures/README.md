# Shared test cases

Test cases for the data format in [../SCHEMA.md](../SCHEMA.md), checked by both the iPad
app's Swift tests (`Packages/ComicKit/Tests/ComicCoreTests/SharedFixtureTests.swift`) and the
Windows app's C# tests (`windows/tests/KomaReader.Core.Tests`), so the two apps work out the
same ids, put pages in the same order and merge records the same way.

- `stable-ids.json`: library and book ids worked out from names.
- `natural-sort.json`: titles and page paths, each list already in the expected order.
- `record-merge.json`: two copies of a book record and the result of merging the first with the second.
- `keyed-merge.json`: the same for `tags.json` and `settings.json`.

Change a case only when the format itself changes, and run both test suites.
