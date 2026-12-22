using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace Brisa;

/// Navegador padrão. O Windows só deixa a própria pessoa escolher, nas Configurações: o Brisa se
/// apresenta como opção (só para este usuário, sem precisar de administrador) e abre a tela certa.
static class DefaultBrowser
{
    const string Name = "Brisa", LinkClass = "BrisaURL", FileClass = "BrisaHTML";
    const string Client = @"Software\Clients\StartMenuInternet\" + Name;

    static string Exe => Environment.ProcessPath ?? "";
    static string OpenCommand => $"\"{Exe}\" \"%1\"";

    /// Escolhido pela pessoa e apontando para este .exe: se ele mudou de pasta, precisa ser registrado de novo.
    public static bool IsDefault
    {
        get
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            using var command = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{LinkClass}\shell\open\command");
            return choice?.GetValue("ProgId") as string == LinkClass && command?.GetValue(null) as string == OpenCommand;
        }
    }

    /// Quem usava o Brisa.exe avulso e agora o instalou: os links passam a abrir no instalado.
    public static void FollowInstall()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + Path.DirectorySeparatorChar;
        if (!Exe.StartsWith(programs, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var command = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{LinkClass}\shell\open\command");
            if (command?.GetValue(null) is string registered && registered != OpenCommand) Register();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Os Ajustes mostram que o Brisa não é o padrão e deixam registrar de novo.
        }
    }

    public static void Register()
    {
        foreach (var (name, title) in new[] { (LinkClass, "Link do Brisa"), (FileClass, "Página do Brisa") })
        {
            using var type = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{name}");
            type.SetValue(null, title);
            if (name == LinkClass) type.SetValue("URL Protocol", "");
            Set(type, "DefaultIcon", null, $"{Exe},0");
            Set(type, @"shell\open\command", null, OpenCommand);
        }

        using (var client = Registry.CurrentUser.CreateSubKey(Client))
        {
            client.SetValue(null, Name);
            Set(client, "DefaultIcon", null, $"{Exe},0");
            Set(client, @"shell\open\command", null, $"\"{Exe}\"");
            Set(client, "Capabilities", "ApplicationName", Name);
            Set(client, "Capabilities", "ApplicationDescription", "Navegador leve, com perfis e abas na lateral.");
            Set(client, "Capabilities", "ApplicationIcon", $"{Exe},0");
            foreach (var scheme in new[] { "http", "https" }) Set(client, @"Capabilities\URLAssociations", scheme, LinkClass);
            foreach (var extension in new[] { ".htm", ".html" }) Set(client, @"Capabilities\FileAssociations", extension, FileClass);
        }
        using var apps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
        apps.SetValue(Name, Client + @"\Capabilities");
    }

    static void Set(RegistryKey parent, string path, string? name, string value)
    {
        using var key = parent.CreateSubKey(path);
        key.SetValue(name, value);
    }

    /// A tela de Aplicativos padrão, já no Brisa.
    public static void OpenWindowsSettings() =>
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + Name) { UseShellExecute = true });
}
