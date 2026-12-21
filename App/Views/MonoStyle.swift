import SwiftUI
import UIKit

// The app's black-and-white look (#55). The theme colors (`Color.ink`, `Color.themeAccent`,
// `Color.onAccent`, the Read tab's colors) are in Theme/ThemeStore.swift: in Light, Black and
// Charcoal the accent is the text color, so these stay black and white there.

/// A switch in the theme's accent (black and white in Light and Black) instead of green: on is a solid accent track with an inverted
/// knob on the right, off is the usual grey track with a white knob on the left. Set once at
/// the app root, so every `Toggle` uses it.
struct MonoToggleStyle: ToggleStyle {
    private static let size = CGSize(width: 51, height: 31)
    private static let inset: CGFloat = 2

    func makeBody(configuration: Configuration) -> some View {
        MonoToggle(configuration: configuration)
    }

    private struct MonoToggle: View {
        let configuration: Configuration
        @Environment(\.isEnabled) private var isEnabled

        var body: some View {
            HStack {
                configuration.label
                Spacer(minLength: 12)
                track
            }
            .contentShape(Rectangle())
            .onTapGesture(perform: flip)
            .opacity(isEnabled ? 1 : 0.5)
            .sensoryFeedback(.selection, trigger: configuration.isOn)
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(.isToggle)
            .accessibilityValue(configuration.isOn ? "1" : "0")
            .accessibilityAction(.default, flip)
        }

        private var track: some View {
            let size = MonoToggleStyle.size
            let knob = size.height - MonoToggleStyle.inset * 2
            let on = configuration.isOn
            return Capsule()
                .fill(on ? Color.themeAccent : Color.themeSwitchOff)
                .frame(width: size.width, height: size.height)
                .overlay(alignment: on ? .trailing : .leading) {
                    Circle()
                        .fill(on ? Color.onAccent : Color.white)
                        .shadow(color: .black.opacity(0.18), radius: 2, y: 1)
                        .frame(width: knob, height: knob)
                        .padding(MonoToggleStyle.inset)
                }
                .animation(.spring(duration: 0.25, bounce: 0.15), value: on)
        }

        private func flip() {
            guard isEnabled else { return }
            configuration.isOn.toggle()
        }
    }
}

/// A thin bar showing how far through a book the reader is: the theme's accent at full
/// strength on a faded track of the same color.
struct MonoProgressBar: View {
    let fraction: Double
    var height: CGFloat = 3

    var body: some View {
        GeometryReader { geo in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.themeAccent.opacity(0.2))
                Capsule().fill(Color.themeAccent)
                    .frame(width: geo.size.width * min(max(fraction, 0), 1))
            }
        }
        .frame(height: height)
    }
}
