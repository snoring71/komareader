import ComicCore
import SwiftUI

/// The book's page table (#165): every image in the book, in order, with what the reader does
/// with it. A page can be hidden, joined with the next page into one spread (shown together in
/// any layout), or shown on its own in two-page layout, which moves the pairs after it on by
/// one. Shift Pairs by One does that for the whole book, for spreads that are off from the start.
struct PageTableView: View {
    let state: ReaderState
    @Environment(\.dismiss) private var dismiss

    private typealias Table = BookRecord.PageTable

    var body: some View {
        NavigationStack {
            ScrollViewReader { proxy in
                List {
                    Section {
                        Toggle("Shift Pairs by One", isOn: Binding(
                            get: { state.pageTable.shift },
                            set: { on in state.changePageTable { $0.shift = on } }
                        ))
                        .accessibilityIdentifier("page-table-shift")
                    } footer: {
                        Text("In two-page layout, shows the page after the cover on its own, so every pair after it moves on by one. Use it when the two halves of drawn spreads land on different screens.")
                    }

                    Section {
                        ForEach(0..<state.pageCount, id: \.self) { page in
                            row(page)
                                .id(page)
                        }
                    } header: {
                        Text("Pages")
                    } footer: {
                        Text("Hidden pages are skipped when reading. Joined pages share one screen, as a spread, in portrait too. A page on its own stands alone in two-page layout, and the pages after it pair up from there.")
                    }
                }
                .onAppear { proxy.scrollTo(state.currentPage, anchor: .center) }
            }
            .navigationTitle("Page Table")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Reset") { state.changePageTable { $0 = Table(updatedAt: $0.updatedAt) } }
                        .disabled(state.pageTable.isEmpty)
                        .accessibilityIdentifier("page-table-reset")
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                        .accessibilityIdentifier("page-table-done")
                }
            }
        }
        .toggleStyle(MonoToggleStyle())
    }

    private func row(_ page: Int) -> some View {
        let table = state.pageTable
        let hidden = table.hidden.contains(page)
        return HStack(spacing: 14) {
            PageThumbnail(state: state, page: page)
                .opacity(hidden ? 0.35 : 1)
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    Text("Page \(page + 1)")
                        .font(.body.weight(.medium))
                    if state.currentPages.contains(page) {
                        Text("Showing")
                            .font(.caption.weight(.semibold))
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2)
                            .background(Capsule().fill(Color.primary.opacity(0.1)))
                    }
                }
                Text(description(of: page))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
            Menu {
                Button(hidden ? "Show Page" : "Hide Page", systemImage: hidden ? "eye" : "eye.slash") {
                    state.changePageTable { $0.toggle(\.hidden, page) }
                }
                if !hidden {
                    Toggle(isOn: Binding(get: { table.joined.contains(page) },
                                         set: { _ in state.changePageTable { $0.toggle(\.joined, page) } })) {
                        Label("Join with Next Page", systemImage: "rectangle.split.2x1")
                    }
                    .disabled(page == state.pageCount - 1)
                    Toggle(isOn: Binding(get: { table.alone.contains(page) },
                                         set: { _ in state.changePageTable { $0.toggle(\.alone, page) } })) {
                        Label("Show on Its Own", systemImage: "rectangle.portrait")
                    }
                    Divider()
                    Button("Go to Page", systemImage: "arrow.right") {
                        state.jump(toPage: page)
                        dismiss()
                    }
                }
            } label: {
                Image(systemName: "ellipsis.circle")
                    .font(.title3)
                    .foregroundStyle(.primary)
                    .frame(width: 44, height: 44)
                    .contentShape(Rectangle())
            }
            .accessibilityLabel("Page \(page + 1) Options")
            .accessibilityIdentifier("page-table-menu-\(page)")
        }
        .swipeActions(edge: .trailing) {
            Button(hidden ? "Show" : "Hide", systemImage: hidden ? "eye" : "eye.slash") {
                state.changePageTable { $0.toggle(\.hidden, page) }
            }
            .tint(.gray)
        }
    }

    /// What the reader does with the page, as the two-page layout shows it.
    private func description(of page: Int) -> String {
        let table = state.pageTable
        if table.hidden.contains(page) { return "Hidden" }
        var parts: [String] = []
        if table.joined.contains(page) { parts.append("Joined with the next page") }
        if table.alone.contains(page) { parts.append("On its own") }
        if let screen = state.twoPageScreens.first(where: { $0.contains(page) }) {
            if screen.count == 2, let other = screen.first(where: { $0 != page }) {
                if !table.joined.contains(page) && !table.joined.contains(other) {
                    parts.append("Pairs with page \(other + 1)")
                } else if table.joined.contains(other) {
                    parts.append("Joined with page \(other + 1)")
                }
            } else if parts.isEmpty {
                parts.append(state.isWide(page) ? "Wide page, on its own" : "On its own in two-page layout")
            }
        }
        return parts.joined(separator: " · ")
    }
}

/// A small picture of one page, loaded as the row appears.
private struct PageThumbnail: View {
    let state: ReaderState
    let page: Int
    @State private var image: UIImage?

    var body: some View {
        Group {
            if let image {
                Image(uiImage: image).resizable().scaledToFit()
            } else {
                Color.primary.opacity(0.06)
            }
        }
        .frame(width: 44, height: 62)
        .clipShape(RoundedRectangle(cornerRadius: 3, style: .continuous))
        .task(id: page) { image = await state.thumbnail(for: page) }
    }
}
