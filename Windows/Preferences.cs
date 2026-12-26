using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace Brisa;

public enum TabLayout { Sidebar, Top }

public enum Theme { System, Light, Dark }

public enum SearchEngine { Google, DuckDuckGo }

/// Escolhas da janela de Ajustes, guardadas em ajustes.json a cada mudança.
public class Preferences : INotifyPropertyChanged
{
    const string FileName = "ajustes.json";
    public const double DefaultSidebarWidth = 244, MinSidebarWidth = 200, MaxSidebarWidth = 480;

    TabLayout tabLayout;
    Theme theme;
    SearchEngine searchEngine;
    bool animations = true, floatingPage = true, showsToolbar = true, tintWindow = true, pinnedGrid = true;
    bool linksInLittleWindow = true, tabsVisible = true, blockerEnabled = true;
    bool savesForms;
    int suspendMinutes = 10, historyDays = 365;
    double sidebarWidth = DefaultSidebarWidth;

    public TabLayout TabLayout { get => tabLayout; set => Set(ref tabLayout, value); }
    public Theme Theme { get => theme; set => Set(ref theme, value); }
    public SearchEngine SearchEngine { get => searchEngine; set => Set(ref searchEngine, value); }
    public bool Animations { get => animations; set => Set(ref animations, value); }
    /// Página em um cartão arredondado, com margem em volta.
    public bool FloatingPage { get => floatingPage; set => Set(ref floatingPage, value); }
    /// Barra com voltar, avançar e endereço (Ctrl+Shift+D).
    public bool ShowsToolbar { get => showsToolbar; set => Set(ref showsToolbar, value); }
    public bool TintWindow { get => tintWindow; set => Set(ref tintWindow, value); }
    /// Abas fixadas em grade de ícones; desligado, aparecem em lista.
    public bool PinnedGrid { get => pinnedGrid; set => Set(ref pinnedGrid, value); }
    /// Links clicados em outros apps abrem na janela rápida, como no Arc.
    public bool LinksInLittleWindow { get => linksInLittleWindow; set => Set(ref linksInLittleWindow, value); }
    /// Desligado é o modo foco: as abas só aparecem ao encostar o mouse na borda.
    public bool TabsVisible { get => tabsVisible; set => Set(ref tabsVisible, value); }
    public bool BlockerEnabled { get => blockerEnabled; set => Set(ref blockerEnabled, value); }
    /// Minutos até suspender uma aba em segundo plano. 0 = nunca.
    public int SuspendMinutes { get => suspendMinutes; set => Set(ref suspendMinutes, value); }
    /// Dias que uma página fica no histórico depois da última visita. 0 = sem prazo.
    public int HistoryDays { get => historyDays; set => Set(ref historyDays, value); }

    /// O motor guarda nomes, e-mails e endereços digitados em um arquivo sem criptografia: só com a pessoa pedindo.
    public bool SavesForms { get => savesForms; set => Set(ref savesForms, value); }
    /// Largura da barra lateral, que a pessoa muda arrastando a borda.
    public double SidebarWidth
    {
        get => sidebarWidth;
        set => Set(ref sidebarWidth, double.IsFinite(value) ? Math.Clamp(value, MinSidebarWidth, MaxSidebarWidth) : DefaultSidebarWidth);
    }

    /// Sites em que a pessoa desligou o bloqueador.
    public HashSet<string> BlockerAllowedHosts { get; set; } = [];
    public bool ChecksUpdates { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    /// A pessoa já foi avisada de que o Brisa.exe está na pasta Downloads.
    public bool WarnedAboutDownloads { get; set; }
    /// Esquerda, topo, largura e altura.
    public double[]? WindowBounds { get; set; }
    public bool IsMaximized { get; set; }
    public double[]? LittleBounds { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static Preferences Load()
    {
        var prefs = Storage.Load<Preferences>(FileName) ?? new();
        prefs.PropertyChanged += (_, _) => prefs.Save();
        return prefs;
    }

    public void Save() => Storage.Save(this, FileName);

    /// Desligadas aqui ou no Windows (Acessibilidade > Efeitos visuais).
    public bool Animates => Animations && SystemParameters.ClientAreaAnimation;

    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}
