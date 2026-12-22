using System.Windows.Threading;

namespace Brisa;

public class HistoryEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public int Visits { get; set; }
    public DateTime LastVisit { get; set; }
}

/// Páginas visitadas em um perfil (ou nos que dividem os mesmos logins).
class History
{
    const int Limit = 10_000;

    readonly string file;
    readonly Preferences prefs;
    readonly Dictionary<string, HistoryEntry> entries = [];
    /// Título e endereço em minúsculas, prontos para a busca a cada tecla.
    readonly Dictionary<string, string> texts = [];
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    public History(string file, Preferences prefs)
    {
        this.file = file;
        this.prefs = prefs;
        foreach (var entry in Storage.Load<List<HistoryEntry>>(file) ?? []) entries[entry.Url] = entry;
        saveTimer.Tick += (_, _) => SaveNow();
    }

    public void Record(string url, string title)
    {
        if (!url.StartsWith("http://") && !url.StartsWith("https://")) return;
        if (!entries.TryGetValue(url, out var entry)) entries[url] = entry = new HistoryEntry { Url = url };
        entry.Title = title;
        entry.Visits++;
        entry.LastVisit = DateTime.UtcNow;
        texts.Remove(url);
        Trim();
        saveTimer.Stop();
        saveTimer.Start();
    }

    /// Aplica o prazo escolhido nos Ajustes ao que já está salvo.
    public void Expire()
    {
        Trim();
        SaveNow();
    }

    void Trim()
    {
        if (prefs.HistoryDays > 0)
        {
            var oldest = DateTime.UtcNow.AddDays(-prefs.HistoryDays);
            foreach (var entry in entries.Values.Where(e => e.LastVisit < oldest).ToList()) Forget(entry);
        }
        if (entries.Count <= Limit) return;
        var excess = entries.Count - Limit + Limit / 10;
        foreach (var entry in entries.Values.OrderBy(e => e.LastVisit).Take(excess).ToList()) Forget(entry);
    }

    void Forget(HistoryEntry entry)
    {
        entries.Remove(entry.Url);
        texts.Remove(entry.Url);
    }

    public IEnumerable<HistoryEntry> Recent(int limit) => entries.Values.OrderByDescending(e => e.LastVisit).Take(limit);

    public IEnumerable<HistoryEntry> Search(string query, int limit)
    {
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var now = DateTime.UtcNow;
        return entries.Values
            .Where(e =>
            {
                if (!texts.TryGetValue(e.Url, out var text)) texts[e.Url] = text = $"{e.Title} {e.Url}".ToLowerInvariant();
                return words.All(w => text.Contains(w, StringComparison.Ordinal));
            })
            .OrderByDescending(e => e.Visits / (1 + (now - e.LastVisit).TotalDays / 7))
            .Take(limit);
    }

    public void Clear()
    {
        saveTimer.Stop();
        entries.Clear();
        texts.Clear();
        Storage.Delete(file);
    }

    public void SaveNow()
    {
        saveTimer.Stop();
        if (entries.Count > 0) Storage.Save(entries.Values.ToList(), file);
        else Storage.Delete(file);
    }
}
