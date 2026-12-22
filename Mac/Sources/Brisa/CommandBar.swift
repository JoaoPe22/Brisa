import AppKit
import SwiftUI

/// Campo central de endereço e busca (⌘T e ⌘L), e do histórico (⌘Y).
@MainActor
struct CommandBar: View {
    @EnvironmentObject private var store: BrowserStore
    @State private var text: String
    /// O usuário já digitou? Evita sugestões sobre o endereço que veio preenchido.
    @State private var hasTyped = false
    @State private var highlighted: Int?

    private let mode: CommandMode
    /// Aba da janela rápida, quando a barra é dela.
    private let owner: Tab?
    private let onSubmit: (String) -> Void
    private let onChoose: (Suggestion) -> Void
    private let onCancel: () -> Void

    init(initialText: String, mode: CommandMode, owner: Tab? = nil, onSubmit: @escaping (String) -> Void,
         onChoose: @escaping (Suggestion) -> Void, onCancel: @escaping () -> Void) {
        self.mode = mode
        self.owner = owner
        self.onSubmit = onSubmit
        self.onChoose = onChoose
        self.onCancel = onCancel
        _text = State(initialValue: initialText)
    }

    var body: some View {
        let suggestions = hasTyped || mode == .history ? store.suggestions(for: text, mode: mode, owner: owner) : []
        ZStack(alignment: .top) {
            Color.black.opacity(0.12)
                .onTapGesture(perform: onCancel)
            VStack(spacing: 0) {
                HStack(spacing: 10) {
                    Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                    CommandField(
                        placeholder: mode == .history ? "Buscar no histórico" : "Pesquise ou digite um endereço",
                        text: Binding(get: { text }, set: { newValue in
                            text = newValue
                            hasTyped = true
                            highlighted = nil
                        }),
                        onMove: { move($0, count: suggestions.count) },
                        onSubmit: {
                            if let index = highlighted ?? (mode == .history ? 0 : nil), suggestions.indices.contains(index) {
                                onChoose(suggestions[index])
                            } else {
                                onSubmit(text)
                            }
                        },
                        onCancel: onCancel
                    )
                }
                .padding(.horizontal, 16)
                .frame(height: 52)

                if !suggestions.isEmpty {
                    Divider()
                    VStack(spacing: 2) {
                        ForEach(Array(suggestions.enumerated()), id: \.element.id) { index, suggestion in
                            row(suggestion, isHighlighted: index == highlighted)
                        }
                    }
                    .padding(8)
                }
            }
            .frame(maxWidth: 620)
            .glass(in: RoundedRectangle(cornerRadius: 24))
            .padding(.horizontal, 24)
            .padding(.top, 140)
        }
    }

    private func move(_ step: Int, count: Int) {
        guard count > 0 else { return }
        let next = (highlighted ?? -1) + step
        highlighted = next < 0 ? nil : min(next, count - 1)
    }

    private func row(_ suggestion: Suggestion, isHighlighted: Bool) -> some View {
        let title: String
        let detail: String
        let symbol: String
        switch suggestion {
        case .tab(let tab):
            title = tab.title
            detail = "Ir para a aba"
            symbol = "square.on.square"
        case .history(let entry):
            title = entry.title
            detail = entry.url
            symbol = "clock"
        }
        return HStack(spacing: 10) {
            Image(systemName: symbol).foregroundStyle(.secondary).frame(width: 18)
            Text(title).lineLimit(1)
            Text(detail).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
            Spacer(minLength: 0)
        }
        .font(.system(size: 13))
        .padding(.horizontal, 10)
        .frame(height: 34)
        .background(RoundedRectangle(cornerRadius: 16).fill(Color.primary.opacity(isHighlighted ? 0.1 : 0)))
        .contentShape(Rectangle())
        .onTapGesture { onChoose(suggestion) }
    }
}

/// NSTextField que assume o foco ao aparecer e repassa setas, Enter e Esc.
@MainActor
struct CommandField: NSViewRepresentable {
    let placeholder: String
    @Binding var text: String
    let onMove: (Int) -> Void
    let onSubmit: () -> Void
    let onCancel: () -> Void

    func makeCoordinator() -> Coordinator { Coordinator(parent: self) }

    func makeNSView(context: Context) -> AutoFocusTextField {
        let field = AutoFocusTextField()
        field.delegate = context.coordinator
        field.stringValue = text
        field.placeholderString = placeholder
        field.font = .systemFont(ofSize: 17)
        field.isBordered = false
        field.drawsBackground = false
        field.focusRingType = .none
        field.cell?.usesSingleLineMode = true
        field.cell?.isScrollable = true
        field.setContentHuggingPriority(.defaultLow, for: .horizontal)
        field.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        return field
    }

    func updateNSView(_ field: AutoFocusTextField, context: Context) {
        context.coordinator.parent = self
        if field.stringValue != text { field.stringValue = text }
    }

    @MainActor
    final class Coordinator: NSObject, NSTextFieldDelegate {
        var parent: CommandField

        init(parent: CommandField) {
            self.parent = parent
        }

        func controlTextDidChange(_ notification: Notification) {
            guard let field = notification.object as? NSTextField else { return }
            parent.text = field.stringValue
        }

        func control(_ control: NSControl, textView: NSTextView, doCommandBy selector: Selector) -> Bool {
            switch selector {
            case #selector(NSResponder.moveDown(_:)): parent.onMove(1)
            case #selector(NSResponder.moveUp(_:)): parent.onMove(-1)
            case #selector(NSResponder.insertNewline(_:)): parent.onSubmit()
            case #selector(NSResponder.cancelOperation(_:)): parent.onCancel()
            default: return false
            }
            return true
        }
    }
}

final class AutoFocusTextField: NSTextField {
    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        guard window != nil else { return }
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.window?.makeFirstResponder(self)
            self.currentEditor()?.selectAll(nil)
        }
    }
}
