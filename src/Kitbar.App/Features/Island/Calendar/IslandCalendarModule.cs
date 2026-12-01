// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Calendar;

namespace Kitbar.App.Features.Island.Calendar;

/// <summary>An iCalendar feed: a "secret iCal address" link (https:// or webcal://) or a local .ics file.</summary>
public sealed class CalendarSource
{
    public string Name { get; set; } = "Calendar";
    public string Url { get; set; } = "";
    public string Color { get; set; } = "#8B7BFF";
    public bool Enabled { get; set; } = true;
}

public sealed class IslandCalendarSettings
{
    public List<CalendarSource> Sources { get; set; } = [];
}

/// <summary>One occurrence plus the source it came from (for the colored dot).</summary>
public sealed record CalendarOccurrence(CalendarEvent Event, string SourceName, Brush Color);

/// <summary>Calendar section and "meeting soon" pill for the Dynamic Island, fed by .ics subscriptions.</summary>
public sealed class IslandCalendarModule(FeatureContext ctx)
    : FeatureModule<IslandCalendarSettings>(ctx, "islandCalendar"), IIslandExtension, ICommandProvider
{
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(15);
    private static readonly HttpClient Http = CreateHttp();

    internal static readonly (string Name, string Hex)[] Palette =
    [
        ("Purple", "#8B7BFF"), ("Blue", "#4C9BFF"), ("Green", "#3DD68C"), ("Orange", "#FFB020"),
        ("Red", "#FF4D5E"), ("Pink", "#FF6EC7"), ("Teal", "#2CD3D3"), ("Gray", "#A0A0AA"),
    ];

    private readonly ConcurrentDictionary<string, SourceStatus> _status = new(StringComparer.Ordinal);
    private readonly HashSet<string> _alerted = [];
    private DispatcherTimer? _timer;
    private CancellationTokenSource _cts = new();
    private volatile IReadOnlyList<CalendarOccurrence> _upcoming = [];
    private int _refreshing, _pending, _pendingFetch, _version;

    /// <param name="Calendar">Last good parse (from the network or the offline cache).</param>
    private sealed record SourceStatus(IcsCalendar? Calendar, DateTime? Updated, string? Error, bool FromCache);

    private string CacheDir => System.IO.Path.Combine(Ctx.DataDir, "calendar");

    /// <summary>Bumped whenever calendar data changes, so views can cache expansions.</summary>
    internal int Version => Volatile.Read(ref _version);
    internal bool IsRefreshing => Volatile.Read(ref _refreshing) == 1;
    internal bool HasSources => Settings.Sources.Any(s => s.Enabled);

    // ---- lifecycle ----

    protected override void OnStart()
    {
        _cts = new CancellationTokenSource();
        _timer = new DispatcherTimer(DispatcherPriority.Background, Ctx.Dispatcher) { Interval = RefreshEvery };
        _timer.Tick += OnTimer;
        _timer.Start();
        RefreshNow();
    }

    protected override void OnStop()
    {
        if (_timer is not null) { _timer.Stop(); _timer.Tick -= OnTimer; _timer = null; }
        _cts.Cancel();
    }

    private void OnTimer(object? sender, EventArgs e) => RefreshNow();

    // ---- data ----

    /// <summary>Re-reads every enabled source on a background task (and re-expands); never blocks the caller.</summary>
    public void RefreshNow(bool fetch = true)
    {
        if (!IsRunning) return;
        if (fetch) Volatile.Write(ref _pendingFetch, 1);
        Volatile.Write(ref _pending, 1);
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return; // the running pass picks the request up
        var token = _cts.Token;
        NotifyUpdated();
        _ = Task.Run(async () =>
        {
            try
            {
                while (Interlocked.Exchange(ref _pending, 0) == 1 && !token.IsCancellationRequested)
                {
                    bool doFetch = Interlocked.Exchange(ref _pendingFetch, 0) == 1;
                    var sources = await Ctx.Dispatcher.InvokeAsync(() => Settings.Sources.Select(Clone).ToList());
                    var enabled = sources.Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Url)).ToList();

                    // Offline cache first, so something shows right away.
                    bool loaded = false;
                    foreach (var s in enabled)
                        if (!_status.ContainsKey(Key(s)) && LoadCache(s)) loaded = true;
                    if (loaded) { Rebuild(sources); NotifyUpdated(); }

                    if (doFetch) await Task.WhenAll(enabled.Select(s => FetchSource(s, token)));
                    Rebuild(sources);
                    NotifyUpdated();
                }
            }
            catch (Exception ex) { Log.Error("Calendar refresh failed", ex); }
            finally
            {
                Volatile.Write(ref _refreshing, 0);
                NotifyUpdated();
                // A request that raced the last loop check runs now.
                if (Volatile.Read(ref _pending) == 1 && !token.IsCancellationRequested)
                    _ = Ctx.Dispatcher.BeginInvoke(() => RefreshNow(Volatile.Read(ref _pendingFetch) == 1));
            }
        });
    }

    private static CalendarSource Clone(CalendarSource s) => new() { Name = s.Name, Url = s.Url.Trim(), Color = s.Color, Enabled = s.Enabled };

    private static string Key(CalendarSource s) => s.Url.Trim();

    private async Task FetchSource(CalendarSource s, CancellationToken token)
    {
        var key = Key(s);
        _status.TryGetValue(key, out var old);
        try
        {
            var (text, local) = await Download(key, token);
            if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("That address didn't return calendar (.ics) data. Use the secret iCal / ICS link.");
            var cal = IcsCalendar.Parse(text);
            if (!await Ctx.Dispatcher.InvokeAsync(() => Settings.Sources.Any(o => Key(o) == key))) return; // removed while downloading: keep nothing
            if (!local) SaveCache(key, text);
            _status[key] = new SourceStatus(cal, DateTime.Now, null, false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Info($"Calendar '{s.Name}' could not refresh: {ex.Message}");
            _status[key] = new SourceStatus(old?.Calendar, old?.Updated, Friendly(ex), old?.FromCache ?? false);
        }
    }

    private static async Task<(string Text, bool Local)> Download(string address, CancellationToken token)
    {
        if (LocalPath(address) is { } path) return (await File.ReadAllTextAsync(path, token), true);
        var url = address;
        if (url.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[10..];
        else if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[9..];
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseContentRead, token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadAsStringAsync(token), false);
    }

    /// <summary>The file path when the address is a local file rather than a link.</summary>
    internal static string? LocalPath(string address)
    {
        var a = address.Trim().Trim('"');
        if (Uri.TryCreate(a, UriKind.Absolute, out var uri))
        {
            if (uri.IsFile) return uri.LocalPath;
            if (uri.Scheme is "http" or "https" or "webcal" or "webcals") return null;
        }
        return System.IO.Path.IsPathRooted(a) ? a : null;
    }

    private static string Friendly(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone } => "Link not found (404). It may have been reset; copy it again.",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => "Access denied. Use the secret / published iCal link.",
        HttpRequestException { StatusCode: { } code } => $"The server answered {(int)code} ({code}).",
        HttpRequestException h => $"Couldn't connect: {h.Message}",
        TaskCanceledException or TimeoutException => "Timed out after 20 seconds.",
        FileNotFoundException or DirectoryNotFoundException => "File not found.",
        _ => ex.Message,
    };

    private string CachePath(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..20].ToLowerInvariant();
        return System.IO.Path.Combine(CacheDir, hash + ".ics");
    }

    private void SaveCache(string key, string text)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            var path = CachePath(key);
            File.WriteAllText(path + ".tmp", text);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) { Log.Error("Could not cache calendar", ex); }
    }

    private bool LoadCache(CalendarSource s)
    {
        var key = Key(s);
        try
        {
            if (LocalPath(key) is { } file)
            {
                if (!File.Exists(file)) return false;
                _status[key] = new SourceStatus(IcsCalendar.Parse(File.ReadAllText(file)), File.GetLastWriteTime(file), null, true);
                return true;
            }
            var path = CachePath(key);
            if (!File.Exists(path)) return false;
            _status[key] = new SourceStatus(IcsCalendar.Parse(File.ReadAllText(path)), File.GetLastWriteTime(path), null, true);
            return true;
        }
        catch (Exception ex) { Log.Error("Could not read cached calendar", ex); return false; }
    }

    private void DeleteCache(string key)
    {
        try { var p = CachePath(key); if (File.Exists(p)) File.Delete(p); } catch { /* not important */ }
    }

    private void Rebuild(List<CalendarSource> sources)
    {
        var today = DateTime.Today;
        _upcoming = Expand(sources, today.AddDays(-1), today.AddDays(9));
        Interlocked.Increment(ref _version);
    }

    private List<CalendarOccurrence> Expand(IEnumerable<CalendarSource> sources, DateTime from, DateTime to)
    {
        var list = new List<CalendarOccurrence>();
        foreach (var s in sources)
        {
            if (!s.Enabled || !_status.TryGetValue(Key(s), out var st) || st.Calendar is null) continue;
            var brush = BrushFor(s.Color);
            foreach (var e in st.Calendar.Expand(from, to)) list.Add(new CalendarOccurrence(e, s.Name, brush));
        }
        list.Sort((a, b) =>
        {
            int c = a.Event.Start.CompareTo(b.Event.Start);
            return c != 0 ? c : b.Event.AllDay.CompareTo(a.Event.AllDay);
        });
        return list;
    }

    /// <summary>Occurrences overlapping [from, to) from all enabled sources. Call on the UI thread.</summary>
    internal IReadOnlyList<CalendarOccurrence> Range(DateTime from, DateTime to) => Expand(Settings.Sources, from, to);

    /// <summary>Occurrences that haven't ended yet and start within <paramref name="days"/> days.</summary>
    internal IReadOnlyList<CalendarOccurrence> Upcoming(int days = 7)
    {
        var now = DateTime.Now;
        var limit = DateTime.Today.AddDays(days);
        return _upcoming.Where(o => o.Event.End > now && o.Event.Start < limit).ToList();
    }

    /// <summary>A short error to show when nothing could be loaded at all.</summary>
    internal string? LoadError()
    {
        var enabled = Settings.Sources.Where(s => s.Enabled).ToList();
        if (enabled.Count == 0) return null;
        var states = enabled.Select(s => _status.TryGetValue(Key(s), out var st) ? st : null).ToList();
        if (states.Any(st => st?.Calendar is not null)) return null;
        return states.FirstOrDefault(st => st?.Error is not null)?.Error;
    }

    internal static Brush BrushFor(string? hex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && ColorConverter.ConvertFromString(hex.Trim()) is Color c)
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
        }
        catch (FormatException) { }
        return IslandStyle.Accent;
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 64L * 1024 * 1024,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Kitbar-Calendar/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/calendar, */*;q=0.5");
        return http;
    }

    // ---- island ----

    public string? SectionTitle => "Calendar";
    public int SectionOrder => 30;

    public FrameworkElement? CreateSection()
    {
        var view = new CalendarSectionView(this);
        return Bind(view, view.Render);
    }

    public IEnumerable<IslandActivity> Activities()
    {
        if (!IsRunning) return [];
        var now = DateTime.Now;
        CalendarOccurrence? best = null;
        foreach (var o in _upcoming)
        {
            if (o.Event.AllDay || !CalendarAgenda.IsRelevant(o.Event, now)) continue;
            if (best is null || (o.Event.Start - now).Duration() < (best.Event.Start - now).Duration()) best = o;
        }
        if (best is null || CalendarAgenda.PillText(best.Event, now) is not { } text) return [];

        var until = best.Event.Start - now;
        bool alert = false;
        if (until > TimeSpan.Zero && until <= TimeSpan.FromMinutes(1))
        {
            if (_alerted.Count > 500) _alerted.Clear();
            alert = _alerted.Add($"{best.Event.Uid}|{best.Event.Start:O}");
        }
        return [new IslandActivity("calendar.next", 70, "📅", text, best.Color, Alert: alert, OpenSection: "Calendar")];
    }

    // ---- commands ----

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem("Refresh calendar", "Download your iCal calendars again", _ => RefreshNow(), Id: "islandCalendar.refresh");
    }

    // ---- settings ----

    public override FrameworkElement CreateSettings()
    {
        var list = new StackPanel();
        void RenderList()
        {
            list.Children.Clear();
            if (Settings.Sources.Count == 0)
            {
                list.Children.Add(Ui.Muted("No calendars yet. Add a secret iCal link or an .ics file below."));
                return;
            }
            foreach (var s in Settings.Sources.ToList()) list.Children.Add(SourceRow(s, RenderList));
        }

        var name = new TextBox { MinWidth = 220 };
        var link = new TextBox { MinWidth = 300, ToolTip = "https://…/basic.ics, webcal://… or a local .ics file" };
        var browse = Ui.Button("Browse…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Calendar files (*.ics)|*.ics|All files|*.*", Title = "Choose a calendar file" };
            if (dlg.ShowDialog() != true) return;
            link.Text = dlg.FileName;
            if (string.IsNullOrWhiteSpace(name.Text)) name.Text = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
        });
        browse.Margin = new Thickness(6, 0, 0, 0);
        var color = Palette[Settings.Sources.Count % Palette.Length].Hex;
        var colorBox = Ui.Combo(Palette, Palette.First(p => p.Hex == color), p => p.Name, p => color = p.Hex);
        var message = Ui.Muted("");
        message.Visibility = Visibility.Collapsed;

        void Add()
        {
            var address = link.Text.Trim().Trim('"');
            string? problem = address.Length == 0 ? "Paste a link or choose a file first."
                : LocalPath(address) is { } p ? (File.Exists(p) ? null : "That file doesn't exist.")
                : Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "webcal" or "webcals" ? null
                : "That doesn't look like a link (https:// or webcal://) or a file path.";
            if (problem is null && Settings.Sources.Any(s => Key(s).Equals(address, StringComparison.OrdinalIgnoreCase)))
                problem = "That calendar is already in the list.";
            message.Text = problem ?? "";
            message.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
            if (problem is not null) return;

            var label = name.Text.Trim();
            if (label.Length == 0) label = GuessName(address);
            Settings.Sources.Add(new CalendarSource { Name = label, Url = address, Color = color, Enabled = true });
            SaveSettings();
            name.Text = link.Text = "";
            RenderList();
            RefreshNow();
        }

        var addForm = Ui.Stack(
            Ui.Row("Name", name),
            Ui.Row("iCal link or file", Ui.Horizontal(link, browse), "The secret address from Google, Outlook.com or iCloud."),
            Ui.Row("Color", colorBox),
            message,
            Ui.Wrap(Ui.Button("Add calendar", Add, accent: true)));

        var status = Ui.Muted("");
        var header = Ui.Stack(list, Ui.Spacer(4), Ui.Wrap(Ui.Button("Refresh now", () => RefreshNow())), status);
        Bind(header, () =>
        {
            RenderList();
            status.Text = IsRefreshing ? "Refreshing…" : $"Refreshes every {RefreshEvery.TotalMinutes:0} minutes. Copies are kept so the calendar works offline.";
        });

        return Ui.Stack(
            Ui.Card(header, "Calendars"),
            Ui.Card(addForm, "Add a calendar"),
            Ui.Card(Ui.Stack(
                Ui.Label("Google Calendar", bold: true),
                Ui.Muted("On calendar.google.com open Settings (gear) → pick your calendar under \"Settings for my calendars\" → \"Integrate calendar\" → copy \"Secret address in iCal format\"."),
                Ui.Spacer(6),
                Ui.Label("Outlook.com / Microsoft 365", bold: true),
                Ui.Muted("In Outlook on the web open Settings → Calendar → Shared calendars → \"Publish a calendar\", choose the calendar and \"Can view all details\", click Publish and copy the ICS link."),
                Ui.Spacer(6),
                Ui.Label("iCloud", bold: true),
                Ui.Muted("On icloud.com/calendar click the share icon next to a calendar, turn on \"Public Calendar\" and copy the webcal:// link."),
                Ui.Spacer(6),
                Ui.Muted("Anyone with a secret link can read that calendar, so keep it private. Google and Outlook can take a few hours to publish changes to the feed.")),
                "Where do I find the link?"));
    }

    private FrameworkElement SourceRow(CalendarSource s, Action rerender)
    {
        var dot = new Ellipse { Width = 10, Height = 10, Fill = BrushFor(s.Color), Margin = new Thickness(0, 6, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        var toggle = Ui.Toggle(s.Name, s.Enabled, v => { s.Enabled = v; SaveSettings(); RefreshNow(fetch: v); });
        var info = Ui.Stack(toggle, Ui.Muted(StatusText(s)), Ui.Muted(Shorten(s.Url)));
        var remove = Ui.Button("Remove", () =>
        {
            Settings.Sources.Remove(s);
            SaveSettings();
            var key = Key(s);
            if (!Settings.Sources.Any(o => Key(o) == key)) { _status.TryRemove(key, out _); DeleteCache(key); }
            rerender();
            RefreshNow(fetch: false);
        });
        remove.VerticalAlignment = VerticalAlignment.Top;

        var g = new Grid { Margin = new Thickness(0, 4, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(dot);
        Grid.SetColumn(info, 1);
        g.Children.Add(info);
        Grid.SetColumn(remove, 2);
        g.Children.Add(remove);
        return g;
    }

    private string StatusText(CalendarSource s)
    {
        if (!s.Enabled) return "Off";
        if (!_status.TryGetValue(Key(s), out var st)) return IsRefreshing ? "Loading…" : "Not loaded yet";
        var when = st.Updated is { } u ? (u.Date == DateTime.Today ? u.ToString("t") : u.ToString("g")) : null;
        if (st.Error is not null)
            return st.Calendar is null ? $"⚠ {st.Error}" : $"⚠ {st.Error} Showing the copy from {when}.";
        var count = st.Calendar?.EventCount ?? 0;
        return $"Updated {when}{(st.FromCache ? " (saved copy)" : "")} · {count} event{(count == 1 ? "" : "s")}";
    }

    private static string Shorten(string url)
    {
        var u = url.Trim();
        if (LocalPath(u) is not null) return u;
        // Don't show the secret part of the link.
        return Uri.TryCreate(u, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Host}/…" : u;
    }

    private static string GuessName(string address)
    {
        if (LocalPath(address) is { } p) return System.IO.Path.GetFileNameWithoutExtension(p);
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return "Calendar";
        var host = uri.Host.ToLowerInvariant();
        return host.Contains("google") ? "Google Calendar"
            : host.Contains("outlook") || host.Contains("office") || host.Contains("live.com") ? "Outlook"
            : host.Contains("icloud") ? "iCloud"
            : host;
    }
}
