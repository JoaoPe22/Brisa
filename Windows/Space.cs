using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace Brisa;

/// Dividir tela: a aba da esquerda e a da direita.
public record TabPair(Tab Left, Tab Right)
{
    public bool Contains(Tab tab) => Left == tab || Right == tab;
    public Tab PartnerOf(Tab tab) => Left == tab ? Right : Left;
}

/// Um perfil: conjunto de abas com cor e, se a pessoa quiser, logins próprios.
public class Space
{
    /// As mesmas cores do Brisa para Mac: turquesa, azul, violeta, rosa, coral, âmbar, verde, grafite.
    public static readonly string[] Colors =
        ["#1A8C8A", "#3373D1", "#785CC7", "#C74F82", "#D45E47", "#B87A1A", "#408C4F", "#5C6673"];
    public static readonly string[] ColorNames =
        ["Turquesa", "Azul", "Violeta", "Rosa", "Coral", "Âmbar", "Verde", "Grafite"];

    /// Ícones da fonte do Windows: pessoa, maleta, capelo, casa, livro, ferramenta, coração, carrinho,
    /// controle, avião, café, estrela e globo.
    public static readonly string[] Symbols =
    [
        "\uE77B", "\uE821", "\uE7BE", "\uE80F", "\uE82D", "\uE90F", "\uEB52", "\uE7BF",
        "\uE7FC", "\uE709", "\uEC32", "\uE735", "\uE774"
    ];
    public const string PrivateSymbol = "\uE727";

    /// Também identifica a pasta de cookies do perfil; por isso é salvo na sessão.
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Pessoal";
    public string Color { get; set; } = Colors[0];
    public string Symbol { get; set; } = Symbols[0];
    public bool HasOwnLogins { get; set; }
    public ObservableCollection<Tab> Tabs { get; set; } = [];

    /// Navegação anônima: some, com cookies e tudo, quando a última aba fecha.
    [JsonIgnore] public bool IsPrivate { get; init; }
    /// A escolhida na janela principal, só para a sessão salva: cada janela tem a sua.
    [JsonIgnore] public Tab? SelectedTab { get; set; }
    /// Abas mostradas lado a lado. Uma aba está em no máximo um par.
    [JsonIgnore] public List<TabPair> Pairs { get; } = [];

    /// Posição da aba escolhida, só para a sessão salva. Precisa vir depois de `Tabs`:
    /// o JSON é lido na ordem em que foi escrito.
    public int Selected
    {
        get => SelectedTab is null ? -1 : Tabs.IndexOf(SelectedTab);
        set => SelectedTab = Tabs.ElementAtOrDefault(value);
    }

    /// Os pares como posições das duas abas, só para a sessão salva. Também precisa vir depois de `Tabs`.
    public int[][] Splits
    {
        get => [.. Pairs.Select(p => new[] { Tabs.IndexOf(p.Left), Tabs.IndexOf(p.Right) })];
        set
        {
            Pairs.Clear();
            foreach (var pair in value ?? [])
                if (pair is [var left, var right] && left != right
                    && Tabs.ElementAtOrDefault(left) is { } a && Tabs.ElementAtOrDefault(right) is { } b
                    && PairOf(a) is null && PairOf(b) is null)
                    Pairs.Add(new(a, b));
        }
    }

    [JsonIgnore] public Color Tint => (Color)ColorConverter.ConvertFromString(Color);
    [JsonIgnore] public SolidColorBrush Brush => new(Tint);

    /// Abas de uma janela, na ordem em que aparecem: fixadas primeiro.
    internal List<Tab> OrderedTabs(BrowserStore window)
    {
        var own = Tabs.Where(t => t.Owner == window).ToList();
        return [.. own.Where(t => t.IsPinned), .. own.Where(t => !t.IsPinned)];
    }

    public TabPair? PairOf(Tab tab) => Pairs.Find(p => p.Contains(tab));

    /// Agrupa as abas da lista: um par ocupa uma linha só, no lugar da primeira das duas.
    /// Com uma fixada e outra não, cada uma fica na sua seção.
    public List<Tab[]> Rows(IReadOnlyCollection<Tab> list)
    {
        var shown = new HashSet<Tab>();
        var rows = new List<Tab[]>();
        foreach (var tab in list)
        {
            if (shown.Contains(tab)) continue;
            Tab[] row = PairOf(tab) is { } pair && list.Contains(pair.Left) && list.Contains(pair.Right)
                ? [pair.Left, pair.Right]
                : [tab];
            shown.UnionWith(row);
            rows.Add(row);
        }
        return rows;
    }
}
