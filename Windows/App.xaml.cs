using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace Brisa;

public partial class App : Application
{
    /// Um Brisa por pasta de dados: dois ao mesmo tempo estragariam a sessão um do outro.
    static readonly string InstanceName =
        "Brisa-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Storage.Folder.ToLowerInvariant())))[..16];
    Mutex? mutex;
    /// O instalador.iss procura por este nome para saber que o Brisa está aberto.
    Mutex? openMark;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var links = e.Args.Select(LinkFrom).OfType<string>().ToList();
        mutex = new Mutex(true, InstanceName, out var isFirst);
        if (!isFirst)
        {
            HandOver(links);
            Shutdown();
            return;
        }

        openMark = new Mutex(false, "Brisa-Aberto");
        DefaultBrowser.FollowInstall();
        AddressParser.Check();
        FilterList.Check();
        Crx.Check();
        Storage.Check();
        TabBoard.Check();
        Storage.LockOldFiles();
        var prefs = Preferences.Load();
        ApplyTheme(prefs);
        AddressParser.Engine = prefs.SearchEngine;

        var window = new MainWindow(prefs);
        MainWindow = window;
        window.Show();
        window.Start();
        if (links.Count > 0) window.OpenFromOutside(links);
        _ = Listen();
    }

    public static void ApplyTheme(Preferences prefs) => Current.ThemeMode = prefs.Theme switch
    {
        Theme.Light => ThemeMode.Light,
        Theme.Dark => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    /// O Windows passa o link clicado, ou o caminho do arquivo, como argumento.
    static string? LinkFrom(string argument)
    {
        if (File.Exists(argument)) return new Uri(Path.GetFullPath(argument)).AbsoluteUri;
        return Uri.TryCreate(argument, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" or "file" ? url.AbsoluteUri : null;
    }

    // MARK: Um Brisa só

    /// Entrega os links ao Brisa já aberto, que vem para a frente.
    static void HandOver(List<string> links)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", InstanceName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            Native.AllowForeground();
            JsonSerializer.Serialize(pipe, links);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            MessageBox.Show("O Brisa já está aberto, mas não respondeu.", "Brisa");
        }
    }

    /// Os links vão para a janela usada por último.
    static async Task Listen()
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(InstanceName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var links = await JsonSerializer.DeserializeAsync<List<string>>(pipe, cancellationToken: limit.Token) ?? [];
                (Current.MainWindow as MainWindow)?.OpenFromOutside([.. links.Select(LinkFrom).OfType<string>()]);
            }
            catch (Exception e) when (e is IOException or JsonException or OperationCanceledException)
            {
                // O outro lado desistiu no meio: espera o próximo.
            }
            catch (UnauthorizedAccessException)
            {
                return; // Outro programa pegou o nome do canal: os links abrem só ao iniciar.
            }
        }
    }
}
