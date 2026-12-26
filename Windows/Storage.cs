using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Brisa;

/// Arquivos JSON em %LOCALAPPDATA%\Brisa, cifrados pelo Windows (DPAPI): só a conta da pessoa, neste PC, os abre.
static class Storage
{
    /// BRISA_DADOS aponta para outra pasta: serve para testar sem mexer nas abas e logins de verdade.
    public static readonly string Folder = Environment.GetEnvironmentVariable("BRISA_DADOS") is { Length: > 0 } custom
        ? Path.GetFullPath(custom)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Brisa");
    /// Cookies, cache e logins, guardados pelo motor.
    public static readonly string EngineFolder = Path.Combine(Folder, "WebView2");

    /// Começo de um arquivo cifrado. Sem ele, é um JSON aberto, de uma versão antiga do Brisa.
    static readonly byte[] Mark = "BRISA1"u8.ToArray();

    static byte[] Lock(string text) => [.. Mark, .. ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Mark, DataProtectionScope.CurrentUser)];

    static string Unlock(byte[] data) => Encoding.UTF8.GetString(
        data.AsSpan().StartsWith(Mark) ? ProtectedData.Unprotect(data[Mark.Length..], Mark, DataProtectionScope.CurrentUser) : data).TrimStart('\uFEFF');

    /// Cifra o que uma versão antiga deixou aberto, contando as cópias ilegíveis.
    public static void LockOldFiles()
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var file in Directory.GetFiles(Folder, "*.json*"))
        {
            try
            {
                LockFile(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                Debug.WriteLine($"Brisa: falha ao cifrar {file}: {e.Message}");
            }
        }
    }

    static void LockFile(string file)
    {
        var data = File.ReadAllBytes(file);
        if (data.AsSpan().StartsWith(Mark)) return;
        // O nome novo não termina em .json: se o Brisa fechar no meio, esta cópia já está cifrada.
        var temp = file + ".novo";
        File.WriteAllBytes(temp, Lock(Unlock(data)));
        File.Move(temp, file, overwrite: true);
    }

    public static T? Load<T>(string name) where T : class
    {
        var file = Path.Combine(Folder, name);
        if (!File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(Unlock(File.ReadAllBytes(file)));
        }
        catch (Exception e) when (e is JsonException or CryptographicException)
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
            File.WriteAllBytes(temp, Lock(JsonSerializer.Serialize(value)));
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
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

    /// Roda ao abrir, só na versão de depuração: para o app se a cifra quebrar.
    [Conditional("DEBUG")]
    public static void Check()
    {
        var locked = Lock("{\"a\":\"ação\"}");
        Debug.Assert(Unlock(locked) == "{\"a\":\"ação\"}", "Storage: vai e volta");
        Debug.Assert(locked.AsSpan().IndexOf("ação"u8) < 0, "Storage: nada legível");
        Debug.Assert(Unlock("{}"u8.ToArray()) == "{}", "Storage: arquivo antigo");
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
