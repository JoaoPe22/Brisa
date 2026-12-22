import WebKit

/// Percebe quando a pessoa digita em uma página, para a suspensão não apagar o texto.
/// Observa a digitação em vez de comparar valores: o React iguala `value` e `defaultValue`,
/// e assim também valem iframes e editores sem foco.
enum Drafts {
    static let handlerName = "brisaDraft"
    static let world = WKContentWorld.world(name: "Brisa")
    static let check = "typeof brisaHasDraft === 'function' && brisaHasDraft()"

    static let script = WKUserScript(source: """
    (function () {
        var edited = new Set();
        addEventListener('input', function (event) {
            var field = event.composedPath()[0];
            if (!event.isTrusted || edited.has(field)) return;
            edited.add(field);
            webkit.messageHandlers.\(handlerName).postMessage(null);
        }, true);
        window.brisaHasDraft = function () {
            return Array.from(edited).some(function (field) {
                if (!field.isConnected) return false;
                var text = field.isContentEditable ? field.innerText : field.value;
                return Boolean(text && text.trim());
            });
        };
    })()
    """, injectionTime: .atDocumentStart, forMainFrameOnly: false, in: world)
}
