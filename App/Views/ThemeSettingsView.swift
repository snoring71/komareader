import SwiftUI

/// Settings › Theme: one theme always, or Match System with a light and a dark theme.
struct ThemeSettingsView: View {
    @Environment(\.colorScheme) private var colorScheme
    private let store = ThemeStore.shared

    var body: some View {
        let matchSystem = store.choice.matchSystem
        ThemedForm {
            Section {
                Toggle("Match System", isOn: Binding(
                    get: { store.choice.matchSystem },
                    set: { on in withAnimation(.snappy) { store.setMatchSystem(on, currentlyDark: colorScheme == .dark) } }
                ))
                .accessibilityIdentifier("theme-match-system")
            } footer: {
                Text(matchSystem
                     ? "Uses your light theme while the \(DeviceKind.name) is in Light mode and your dark theme in Dark mode."
                     : "Uses one theme all the time, whatever the \(DeviceKind.name)'s Light or Dark setting.")
            }

            Section(matchSystem ? "Light Theme" : "Light Themes") {
                ThemeGrid(themes: AppTheme.lightThemes, store: store)
            }
            Section(matchSystem ? "Dark Theme" : "Dark Themes") {
                ThemeGrid(themes: AppTheme.darkThemes, store: store)
            }
        }
        .navigationTitle("Theme")
    }
}

private struct ThemeGrid: View {
    let themes: [AppTheme]
    let store: ThemeStore

    var body: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 128, maximum: 180), spacing: 14)], spacing: 16) {
            ForEach(themes) { theme in
                Button {
                    withAnimation(.snappy) { store.pick(theme) }
                } label: {
                    ThemeSwatch(theme: theme, selected: store.isPicked(theme))
                }
                .buttonStyle(.plain)
                .accessibilityIdentifier("theme-\(theme.id)")
                .accessibilityLabel(theme.name)
                .accessibilityAddTraits(store.isPicked(theme) ? .isSelected : [])
            }
        }
        .padding(.vertical, 8)
    }
}

/// A small picture of the library in a theme: its background, a sidebar, covers, text and the
/// accent, with the theme's name under it.
struct ThemeSwatch: View {
    let theme: AppTheme
    let selected: Bool

    var body: some View {
        VStack(spacing: 7) {
            preview
                .aspectRatio(1.45, contentMode: .fit)
                .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                .overlay {
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .strokeBorder(Color(uiColor: theme.text).opacity(0.14), lineWidth: 1)
                }
                .padding(4)
                .overlay {
                    RoundedRectangle(cornerRadius: 15, style: .continuous)
                        .strokeBorder(Color.themeAccent, lineWidth: 2.5)
                        .opacity(selected ? 1 : 0)
                }
            HStack(spacing: 4) {
                if selected {
                    Image(systemName: "checkmark.circle.fill").foregroundStyle(Color.themeAccent)
                }
                Text(theme.name)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
            }
            .font(.footnote.weight(selected ? .semibold : .regular))
            .foregroundStyle(Color.ink)
        }
        .contentShape(Rectangle())
    }

    private var preview: some View {
        let text = Color(uiColor: theme.text)
        return GeometryReader { geo in
            let w = geo.size.width
            let h = geo.size.height
            HStack(spacing: 0) {
                // The sidebar, with a selected row in the accent wash.
                VStack(alignment: .leading, spacing: h * 0.07) {
                    Capsule().fill(text.opacity(0.55)).frame(width: w * 0.16, height: h * 0.05)
                    Capsule().fill(Color(uiColor: theme.accent).opacity(0.35)).frame(width: w * 0.2, height: h * 0.07)
                    Capsule().fill(text.opacity(0.3)).frame(width: w * 0.14, height: h * 0.05)
                    Capsule().fill(text.opacity(0.3)).frame(width: w * 0.17, height: h * 0.05)
                    Spacer(minLength: 0)
                }
                .padding(.top, h * 0.14)
                .padding(.horizontal, w * 0.04)
                .frame(width: w * 0.28, height: h, alignment: .topLeading)
                .background(Color(uiColor: theme.surface))

                // The library: a title, a row of covers and the accent Resume pill.
                VStack(alignment: .leading, spacing: h * 0.08) {
                    Capsule().fill(text).frame(width: w * 0.3, height: h * 0.07)
                    HStack(spacing: w * 0.035) {
                        ForEach(0..<3, id: \.self) { _ in
                            RoundedRectangle(cornerRadius: 2, style: .continuous)
                                .fill(Color(uiColor: theme.fill))
                                .frame(width: w * 0.13, height: h * 0.3)
                        }
                    }
                    Capsule().fill(Color(uiColor: theme.secondary).opacity(0.7)).frame(width: w * 0.36, height: h * 0.045)
                    Spacer(minLength: 0)
                    HStack {
                        Spacer(minLength: 0)
                        Capsule().fill(Color(uiColor: theme.accent)).frame(width: w * 0.24, height: h * 0.12)
                            .overlay(Capsule().fill(Color(uiColor: theme.onAccent)).frame(width: w * 0.12, height: h * 0.035))
                    }
                }
                .padding(.top, h * 0.14)
                .padding(.bottom, h * 0.09)
                .padding(.horizontal, w * 0.06)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            }
            .background(Color(uiColor: theme.background))
        }
    }
}
