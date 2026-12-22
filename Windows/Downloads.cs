using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Brisa;

public enum DownloadState { Running, Finished, Failed }

public class DownloadItem(CoreWebView2DownloadOperation operation, string file, bool isPrivate) : INotifyPropertyChanged
{
    public CoreWebView2DownloadOperation Operation => operation;
    public string File => file;
    public string Name => Path.GetFileName(file);
    public bool IsPrivate => isPrivate;
    public bool LeavesWhenDone { get; set; }

    public DownloadState State => operation.State switch
    {
        CoreWebView2DownloadState.InProgress => DownloadState.Running,
        CoreWebView2DownloadState.Completed => DownloadState.Finished,
        _ => DownloadState.Failed,
    };
    public bool IsRunning => State == DownloadState.Running;
    /// O servidor nem sempre diz o tamanho: aí a barra só mostra que está andando.
    public bool HasSize => operation.TotalBytesToReceive is > 0;
    public double Progress => HasSize ? (double)operation.BytesReceived / operation.TotalBytesToReceive!.Value : 0;
    public string Symbol => State switch
    {
        DownloadState.Running => "\uE896",
        DownloadState.Finished => "\uE73E",
        _ => "\uE7BA",
    };
    public string Help => State switch
    {
        DownloadState.Running => Name,
        DownloadState.Finished => "Mostrar na pasta",
        _ => $"O download falhou ({operation.InterruptReason})",
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    /// Tudo aqui vem do motor: avisa que qualquer coisa pode ter mudado.
    public void Refresh() => PropertyChanged?.Invoke(this, new(null));
}

/// Salva os arquivos na pasta Downloads. O nome livre ("arquivo (1).pdf") e a marca de arquivo
/// vindo da internet, que o SmartScreen confere, são postos pelo motor.
public class DownloadManager
{
    public ObservableCollection<DownloadItem> Items { get; } = [];
    /// Resposta da pessoa para cada site, até o Brisa ser fechado. Vários downloads
    /// seguidos do mesmo site esperam a mesma pergunta.
    readonly Dictionary<(string Site, bool IsPrivate), Task<bool>> permissions = [];

    public event Action? Changed;

    public bool HasRunning => Items.Any(i => i.IsRunning);

    public async void Track(CoreWebView2DownloadStartingEventArgs e, string site, bool isPrivate)
    {
        e.Handled = true; // A lista é a do Brisa, não a do Edge.
        using var deferral = e.GetDeferral();
        if (!permissions.TryGetValue((site, isPrivate), out var answer))
            // Uma janela aberta de dentro do evento travaria o motor: fica para logo depois.
            permissions[(site, isPrivate)] = answer = Dispatcher.CurrentDispatcher.InvokeAsync(() => Dialogs.Ask(
                $"Permitir downloads de {(site.Length == 0 ? "esta página" : site)}?",
                "A resposta vale para este site até o Brisa ser fechado.", "Permitir", "Recusar").Accepted).Task;
        if (!await answer)
        {
            e.Cancel = true;
            return;
        }

        var item = new DownloadItem(e.DownloadOperation, e.ResultFilePath, isPrivate);
        item.Operation.BytesReceivedChanged += (_, _) => item.Refresh();
        item.Operation.StateChanged += (_, _) =>
        {
            item.Refresh();
            if (item.LeavesWhenDone && !item.IsRunning) Items.Remove(item);
            Changed?.Invoke();
        };
        Items.Insert(0, item);
        Changed?.Invoke();
    }

    public void Remove(DownloadItem item)
    {
        if (item.IsRunning) item.Operation.Cancel();
        Items.Remove(item);
        Changed?.Invoke();
    }

    /// Fim da navegação anônima: a lista não mostra mais o que foi baixado nela. Os que ainda
    /// estão em andamento terminam e saem da lista em seguida.
    public void ForgetPrivate()
    {
        foreach (var item in Items.Where(i => i.IsPrivate).ToList())
        {
            if (item.IsRunning) item.LeavesWhenDone = true;
            else Items.Remove(item);
        }
        foreach (var key in permissions.Keys.Where(k => k.IsPrivate).ToList()) permissions.Remove(key);
        Changed?.Invoke();
    }

    public static void Reveal(DownloadItem item)
    {
        if (item.State == DownloadState.Finished && File.Exists(item.File))
            Process.Start("explorer.exe", $"/select,\"{item.File}\"");
    }

    public static void OpenFolder() => Process.Start("explorer.exe", "shell:Downloads");
}
