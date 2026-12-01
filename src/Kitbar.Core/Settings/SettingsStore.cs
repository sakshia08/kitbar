// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Kitbar.Core.Features;

namespace Kitbar.Core.Settings;

/// <summary>
/// One JSON file: { "installed": [...], "sections": { "featureId": {...} } }.
/// Sections are typed lazily and cached, so callers mutate the returned object
/// and call <see cref="Save"/>.
/// </summary>
public sealed class SettingsStore
{
    public const string PortableMarker = "portable.txt";
    public static string AppFolderName { get; set; } = "Kitbar";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly Dictionary<string, object> _cache = new();
    private JsonObject _sections = new();
    private HashSet<string> _installed = new();
    private HashSet<string> _seen = new();

    /// <summary>Features that existed in 0.1, before the "seen" list was written.</summary>
    private static readonly string[] FirstReleaseFeatures =
    [
        "keepAwake", "urlCleaner", "pastePlain", "clipboardHistory", "textSnippets", "quitProtection", "micMute",
        "soundOutputSwitcher", "quickToggles", "scratchpad", "killProcess", "portManager",
    ];

    public string FilePath { get; }

    public SettingsStore(string path)
    {
        FilePath = path;
        Load();
    }

    public static string DefaultPath(string exeDir) =>
        File.Exists(Path.Combine(exeDir, PortableMarker))
            ? Path.Combine(exeDir, "data", "settings.json")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName, "settings.json");

    public string Directory => Path.GetDirectoryName(FilePath)!;

    public T Section<T>(string key) where T : class, new()
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached)) return (T)cached;
            T value;
            try { value = _sections[key]?.Deserialize<T>(Json) ?? new T(); }
            catch (JsonException) { value = new T(); }
            _cache[key] = value;
            return value;
        }
    }

    public bool IsInstalled(string id) { lock (_gate) return _installed.Contains(id); }

    public void SetInstalled(string id, bool installed)
    {
        lock (_gate) { if (installed) _installed.Add(id); else _installed.Remove(id); }
    }

    public void Save()
    {
        string text = Export();
        System.IO.Directory.CreateDirectory(Directory);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, FilePath, overwrite: true);
    }

    public string Export()
    {
        lock (_gate)
        {
            foreach (var (key, value) in _cache)
                _sections[key] = JsonSerializer.SerializeToNode(value, value.GetType(), Json);
            var root = new JsonObject
            {
                ["installed"] = new JsonArray(_installed.Order().Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
                ["seen"] = new JsonArray(_seen.Order().Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
                ["sections"] = _sections.DeepClone(),
            };
            return root.ToJsonString(Json);
        }
    }

    public void Import(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Settings must be a JSON object.");
        lock (_gate) Apply(root);
        Save();
    }

    private void Load()
    {
        if (!File.Exists(FilePath)) { lock (_gate) Apply(new JsonObject()); return; }
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? throw new JsonException("not an object");
            lock (_gate) Apply(root);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            File.Copy(FilePath, FilePath + ".bad", overwrite: true);
            lock (_gate) Apply(new JsonObject());
        }
    }

    private void Apply(JsonObject root)
    {
        _cache.Clear();
        _sections = root["sections"] as JsonObject is { } s ? (JsonObject)s.DeepClone() : new JsonObject();
        static HashSet<string> Strings(JsonNode? n) =>
            n is JsonArray a ? a.Select(x => x?.GetValue<string>()).OfType<string>().ToHashSet() : [];

        var available = FeatureCatalog.All.Where(f => f.Available).ToList();
        if (root["installed"] is JsonArray)
        {
            _installed = Strings(root["installed"]);
            _seen = root["seen"] is JsonArray ? Strings(root["seen"]) : [.. FirstReleaseFeatures, .. _installed];
        }
        else
        {
            _installed = [];
            _seen = [];
        }
        // Features added in an update arrive installed (if on by default) exactly once; removals are respected after that.
        foreach (var f in available.Where(f => !_seen.Contains(f.Id)))
        {
            if (f.InstalledByDefault) _installed.Add(f.Id);
            _seen.Add(f.Id);
        }
    }
}
