using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Wpf;

namespace Brisa;

/// Uma aba. Enquanto `View` é null ela não foi carregada e quase não ocupa memória.
public class Tab : INotifyPropertyChanged
{
    string title = "Nova aba";

    public string Title
    {
        get => title;
        set { title = value; PropertyChanged?.Invoke(this, new(nameof(Title))); }
    }

    public string? Url { get; set; }

    [JsonIgnore] public WebView2? View { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// Um perfil: conjunto de abas com cor e, se a pessoa quiser, logins próprios.
public class Space
{
    /// As mesmas cores do Brisa para Mac: turquesa, azul, violeta, rosa, coral, âmbar, verde, grafite.
    public static readonly string[] Colors =
        ["#1A8C8A", "#3373D1", "#785CC7", "#C74F82", "#D45E47", "#B87A1A", "#408C4F", "#5C6673"];

    /// Também identifica a pasta de cookies do perfil; por isso é salvo na sessão.
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Pessoal";
    public string Color { get; set; } = Colors[0];
    public bool HasOwnLogins { get; set; }
    public ObservableCollection<Tab> Tabs { get; set; } = [];
    public int Selected { get; set; } = -1;
}

/// Perfis e abas, em JSON em %LOCALAPPDATA%\Brisa.
public class Session
{
    public static readonly string Folder =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Brisa");
    /// Cookies, cache e logins, guardados pelo motor.
    public static readonly string EngineFolder = System.IO.Path.Combine(Folder, "WebView2");
    static readonly string FilePath = System.IO.Path.Combine(Folder, "sessao.json");

    public List<Space> Spaces { get; set; } = [];
    public int Current { get; set; }

    public static Session Load()
    {
        if (!File.Exists(FilePath)) return new();
        try
        {
            return JsonSerializer.Deserialize<Session>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (JsonException)
        {
            // Não sobrescreve um arquivo que não deu para ler: guarda ao lado.
            File.Move(FilePath, FilePath + ".ilegivel", overwrite: true);
            return new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Brisa: falha ao salvar a sessão: {e.Message}");
        }
    }
}
