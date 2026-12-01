// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Lyrics;

namespace Kitbar.App.Features.Island.Extras;

/// <summary>Island gestures: scroll down on the pill to open it, up to close; swipe sideways to change tracks.</summary>
public sealed class IslandGesturesModule(FeatureContext ctx) : FeatureModule<object>(ctx, "islandGestures")
{
    protected override void OnStart() { }
    public override FrameworkElement CreateSettings() => Ui.Card(Ui.Muted("Scroll down on the island to open it, up to close it. Swipe sideways with two fingers (or tilt the wheel) to skip tracks."));
}

/// <summary>Small bars in the island that move with the music.</summary>
public sealed class IslandEqualizerModule(FeatureContext ctx) : FeatureModule<object>(ctx, "islandEqualizer")
{
    protected override void OnStart() { }
}

/// <summary>A little face in the island that smiles with music, perks up at alerts and dozes when you're away.</summary>
public sealed class IslandCompanionModule(FeatureContext ctx) : FeatureModule<object>(ctx, "islandCompanion")
{
    protected override void OnStart() { }
}

public sealed class IslandLyricsSettings
{
    /// <summary>Lyrics come from lrclib.net, a free open lyrics database; off until the user agrees.</summary>
    public bool OnlineLookup { get; set; }
    public bool ShowInPill { get; set; } = true;
}

/// <summary>Time-synced lyrics of the current song (from lrclib.net, only when allowed), shown in the island.</summary>
public sealed class IslandLyricsModule(FeatureContext ctx) : FeatureModule<IslandLyricsSettings>(ctx, "islandLyrics"), IIslandExtension
{
    private static readonly HttpClient Http = CreateClient();
    private string _songKey = "";
    private IReadOnlyList<LyricLine> _lines = [];
    private string _plain = "";
    private string _status = "";
    private CancellationTokenSource? _cts;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.Name}/{AppInfo.Version} (open-source Windows toolkit)");
        return c;
    }

    private IslandModule? Island => Ctx.Running().OfType<IslandModule>().FirstOrDefault();
    private string CacheDir => System.IO.Path.Combine(Ctx.DataDir, "lyrics");

    protected override void OnStart() { }
    protected override void OnStop() { _cts?.Cancel(); }

    /// <summary>Starts a lookup when the song changes (cheap to call often).</summary>
    private void Check(MediaState? s)
    {
        if (s is null) return;
        var key = $"{s.Artist}|{s.Title}";
        if (key == _songKey) return;
        _songKey = key;
        _lines = [];
        _plain = "";
        _cts?.Cancel();
        if (!Settings.OnlineLookup) { _status = "Turn on lyric lookup in Settings to see lyrics."; return; }
        _status = "Looking for lyrics…";
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => FetchAsync(s, key, token));
    }

    private async Task FetchAsync(MediaState s, string key, CancellationToken ct)
    {
        try
        {
            var cache = System.IO.Path.Combine(CacheDir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..16] + ".json");
            string json;
            if (File.Exists(cache)) json = await File.ReadAllTextAsync(cache, ct);
            else
            {
                var url = "https://lrclib.net/api/get?artist_name=" + Uri.EscapeDataString(s.Artist) + "&track_name=" + Uri.EscapeDataString(s.Title)
                          + (s.Album.Length > 0 ? "&album_name=" + Uri.EscapeDataString(s.Album) : "")
                          + (s.Duration > TimeSpan.Zero ? "&duration=" + (int)s.Duration.TotalSeconds : "");
                using var resp = await Http.GetAsync(url, ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) { Set(key, [], "", "No lyrics found for this song."); return; }
                resp.EnsureSuccessStatusCode();
                json = await resp.Content.ReadAsStringAsync(ct);
                Directory.CreateDirectory(CacheDir);
                await File.WriteAllTextAsync(cache, json, ct);
            }
            using var doc = JsonDocument.Parse(json);
            var synced = doc.RootElement.TryGetProperty("syncedLyrics", out var sl) && sl.ValueKind == JsonValueKind.String ? sl.GetString() ?? "" : "";
            var plain = doc.RootElement.TryGetProperty("plainLyrics", out var pl) && pl.ValueKind == JsonValueKind.String ? pl.GetString() ?? "" : "";
            Set(key, LrcParser.Parse(synced), plain, synced.Length == 0 && plain.Length == 0 ? "No lyrics found for this song." : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("Lyrics lookup failed", ex);
            Set(key, [], "", "Couldn't load lyrics (offline?).");
        }
    }

    private void Set(string key, IReadOnlyList<LyricLine> lines, string plain, string status) =>
        Ctx.Dispatcher.BeginInvoke(() =>
        {
            if (key != _songKey) return;
            _lines = lines;
            _plain = plain;
            _status = status;
            NotifyUpdated();
        });

    public string? SectionTitle => "Lyrics";
    public int SectionOrder => 10;

    public IEnumerable<IslandActivity> Activities()
    {
        var s = Island?.Media?.State;
        if (!Settings.ShowInPill || s is not { Playing: true }) yield break; // no lookups unless the pill shows lyrics
        Check(s);
        if (_lines.Count == 0) yield break;
        int i = LrcParser.IndexAt(_lines, s.CurrentPosition);
        if (i >= 0 && _lines[i].Text.Length > 0)
            yield return new IslandActivity(IslandModule.MusicKey + ".lyrics", 61, "♪", _lines[i].Text, IslandStyle.Accent, OpenSection: "Lyrics");
    }

    public FrameworkElement CreateSection()
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        string shown = "";
        void Refresh()
        {
            var st = Island?.Media?.State;
            int idx = st is null || _lines.Count == 0 ? -2 : LrcParser.IndexAt(_lines, st.CurrentPosition);
            var sig = $"{_songKey}|{idx}|{_lines.Count}|{_plain.Length}|{_status}|{st is null}";
            if (sig == shown) return; // keep the plain-lyrics scroll position and avoid churn
            shown = sig;
            panel.Children.Clear();
            var s = Island?.Media?.State;
            if (s is null) { panel.Children.Add(IslandStyle.Label("Nothing playing.", 14, color: IslandStyle.Muted)); return; }
            Check(s);
            if (_lines.Count > 0)
            {
                int i = LrcParser.IndexAt(_lines, s.CurrentPosition);
                for (int k = Math.Max(0, i - 2); k <= Math.Min(_lines.Count - 1, Math.Max(i, 0) + 3); k++)
                {
                    var line = IslandStyle.Label(_lines[k].Text.Length == 0 ? "♪" : _lines[k].Text, k == i ? 18 : 14, k == i, k == i ? IslandStyle.Text : IslandStyle.Muted);
                    line.TextWrapping = TextWrapping.Wrap;
                    line.Margin = new Thickness(0, 2, 0, 2);
                    panel.Children.Add(line);
                }
            }
            else if (_plain.Length > 0)
            {
                var text = IslandStyle.Label(_plain, 13);
                text.TextWrapping = TextWrapping.Wrap;
                panel.Children.Add(new ScrollViewer { Content = text, MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            }
            else panel.Children.Add(IslandStyle.Label(_status, 13, color: IslandStyle.Muted));
        }
        timer.Tick += (_, _) => Refresh();
        panel.Loaded += (_, _) => { Refresh(); timer.Start(); };
        panel.Unloaded += (_, _) => timer.Stop();
        return Bind(panel, Refresh);
    }

    public override FrameworkElement CreateSettings() => Ui.Card(Ui.Stack(
        Ui.Toggle("Look up lyrics online", Settings.OnlineLookup, v => { Settings.OnlineLookup = v; SaveSettings(); _songKey = ""; }),
        Ui.Muted("When on, the song's title, artist, album and length are sent to lrclib.net (a free, open lyrics database) to find lyrics. Results are cached on this PC. Nothing else is sent."),
        Ui.Toggle("Show the current line in the island pill", Settings.ShowInPill, v => { Settings.ShowInPill = v; SaveSettings(); })));
}
