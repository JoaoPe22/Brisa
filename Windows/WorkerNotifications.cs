using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Brisa;

/// Notificações que a página pede ao service worker dela. O motor não as entrega ao Brisa: elas viram
/// notificações comuns, e o clique volta ao service worker, que sabe qual conversa ou tela abrir.
/// As que o próprio service worker cria, sem passar pela página, continuam fora do alcance.
static class WorkerNotifications
{
    public const string ClickMessage = "brisa:aviso:";

    /// Roda antes da página. O motor confere a permissão e a origem como em qualquer notificação.
    public const string Script = $$"""
        (() => {
          const worker = window.ServiceWorkerRegistration?.prototype, Plain = window.Notification;
          if (!worker?.showNotification || !Plain || !window.chrome?.webview || !navigator.serviceWorker) return;
          const { showNotification, getNotifications } = worker, webview = chrome.webview, live = new Map();
          // O service worker pergunta a cada página se o clique foi nela: o endereço não serve, pode haver outra aba
          // com o mesmo. Este ouvinte é o primeiro da página, e o site não vê a pergunta.
          let clicked;
          navigator.serviceWorker.addEventListener('message', event => {
            const asked = event.data?.['{{ClickMessage}}'];
            if (!asked) return;
            event.stopImmediatePropagation();
            if (asked === clicked) event.ports[0]?.postMessage(true);
          });
          const tell = (registration, note) => {
            const { title, body, tag, icon, data } = note;
            clicked = crypto.randomUUID();
            const about = { script: registration.active?.scriptURL, scope: registration.scope, click: clicked, notice: { title, body, tag, icon, data } };
            let text;
            try { text = JSON.stringify(about); } catch { about.notice.data = null; text = JSON.stringify(about); }
            webview.postMessage('{{ClickMessage}}' + text);
          };
          worker.showNotification = async function (title, options) {
            // Sem permissão ou sem service worker ativo, o motor responde com o erro de sempre.
            if (arguments.length === 0 || Plain.permission !== 'granted' || !this.active) return showNotification.apply(this, arguments);
            // Uma notificação comum não aceita botões.
            const note = new Plain(title, { ...options, actions: undefined });
            live.set(note, this.scope);
            // O motor não avisa o fechamento depois de um clique.
            note.addEventListener('click', () => { live.delete(note); tell(this, note); });
            note.addEventListener('close', () => live.delete(note));
          };
          worker.getNotifications = async function (filter) {
            const own = [...live].filter(([note, scope]) => scope === this.scope && (!filter?.tag || note.tag === filter.tag)).map(([note]) => note);
            return [...own, ...await getNotifications.apply(this, arguments)];
          };
        })();
        """;

    /// Entrega o clique ao service worker. Um evento criado por código não pode focar nem abrir janelas:
    /// a aba já foi mostrada pelo Brisa, e os endereços pedidos voltam para ele abrir.
    /// Os sites costumam falar com a primeira página da lista, que tem de ser a da notificação.
    const string Dispatcher = $$"""
        (async (notice, click) => {
          const opened = [], waits = [];
          const { openWindow, matchAll } = Clients.prototype, { focus } = WindowClient.prototype;
          const event = new Event('notificationclick');
          const values = { notification: { ...notice, actions: [], close() {} }, action: '', reply: null, waitUntil: wait => { waits.push(wait); } };
          for (const name in values) Object.defineProperty(event, name, { value: values[name] });
          Clients.prototype.openWindow = async url => { opened.push(new URL(url, location.href).href); return null; };
          WindowClient.prototype.focus = async function () { return this; };
          let sender;
          Clients.prototype.matchAll = async function () { return [...await matchAll.apply(this, arguments)].sort((a, b) => (b.id === sender) - (a.id === sender)); };
          try {
            const pages = await matchAll.call(clients, { type: 'window', includeUncontrolled: true });
            sender = await Promise.race([new Promise(done => setTimeout(done, 500)), ...pages.map(page => new Promise(done => {
              const { port1, port2 } = new MessageChannel();
              port1.onmessage = () => done(page.id);
              page.postMessage({ '{{ClickMessage}}': click }, [port2]);
            }))]);
            self.dispatchEvent(event);
            await Promise.race([Promise.allSettled(waits), new Promise(done => setTimeout(done, 5000))]);
          } finally {
            Clients.prototype.openWindow = openWindow;
            Clients.prototype.matchAll = matchAll;
            WindowClient.prototype.focus = focus;
          }
          return opened;
        })
        """;

    /// Endereço que o site quis abrir com o clique, ou null. `page` é o endereço de quem mandou a mensagem.
    public static async Task<string?> Click(CoreWebView2 core, string page, string message)
    {
        try
        {
            using var about = JsonDocument.Parse(message);
            var script = about.RootElement.GetProperty("script").GetString();
            var scope = about.RootElement.GetProperty("scope").GetString();
            // Uma página só fala com o service worker do próprio site.
            if (script is null || scope is null || !IsSameOrigin(script, page) || !IsSameOrigin(scope, page)) return null;
            if (await FindWorker(core, script, scope) is not { } target) return null;

            using var attached = await SiteIcon.Call(core, "Target.attachToTarget", new { targetId = target, flatten = true });
            var click = about.RootElement.TryGetProperty("click", out var id) ? JsonSerializer.Serialize(id) : "null";
            var session = attached.RootElement.GetProperty("sessionId").GetString()!;
            try
            {
                using var answer = JsonDocument.Parse(await core.CallDevToolsProtocolMethodForSessionAsync(session, "Runtime.evaluate",
                    JsonSerializer.Serialize(new
                    {
                        expression = $"{Dispatcher}({JsonSerializer.Serialize(about.RootElement.GetProperty("notice"))}, {click})",
                        awaitPromise = true,
                        returnByValue = true,
                    })));
                return answer.RootElement.GetProperty("result").TryGetProperty("value", out var opened) && opened.ValueKind == JsonValueKind.Array
                    ? opened.EnumerateArray().Select(u => u.GetString()).FirstOrDefault()
                    : null;
            }
            finally
            {
                // Observado, o service worker nunca descansaria.
                using var _ = await SiteIcon.Call(core, "Target.detachFromTarget", new { sessionId = session });
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or COMException or InvalidOperationException or ArgumentException)
        {
            return null; // A página ou o service worker fechou no meio: a aba já está na tela.
        }
    }

    static bool IsSameOrigin(string address, string page) =>
        Uri.TryCreate(address, UriKind.Absolute, out var one) && Uri.TryCreate(page, UriKind.Absolute, out var other)
        && one.Scheme is "http" or "https" && one.GetLeftPart(UriPartial.Authority) == other.GetLeftPart(UriPartial.Authority);

    /// Parado há algum tempo, o service worker precisa ser acordado antes.
    static async Task<string?> FindWorker(CoreWebView2 core, string script, string scope)
    {
        using var own = await SiteIcon.Call(core, "Target.getTargetInfo", new { });
        var context = ContextOf(own.RootElement.GetProperty("targetInfo"));
        for (var turn = 0; turn < 10; turn++)
        {
            using var targets = await SiteIcon.Call(core, "Target.getTargets", new { });
            foreach (var info in targets.RootElement.GetProperty("targetInfos").EnumerateArray())
                // O mesmo site pode estar aberto em outro perfil, com outra conta.
                if (info.GetProperty("type").GetString() == "service_worker" && info.GetProperty("url").GetString() == script && ContextOf(info) == context)
                    return info.GetProperty("targetId").GetString();
            if (turn == 0)
            {
                using var enabled = await SiteIcon.Call(core, "ServiceWorker.enable", new { });
                using var started = await SiteIcon.Call(core, "ServiceWorker.startWorker", new { scopeURL = scope });
                using var disabled = await SiteIcon.Call(core, "ServiceWorker.disable", new { });
            }
            await Task.Delay(100);
        }
        return null;
    }

    static string? ContextOf(JsonElement info) => info.TryGetProperty("browserContextId", out var id) ? id.GetString() : null;
}
