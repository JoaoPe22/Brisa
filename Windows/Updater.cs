using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NetSparkleUpdater;
using NetSparkleUpdater.AssemblyAccessors;
using NetSparkleUpdater.Configurations;
using NetSparkleUpdater.Enums;
using NetSparkleUpdater.SignatureVerifiers;

namespace Brisa;

/// Atualizações pelo NetSparkle, o irmão do Sparkle do Mac: uma vez por dia, o Brisa procura versões
/// novas no GitHub, mostra as novidades e instala ao reabrir. Cada versão só é aceita com a assinatura
/// feita pela chave de quem publica. Fica desligado até o Brisa.csproj ter o endereço e a chave.
class Updater
{
    static readonly string Feed = Metadata("EnderecoAtualizacoes"), Key = Metadata("ChaveAtualizacoes");
    static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromHours(1) };
    SparkleUpdater? sparkle;
    Preferences? prefs;
    bool isBusy;

    public bool IsAvailable => sparkle != null;
    public static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    public bool ChecksAutomatically
    {
        get => prefs?.ChecksUpdates == true;
        set
        {
            if (prefs is null) return;
            prefs.ChecksUpdates = value;
            prefs.Save();
            CheckIfDue();
        }
    }

    public void Start(Preferences preferences, Action quit)
    {
        prefs = preferences;
        // Sem https, alguém na rede poderia ao menos esconder as versões novas. Neste PC, serve para testar.
        if (Key.Length == 0 || !Uri.TryCreate(Feed, UriKind.Absolute, out var url)
            || (url.Scheme != "https" && !url.IsLoopback) || Environment.ProcessPath is not { } current) return;
#if !DEBUG
        sparkle = new PortableUpdater(Feed, new Ed25519Checker(SecurityMode.Strict, Key))
        {
            Configuration = new DefaultConfiguration(new AssemblyDiagnosticsAccessor(current)),
            RelaunchAfterUpdate = true,
            // O GitHub entrega o arquivo em um endereço sem o nome dele: vale o nome do link, que termina em .exe.
            CheckServerFileName = false,
            // Sem o "start", o cmd escondido que faz a troca ficaria aberto junto com o Brisa.
            RelaunchAfterUpdateCommandPrefix = "start \"\" ",
            RestartExecutableName = current.Replace("%", "%%"),
        };
        sparkle.CloseApplication += () => quit();
        timer.Tick += (_, _) => CheckIfDue();
        timer.Start();
        CheckIfDue();
#endif
    }

    void CheckIfDue()
    {
        if (ChecksAutomatically && DateTime.UtcNow - prefs!.LastUpdateCheck > Interval) Run(isManual: false);
    }

    public void Check() => Run(isManual: true);

    /// Na procura automática, só fala com a pessoa se houver uma versão nova.
    async void Run(bool isManual)
    {
        if (sparkle is null || isBusy) return;
        isBusy = true;
        try
        {
            var found = await sparkle.CheckForUpdatesQuietly();
            if (found.Status == UpdateStatus.CouldNotDetermine)
            {
                if (isManual) Dialogs.Show("Não foi possível procurar atualizações", "Confira a internet e tente de novo.");
                return;
            }
            prefs!.LastUpdateCheck = DateTime.UtcNow;
            prefs.Save();
            if (found.Status != UpdateStatus.UpdateAvailable || found.Updates.FirstOrDefault() is not { } item)
            {
                if (isManual) Dialogs.Show("O Brisa está atualizado", $"A versão {Version} é a mais nova.");
                return;
            }
            await Update(sparkle, item);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Dialogs.Show("Não foi possível atualizar", e.Message);
        }
        finally
        {
            isBusy = false;
        }
    }

    static async Task Update(SparkleUpdater sparkle, AppCastItem item)
    {
        var name = $"Brisa {item.Version}";
        if (!Dialogs.Confirm($"{name} está disponível", item.Description?.Trim() ?? "", "Atualizar", "Depois")) return;
        if (!CanReplaceItself())
        {
            Dialogs.Show("O Brisa não pode trocar o próprio arquivo",
                "A pasta em que ele está não permite alterações. Mova o Brisa.exe para uma pasta sua, como Documentos, e tente de novo.");
            return;
        }
        if (await Download(sparkle, item, $"Baixando o {name}…") is not { } file) return;
        if (Dialogs.Confirm($"{name} está pronto", "O Brisa fecha e abre de novo na versão nova, com as mesmas abas.", "Reiniciar agora", "Depois"))
            await sparkle.InstallUpdate(item, file);
    }

    static bool CanReplaceItself()
    {
        try
        {
            var probe = Path.Combine(AppContext.BaseDirectory, Path.GetRandomFileName());
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// Arquivo baixado e com a assinatura conferida, ou null se a pessoa desistiu ou algo deu errado.
    static async Task<string?> Download(SparkleUpdater sparkle, AppCastItem item, string title)
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? problem = null;
        var bar = new ProgressBar { Height = 4, Width = 300, Margin = new(0, 14, 0, 0) };
        var window = new Window
        {
            Title = "Brisa",
            Owner = Application.Current.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Content = new StackPanel { Margin = new(24, 20, 24, 24), Children = { new TextBlock { Text = title }, bar } },
        };

        void OnProgress(object _, AppCastItem __, NetSparkleUpdater.Events.ItemDownloadProgressEventArgs e) =>
            bar.Dispatcher.BeginInvoke(() => bar.Value = e.ProgressPercentage);
        void OnFinished(AppCastItem _, string path) => result.TrySetResult(path);
        void OnCorrupt(AppCastItem _, string? __)
        {
            problem = "O arquivo baixado não tem a assinatura de quem publica o Brisa e foi recusado.";
            result.TrySetResult(null);
        }
        void OnError(AppCastItem _, string? __, Exception e)
        {
            problem ??= e.Message;
            result.TrySetResult(null);
        }

        sparkle.DownloadMadeProgress += OnProgress;
        sparkle.DownloadFinished += OnFinished;
        sparkle.DownloadedFileIsCorrupt += OnCorrupt;
        sparkle.DownloadHadError += OnError;
        // Fechar a janela no meio é desistir.
        window.Closed += (_, _) =>
        {
            if (result.TrySetResult(null)) sparkle.CancelFileDownload();
        };
        try
        {
            window.Show();
            await sparkle.InitAndBeginDownload(item);
            return await result.Task;
        }
        finally
        {
            sparkle.DownloadMadeProgress -= OnProgress;
            sparkle.DownloadFinished -= OnFinished;
            sparkle.DownloadedFileIsCorrupt -= OnCorrupt;
            sparkle.DownloadHadError -= OnError;
            window.Close();
            if (problem != null) Dialogs.Show("Não foi possível atualizar", problem);
        }
    }

    static string Metadata(string name) => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == name)?.Value?.Trim() ?? "";

    /// O Brisa é um .exe só, sem instalador: instalar é pôr o novo no lugar dele, com o Brisa já fechado.
    class PortableUpdater(string feed, Ed25519Checker checker) : SparkleUpdater(feed, checker)
    {
        protected override string GetWindowsInstallerCommand(string downloadFilePath)
        {
            // Em um arquivo .cmd, "%" precisa ser dobrado para valer como letra.
            static string Quote(string path) => $"\"{path.Replace("%", "%%")}\"";
            if (!Path.GetExtension(downloadFilePath).Equals(".exe", StringComparison.OrdinalIgnoreCase) || Environment.ProcessPath is not { } current)
                return base.GetWindowsInstallerCommand(downloadFilePath);
            return $"move /Y {Quote(downloadFilePath)} {Quote(current)}";
        }
    }
}
