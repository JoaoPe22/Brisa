import Foundation
import Sparkle

/// Atualizações pelo Sparkle: o Brisa procura versões novas uma vez por dia, mostra as novidades
/// e instala ao reabrir. Cada versão só é aceita com a assinatura feita pela chave de quem publica.
/// Fica desligado até `configurar-atualizacoes.sh` pôr no Info.plist o endereço e a chave.
@MainActor
final class Updater: ObservableObject {
    private let controller: SPUStandardUpdaterController?

    init() {
        let info = Bundle.main.infoDictionary ?? [:]
        let isConfigured = ["SUFeedURL", "SUPublicEDKey"].allSatisfy { !((info[$0] as? String) ?? "").isEmpty }
        controller = isConfigured
            ? SPUStandardUpdaterController(startingUpdater: true, updaterDelegate: nil, userDriverDelegate: nil)
            : nil
    }

    var isAvailable: Bool { controller != nil }

    var canCheck: Bool { controller?.updater.canCheckForUpdates ?? false }

    /// Fica guardado pelo próprio Sparkle.
    var checksAutomatically: Bool {
        get { controller?.updater.automaticallyChecksForUpdates ?? false }
        set {
            objectWillChange.send()
            controller?.updater.automaticallyChecksForUpdates = newValue
        }
    }

    func check() {
        controller?.checkForUpdates(nil)
    }
}
