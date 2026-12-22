using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Brisa;

/// Arquivos JSON em %LOCALAPPDATA%\Brisa.
static class Storage
{
    /// BRISA_DADOS aponta para outra pasta: serve para testar sem mexer nas abas e logins de verdade.
    public static readonly string Folder = Environment.GetEnvironmentVariable("BRISA_DADOS") is { Length: > 0 } custom
        ? Path.GetFullPath(custom)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Brisa");
    /// Cookies, cache e logins, guardados pelo motor.
    public static readonly string EngineFolder = Path.Combine(Folder, "WebView2");

    public static T? Load<T>(string name) where T : class
    {
        var file = Path.Combine(Folder, name);
        if (!File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(file));
        }
        catch (JsonException)
        {
            // Não sobrescreve um arquivo que não deu para ler: guarda ao lado.
            File.Move(file, file + ".ilegivel", overwrite: true);
            return null;
        }
    }

    public static void Save<T>(T value, string name)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var file = Path.Combine(Folder, name);
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value));
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Brisa: falha ao salvar {name}: {e.Message}");
        }
    }

    /// Apaga o arquivo e a cópia ilegível que `Load` possa ter guardado dele.
    public static void Delete(string name)
    {
        try
        {
            File.Delete(Path.Combine(Folder, name));
            File.Delete(Path.Combine(Folder, name + ".ilegivel"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Brisa: falha ao apagar {name}: {e.Message}");
        }
    }
}

/// Perfis e abas, em JSON em %LOCALAPPDATA%\Brisa.
public class Session
{
    const string FileName = "sessao.json";

    public List<Space> Spaces { get; set; } = [];
    public int Current { get; set; }

    public static Session Load() => Storage.Load<Session>(FileName) ?? new();

    /// O perfil anônimo nunca vai para o disco.
    public void Save()
    {
        var regular = Spaces.FindAll(s => !s.IsPrivate);
        var current = Spaces.ElementAtOrDefault(Current);
        Storage.Save(new Session
        {
            Spaces = regular,
            Current = current is null ? 0 : Math.Max(0, regular.IndexOf(current)),
        }, FileName);
    }
}
