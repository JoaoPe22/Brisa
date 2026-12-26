using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Wpf;

namespace Brisa;

/// O que impede a página de ser usada agora.
public enum TabProblem
{
    None,
    /// O processo da página acabou.
    Crashed,
    /// A página continua aberta, mas não reage.
    Unresponsive,
}

/// Uma aba. Enquanto `View` é null ela não foi carregada e quase não ocupa memória.
public class Tab : INotifyPropertyChanged
{
    string title = "Nova aba";
    string? url, homeUrl;
    byte[]? icon;
    BitmapSource? iconImage, preview;
    WebView2? view;
    TabProblem problem;
    bool isPinned, isLoading, canGoBack, canGoForward, isSuspended, isSelected, isSplit;
    bool isSecure = true;

    public string Title { get => title; set => Set(ref title, value); }
    public string? Url { get => url; set { if (Set(ref url, value)) Notify(nameof(Initial)); } }

    public bool IsPinned
    {
        get => isPinned;
        set { if (Set(ref isPinned, value)) HomeUrl = value ? Url : null; }
    }

    /// Endereço de uma aba fixada: ela volta para cá ao ser descarregada. Vem depois de `IsPinned`,
    /// que o preenche: o JSON é lido na ordem em que foi escrito.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HomeUrl { get => homeUrl; set => Set(ref homeUrl, value); }

    /// Ícone do site, em PNG, salvo junto com a aba.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? Icon
    {
        get => icon;
        set
        {
            icon = value;
            iconImage = Images.Decode(value);
            Notify(nameof(IconImage));
        }
    }

    [JsonIgnore] public BitmapSource? IconImage => iconImage;
    /// A inicial do endereço, enquanto não há ícone.
    [JsonIgnore] public string Initial => (Host?.Replace("www.", "") ?? Title) is { Length: > 0 } name ? name[..1].ToUpper() : "";
    [JsonIgnore] public string? Host => HostOf(Url);
    [JsonIgnore] public string MarkdownLink => $"[{Title}]({Url})";

    [JsonIgnore] public TabProblem Problem { get => problem; set => Set(ref problem, value); }
    [JsonIgnore] public WebView2? View { get => view; set { if (Set(ref view, value)) Notify(nameof(IsAwake)); } }
    [JsonIgnore] public bool IsLoading { get => isLoading; set => Set(ref isLoading, value); }
    [JsonIgnore] public bool CanGoBack { get => canGoBack; set => Set(ref canGoBack, value); }
    [JsonIgnore] public bool CanGoForward { get => canGoForward; set => Set(ref canGoForward, value); }
    /// Falso quando a página segura carregou algo por conexão insegura: some o cadeado.
    [JsonIgnore] public bool IsSecure { get => isSecure; set => Set(ref isSecure, value); }
    /// Congelada pelo motor: não gasta processador e libera memória, mas continua como estava.
    [JsonIgnore] public bool IsSuspended { get => isSuspended; set { if (Set(ref isSuspended, value)) Notify(nameof(IsAwake)); } }
    [JsonIgnore] public bool IsAwake => view != null && !isSuspended;
    /// É a aba escolhida do perfil dela.
    [JsonIgnore] public bool IsSelected { get => isSelected; set => Set(ref isSelected, value); }
    [JsonIgnore] public bool IsSplit { get => isSplit; set => Set(ref isSplit, value); }
    /// Imagem da página no Ctrl+Tab. A última fica, mesmo com a aba suspensa.
    [JsonIgnore] public BitmapSource? Preview { get => preview; set => Set(ref preview, value); }

    /// A janela em que a aba está. Depois de fechada, a última em que esteve.
    internal BrowserStore? Owner { get; set; }
    /// Aba que abriu esta: ao fechar um pop-up de login, a seleção volta para ela.
    [JsonIgnore] public Tab? Opener { get; init; }
    /// Quando foi usada pela última vez; nunca, se ainda não carregou.
    [JsonIgnore] public DateTime LastActive { get; set; }
    /// Endereço que a página está abrindo agora: o bloqueador nunca barra o que a pessoa pediu.
    [JsonIgnore] public string? PendingUrl { get; set; }
    /// A página pediu câmera ou microfone: não suspender.
    [JsonIgnore] public bool UsesCapture { get; set; }
    /// O último clique com o botão do meio ("m") ou com Ctrl ("c", e mais "s" de Shift e "a" de Alt):
    /// o link abre em segundo plano.
    [JsonIgnore] public (DateTime Time, string Keys) LastClick { get; set; } = (default, "");
    /// Quando a pessoa clicou em uma notificação desta aba. Vale para uma resposta do site só.
    [JsonIgnore] public DateTime NotificationClick { get; set; }
    /// Último texto buscado nesta página; outro texto começa uma busca nova.
    [JsonIgnore] public string? FoundText { get; set; }
    /// Conta as leituras do ícone: uma nova dispensa a que ainda está em andamento.
    [JsonIgnore] public int IconTurn { get; set; }
    /// Já há um pedido de abrir outro app na tela.
    [JsonIgnore] public bool IsAskingForApp { get; set; }
    /// Sites que a pessoa proibiu de pedir de novo, enquanto a aba existir.
    [JsonIgnore] public HashSet<string> HostsWithoutApps { get; } = [];
    /// Sites que a pessoa silenciou (alert, confirm, prompt), enquanto a aba existir.
    [JsonIgnore] public HashSet<string> HostsWithoutDialogs { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    public static string? HostOf(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;

    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    void Notify(string? name) => PropertyChanged?.Invoke(this, new(name));
}

static class Images
{
    /// Abre a imagem já no tamanho pedido, ou no dela mesma; null se não for uma imagem.
    public static BitmapSource? Decode(byte[]? data, int width = 0)
    {
        if (data is not { Length: > 0 }) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = width;
            image.StreamSource = new MemoryStream(data);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException
                                      or InvalidOperationException or OverflowException
                                      or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    public static byte[] Png(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
