import LibraryKit
import SwiftUI

/// Settings › Online Lookup (#173, #175): which sources are searched and in what order, how
/// titles and names are written, and whether data is saved into CBZ files.
struct LookupSettingsView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        ThemedForm {
            Section {
                ForEach($model.lookupSettings.sources) { $entry in
                    Toggle(isOn: $entry.isOn) {
                        VStack(alignment: .leading, spacing: 2) {
                            HStack(spacing: 6) {
                                Text(entry.source.name)
                                if entry.source.hasJapanese {
                                    Text("日本語")
                                        .font(.caption2)
                                        .padding(.horizontal, 5)
                                        .padding(.vertical, 1)
                                        .overlay(Capsule().stroke(.secondary))
                                        .foregroundStyle(.secondary)
                                }
                            }
                            Text(entry.source.about).font(.footnote).foregroundStyle(.secondary)
                        }
                    }
                    .accessibilityIdentifier("lookup-source-\(entry.source.rawValue)")
                }
                .onMove { from, to in model.lookupSettings.sources.move(fromOffsets: from, toOffset: to) }
            } header: {
                HStack {
                    Text("Sources")
                    Spacer()
                    EditButton().font(.footnote).textCase(nil)
                }
            } footer: {
                Text("Results are shown in this order. Series sources (MangaBaka, AniList, MangaUpdates) fill in what a whole series shares; Google Books, when turned on, adds each volume's own title, date and ISBN. Sources marked 日本語 keep Japanese titles and names.")
            }

            Section {
                Picker("Titles and Names", selection: $model.lookupSettings.nameStyle) {
                    ForEach(NameStyle.allCases) { Text($0.title).tag($0) }
                }
                .accessibilityIdentifier("lookup-name-style")
            } footer: {
                Text("How series titles and creators' names are written when a source has several forms, such as 葬送のフリーレン, Sousou no Frieren or Frieren: Beyond Journey's End.")
            }

            Section {
                Toggle("Match New Volumes", isOn: $model.lookupSettings.matchNewVolumes)
                    .accessibilityIdentifier("lookup-match-new-volumes")
            } footer: {
                Text("When you add a book to a series whose books are all matched to one series online, it gets the same series data. Its own title, date and ISBN are left for you to look up.")
            }

            Section {
                Toggle("Save Data into Comic Files", isOn: $model.lookupSettings.writeComicInfo)
                    .accessibilityIdentifier("lookup-write-comicinfo")
            } footer: {
                Text("After a match is applied, saves the book's data as ComicInfo.xml inside its CBZ file, so other apps such as Komga, Kavita and Panels can read it. Only CBZ files on this device are changed; the pages are not touched. Off, Comic Reader never changes your comic files.")
            }

            Section("Credits") {
                ForEach(LookupSource.allCases) { source in
                    Link(destination: source.website) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(source.name).foregroundStyle(.primary)
                            Text(source.credit).font(.footnote).foregroundStyle(.secondary)
                        }
                    }
                }
            }
        }
        .navigationTitle("Online Lookup")
        .navigationBarTitleDisplayMode(.inline)
    }
}
