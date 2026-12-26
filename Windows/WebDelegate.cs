using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Brisa;

/// Responde aos eventos do motor em todas as abas.
class WebDelegate
{
    const string ClickMessage = "brisa:clique:";

    /// Avisa do clique com o botão do meio ou com Ctrl antes de o link abrir: o motor não conta como ele foi.
    const string Script =
        $"addEventListener('mousedown',e=>{{if(e.isTrusted&&(e.button===1||e.ctrlKey))chrome.webview.postMessage('{ClickMessage}'"
        + "+(e.button===1?'m':'')+(e.ctrlKey?'c':'')+(e.shiftKey?'s':'')+(e.altKey?'a':''))},true)";

    public async Task Attach(Tab tab, Space space, WebView2 view)
    {
        var core = view.CoreWebView2;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        tab.Owner!.Blocker.Apply(core);

        core.DocumentTitleChanged += (_, _) =>
            tab.Title = core.DocumentTitle is { Length: > 0 } title ? title : core.Source;
        core.SourceChanged += (_, e) =>
        {
            var oldHost = tab.Host;
            tab.Url = core.Source;
            // Mantém o ícone salvo enquanto a pessoa continua no mesmo site.
            if (tab.Host != oldHost) tab.Icon = null;
            if (!e.IsNewDocument) RecordInPageNavigation(tab, core.Source);
            tab.Owner!.ScheduleSave();
        };
        core.HistoryChanged += (_, _) =>
        {
            tab.CanGoBack = core.CanGoBack;
            tab.CanGoForward = core.CanGoForward;
        };
        core.NavigationStarting += (_, e) =>
        {
            tab.PendingUrl = e.Uri;
            tab.IsLoading = true;
        };
        core.ContentLoading += (_, e) =>
        {
            // Depois de uma queda, o motor abre sozinho uma página de erro: o aviso continua.
            if (!e.IsErrorPage) tab.Problem = TabProblem.None;
            tab.UsesCapture = false;
            tab.IsSecure = true;
            tab.FoundText = null;
        };
        core.DOMContentLoaded += (_, _) => tab.Owner!.Blocker.HideAds(core, tab, space.IsPrivate);
        core.NavigationCompleted += (_, e) =>
        {
            tab.IsLoading = false;
            if (e.IsSuccess && tab.Url is { } url) tab.Owner!.Record(url, tab);
            tab.Owner!.ScheduleSave();
            tab.Owner!.RefreshPreview(tab);
        };
        core.FaviconChanged += (_, _) => _ = ReadIcon(tab, core);
        core.NewWindowRequested += (_, e) => OpenWindow(tab, tab.Owner!.SpaceOf(tab) ?? space, core, e);
        core.WebMessageReceived += (_, e) =>
        {
            if (e.WebMessageAsJson.StartsWith('"' + WorkerNotifications.ClickMessage, StringComparison.Ordinal))
            {
                FollowNotification(tab, core, e.Source, e.TryGetWebMessageAsString()[WorkerNotifications.ClickMessage.Length..]);
                return;
            }
            if (!e.WebMessageAsJson.StartsWith('"' + ClickMessage, StringComparison.Ordinal)) return;
            tab.LastClick = (DateTime.UtcNow, e.WebMessageAsJson[(ClickMessage.Length + 1)..].TrimEnd('"'));
        };
        core.WebResourceRequested += (_, e) => tab.Owner!.Blocker.Filter(core, e, tab, space.IsPrivate);
        core.DownloadStarting += (_, e) => tab.Owner!.Downloads.Track(e, tab.Host ?? "", space.IsPrivate);
        core.PermissionRequested += (_, e) =>
        {
            tab.UsesCapture |= e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone;
            if (e.PermissionKind == CoreWebView2PermissionKind.Notifications) AskToNotify(tab, view, e);
        };
        core.NotificationReceived += (_, e) =>
        {
            e.Handled = true; // Quem mostra é o Brisa, não o Windows.
            NotificationWindow.Add(new(tab, core, e), tab.Owner!.Prefs);
        };
        core.ScriptDialogOpening += (_, e) => ShowScriptDialog(tab, view, e);
        core.LaunchingExternalUriScheme += (_, e) => OpenExternally(tab, view, e);
        core.ContainsFullScreenElementChanged += (_, _) => tab.Owner!.SetFullScreen(tab, core.ContainsFullScreenElement);
        core.Find.MatchCountChanged += (_, _) => tab.Owner!.UpdateFindStatus(tab);
        core.Find.ActiveMatchIndexChanged += (_, _) => tab.Owner!.UpdateFindStatus(tab);
        view.GotFocus += (_, _) => tab.Owner!.FocusPane(tab);

        // Fechar ou recriar a WebView2 dentro de um evento dela não é seguro: fica para logo depois.
        core.WindowCloseRequested += (_, _) =>
        {
            tab.Owner!.IsPageClosing = true;
            view.Dispatcher.BeginInvoke(() =>
            {
                tab.Owner!.IsPageClosing = false;
                tab.Owner!.Close(tab, remember: false);
            });
        };
        core.ProcessFailed += (_, e) =>
        {
            switch (e.ProcessFailedKind)
            {
                case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                    view.Dispatcher.BeginInvoke(() => tab.Owner!.EngineExited(tab, view));
                    break;
                case CoreWebView2ProcessFailedKind.RenderProcessExited:
                    tab.Problem = TabProblem.Crashed;
                    break;
                case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                    tab.Problem = TabProblem.Unresponsive;
                    break;
            }
            // Os outros processos o motor recria sozinho.
        };

        WatchSecurity(tab, core);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(Script);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WorkerNotifications.Script);
    }

    /// O clique em uma notificação do service worker pode abrir outra página do site. A mensagem vem da página,
    /// que pode mandá-la quando quiser: só vale logo depois de um clique de verdade, e uma vez.
    static async void FollowNotification(Tab tab, CoreWebView2 core, string page, string message)
    {
        if (DateTime.UtcNow - tab.NotificationClick > TimeSpan.FromSeconds(2)) return;
        tab.NotificationClick = default;
        if (await WorkerNotifications.Click(core, page, message) is { } url && url != tab.Url && CanOpenApart(url, "") && tab.View != null)
            tab.Owner!.NewTab(url, after: tab);
    }

    /// Página segura que carregou algo por conexão insegura: o cadeado some.
    static void WatchSecurity(Tab tab, CoreWebView2 core)
    {
        core.GetDevToolsProtocolEventReceiver("Security.visibleSecurityStateChanged").DevToolsProtocolEventReceived += (_, e) =>
        {
            using var json = JsonDocument.Parse(e.ParameterObjectAsJson);
            tab.IsSecure = json.RootElement.GetProperty("visibleSecurityState").GetProperty("securityState").GetString() == "secure";
        };
        _ = core.CallDevToolsProtocolMethodAsync("Security.enable", "{}");
    }

    /// Sites de página única trocam de endereço sem recarregar; espera o título assentar.
    async void RecordInPageNavigation(Tab tab, string url)
    {
        await Task.Delay(1000);
        if (tab.Url == url && !tab.IsLoading) tab.Owner!.Record(url, tab);
    }

    /// O do motor aparece logo, se a aba não tem nenhum; o nítido chega em seguida.
    static async Task ReadIcon(Tab tab, CoreWebView2 core)
    {
        var host = tab.Host;
        var turn = ++tab.IconTurn;
        try
        {
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            using var copy = new MemoryStream();
            if (stream != null) await stream.CopyToAsync(copy);
            if (copy.Length == 0 || tab.Host != host) return;
            var data = copy.ToArray();
            // Alguns ícones são enormes; na sessão basta uma versão pequena.
            var quick = data.Length > 8_000 && Images.Decode(data, 32) is { } small ? Images.Png(small) : data;
            tab.Icon ??= quick;
            // O motor avisa várias vezes enquanto a página abre: só a última procura.
            await Task.Delay(300);
            if (tab.IconTurn != turn || tab.Host != host) return;
            var sharp = await SiteIcon.Read(core);
            if (tab.IconTurn == turn && tab.Host == host) tab.Icon = sharp ?? quick;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException)
        {
            // A aba fechou enquanto o ícone vinha.
        }
    }

    // MARK: Links em outra aba ou janela

    /// Ctrl+clique (ou botão do meio) abre em segundo plano; Ctrl+Shift+clique abre e já mostra;
    /// Ctrl+Alt+clique, na janela rápida. O resto é pop-up da página.
    void OpenWindow(Tab tab, Space space, CoreWebView2 core, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // As teclas valem como estavam no clique; o teclado de agora serve para o Enter em um link.
        var keys = DateTime.UtcNow - tab.LastClick.Time < TimeSpan.FromSeconds(1.5) ? tab.LastClick.Keys : "";
        tab.LastClick = default;
        var isMiddle = keys.Contains('m');
        if (e.IsUserInitiated && (keys.Length > 0 || Native.IsControlDown))
        {
            e.Handled = true;
            if (!CanOpenApart(e.Uri, core.Source)) return;
            if (!isMiddle && (keys.Contains('a') || Native.IsAltDown)) tab.Owner!.OpenLittle(e.Uri, from: tab);
            else tab.Owner!.NewTab(e.Uri, select: keys.Contains('s') || Native.IsShiftDown, after: tab);
            return;
        }
        if (tab.Owner!.Blocker.BlocksPopup(e.Uri, tab, space.IsPrivate)) e.Handled = true;
        else tab.Owner!.OpenPopup(tab, space, e);
    }

    /// Abrir em outra aba ou janela é um carregamento feito pelo app, sem as travas do motor:
    /// uma página da web não pode usá-lo para chegar a data: ou a arquivos do computador.
    static bool CanOpenApart(string url, string page) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme is "http" or "https" || (uri.IsFile && page.StartsWith("file:", StringComparison.OrdinalIgnoreCase)));

    // MARK: Diálogos

    /// O motor nega as notificações sem perguntar: quem pergunta é o Brisa, uma vez por site. A resposta fica
    /// no perfil. De uma aba que não está na tela, o pedido é negado só desta vez.
    static void AskToNotify(Tab tab, WebView2 view, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (!tab.Owner!.IsShowing(tab))
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
            return;
        }
        var site = Tab.HostOf(e.Uri) ?? "esta página";
        var deferral = e.GetDeferral();
        view.Dispatcher.BeginInvoke(() =>
        {
            var accepted = Dialogs.Ask($"Permitir notificações de {site}?",
                "Elas aparecem no canto da tela enquanto a aba estiver aberta. Para mudar depois, vá em Ajustes > Privacidade.",
                "Permitir", "Recusar").Accepted;
            try
            {
                e.State = accepted ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                deferral.Complete();
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException)
            {
                // A página fechou com a pergunta na tela.
            }
        });
    }

    /// mailto:, tel:, zoommtg:… só abrem outro app com confirmação, uma por vez em cada aba.
    void OpenExternally(Tab tab, WebView2 view, CoreWebView2LaunchingExternalUriSchemeEventArgs e)
    {
        e.Cancel = true; // Quem pergunta e abre é o Brisa.
        var url = e.Uri;
        var page = tab.Host ?? "";
        if (tab.IsAskingForApp || tab.HostsWithoutApps.Contains(page) || !tab.Owner!.IsShowing(tab)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || Native.AppFor(uri.Scheme) is not { } app) return;

        var source = Tab.HostOf(e.InitiatingOrigin) ?? (page.Length == 0 ? "Esta página" : page);
        tab.IsAskingForApp = true;
        view.Dispatcher.BeginInvoke(() =>
        {
            var shown = url.Length > 200 ? url[..200] : url;
            var answer = Dialogs.Ask($"Abrir em {app}?", $"{source} quer abrir este link em outro aplicativo:\n{shown}", "Abrir",
                check: "Ignorar novos pedidos deste site nesta aba");
            tab.IsAskingForApp = false;
            if (answer.IsChecked) tab.HostsWithoutApps.Add(page);
            if (!answer.Accepted) return;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                Dialogs.Show("Não foi possível abrir o link", error.Message);
            }
        });
    }

    /// alert, confirm e prompt. Um site que os chama sem parar prenderia a janela: a pessoa pode
    /// silenciá-lo na aba. Os de abas em segundo plano são dispensados.
    void ShowScriptDialog(Tab tab, WebView2 view, CoreWebView2ScriptDialogOpeningEventArgs e)
    {
        var host = Tab.HostOf(e.Uri) ?? "";
        if (e.Kind == CoreWebView2ScriptDialogKind.Beforeunload && !tab.Owner!.IsShowing(tab))
        {
            e.Accept();
            return;
        }
        if (!tab.Owner!.IsShowing(tab) || tab.HostsWithoutDialogs.Contains(host)) return;

        var deferral = e.GetDeferral();
        view.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            var title = host.Length == 0 ? "Mensagem da página" : $"{host} diz:";
            const string silence = "Não mostrar mais avisos deste site nesta aba";
            var answer = e.Kind switch
            {
                CoreWebView2ScriptDialogKind.Alert => Dialogs.Ask(title, e.Message, "OK", cancel: null, check: silence),
                CoreWebView2ScriptDialogKind.Prompt => Dialogs.Ask(title, e.Message, "OK", input: e.DefaultText, check: silence),
                CoreWebView2ScriptDialogKind.Beforeunload =>
                    Dialogs.Ask("Sair desta página?", "O que você digitou pode não ter sido salvo.", "Sair", "Ficar"),
                _ => Dialogs.Ask(title, e.Message, "OK", check: silence),
            };
            if (answer.IsChecked) tab.HostsWithoutDialogs.Add(host);
            if (answer.Accepted)
            {
                if (e.Kind == CoreWebView2ScriptDialogKind.Prompt) e.ResultText = answer.Text;
                e.Accept();
            }
            deferral.Complete();
        });
    }
}
