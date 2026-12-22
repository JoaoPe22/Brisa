import SwiftUI

// Liquid Glass no macOS 26; nos anteriores, o material translúcido de sempre.
// Regra do projeto: vidro só nos controles que flutuam, nunca vidro sobre vidro nem em cada aba da lista.

extension View {
    @ViewBuilder
    func glass(in shape: some Shape, interactive: Bool = false) -> some View {
        if #available(macOS 26, *) {
            glassEffect(.regular.interactive(interactive), in: shape)
        } else {
            background(shape.fill(.regularMaterial))
                .overlay(shape.stroke(Color.primary.opacity(0.1)))
        }
    }

    @ViewBuilder
    func glassButton(prominent: Bool = false) -> some View {
        if #available(macOS 26, *) {
            if prominent { buttonStyle(.glassProminent) } else { buttonStyle(.glass) }
        } else {
            if prominent { buttonStyle(.borderedProminent) } else { buttonStyle(.bordered) }
        }
    }
}

/// Desenha vários vidros próximos de uma vez só, o que custa menos à placa de vídeo.
struct GlassGroup<Content: View>: View {
    @ViewBuilder let content: Content

    var body: some View {
        if #available(macOS 26, *) {
            GlassEffectContainer(spacing: 0) { content }
        } else {
            content
        }
    }
}

/// Deixa ver, desfocado, o que está atrás da janela.
struct WindowBlur: NSViewRepresentable {
    func makeNSView(context: Context) -> NSVisualEffectView {
        let view = NSVisualEffectView()
        view.material = .underWindowBackground
        view.blendingMode = .behindWindow
        return view
    }

    func updateNSView(_ view: NSVisualEffectView, context: Context) {}
}

/// Cartão onde a página aparece, separado do vidro da janela.
@MainActor
private struct PageCard: ViewModifier {
    @EnvironmentObject private var prefs: Preferences

    func body(content: Content) -> some View {
        content
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Color(nsColor: .windowBackgroundColor))
            .clipShape(RoundedRectangle(cornerRadius: prefs.floatingPage ? 14 : 0))
            .shadow(color: .black.opacity(prefs.floatingPage ? 0.14 : 0), radius: 5, y: 1)
    }
}

extension View {
    @MainActor func pageCard() -> some View { modifier(PageCard()) }
}
