using System.Text.Json;

namespace ImagePrinter.Core;

/// <summary>Remembers the page settings and each image's adjustments between runs, in two small JSON files.</summary>
public sealed class Store
{
    public const int MaxAdjustments = 1000;

    public sealed record Saved(Adjustments Adj, long T);

    private readonly string _settingsFile, _adjFile;
    private readonly Dictionary<string, Saved> _adj;
    private bool _dirty;

    public Store(string folder)
    {
        _settingsFile = Path.Combine(folder, "settings.json");
        _adjFile = Path.Combine(folder, "adjustments.json");
        _adj = Read<Dictionary<string, Saved>>(_adjFile) ?? [];
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>A missing or damaged file counts as empty.</summary>
    private static T? Read<T>(string file) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    private static void Write<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(value, Json));
            File.Move(file + ".new", file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* not remembered, but the app works */ }
    }

    public PageSettings LoadSettings() => (Read<PageSettings>(_settingsFile) ?? new PageSettings()).Normalise();
    public void SaveSettings(PageSettings s) => Write(_settingsFile, s);

    public Adjustments Recall(string key) => _adj.TryGetValue(key, out var s) && s?.Adj != null ? s.Adj.Normalise() : Adjustments.Default;

    public void Remember(IEnumerable<Item> items)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var it in items)
        {
            if (it.Adj.IsDefault) _adj.Remove(it.Key);
            else _adj[it.Key] = new Saved(it.Adj, now);
        }
        _dirty = true;
    }

    /// <summary>Writes the adjustments if any changed; the oldest go when there are too many.</summary>
    public void SaveAdjustments()
    {
        if (!_dirty) return;
        _dirty = false;
        if (_adj.Count > MaxAdjustments)
            foreach (var k in _adj.OrderBy(p => p.Value?.T ?? 0).Take(_adj.Count - MaxAdjustments).Select(p => p.Key).ToList()) _adj.Remove(k);
        Write(_adjFile, _adj);
    }
}
