// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Commands;
using Kitbar.Core.Features;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.CommandBar;

public sealed class CommandBarSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+Space";
    public string SearchEngine { get; set; } = "Google";
    public bool SearchApps { get; set; } = true;
    public bool SearchWindows { get; set; } = true;
}

/// <summary>One box that finds and runs everything: apps, windows, feature actions, clipboard, snippets, math, units, emoji, web.</summary>
public sealed class CommandBarModule(FeatureContext ctx) : FeatureModule<CommandBarSettings>(ctx, "commandBar"), ICommandProvider
{
    private static readonly Dictionary<string, string> Engines = new()
    {
        ["Google"] = "https://www.google.com/search?q=",
        ["Bing"] = "https://www.bing.com/search?q=",
        ["DuckDuckGo"] = "https://duckduckgo.com/?q=",
    };

    private readonly AppIndex _apps = AppIndex.Shared;
    private CommandBarWindow? _window;

    protected override void OnStart()
    {
        if (Settings.SearchApps) _apps.Refresh();
        Hotkey(Settings.Shortcut, Open);
    }

    protected override void OnStop() { _window?.Close(); _window = null; }

    public IEnumerable<CommandItem> Commands() => [new("Open Command Bar", Settings.Shortcut, _ => Open(), Id: "commandBar.open")];

    private void Open()
    {
        var target = Native.GetForegroundWindow();
        _window ??= new CommandBarWindow(Search);
        _window.Open(target);
    }

    /// <summary>Builds the result list for a query (UI thread).</summary>
    private List<CommandItem> Search(string query)
    {
        var q = query.Trim();
        var results = new List<(CommandItem Item, int Score)>();

        // Emoji mode: ":smile"
        if (q.StartsWith(':'))
        {
            foreach (var e in EmojiCatalog.Search(q[1..], 30))
                results.Add((new CommandItem($"{e.Emoji}  {e.Name}", "Type it into the previous window", t => TypeInto(t, e.Emoji), "Emoji"), 1));
            return results.Select(r => r.Item).ToList();
        }

        if (q.Length > 0 && Calculator.TryEvaluate(q, out var value))
        {
            var text = Calculator.Format(value);
            results.Add((new CommandItem($"= {text}", "Enter copies the result", _ => Copy(text), "Calculator"), 10_000));
        }
        if (q.Length > 0 && UnitConverter.TryConvert(q, out var converted))
        {
            var answer = converted.Split('=').Last().Trim();
            results.Add((new CommandItem(converted, $"Enter copies \"{answer}\"", _ => Copy(answer), "Convert"), 9_999));
        }

        foreach (var module in Ctx.Running())
        {
            if (module is ICommandProvider source)
            {
                IEnumerable<CommandItem> items;
                try { items = source.Commands().ToList(); }
                catch (Exception ex) { Log.Error($"Commands from {module.Id} failed", ex); continue; }
                foreach (var item in items) Add(results, q, item);
            }
            var d = FeatureCatalog.Find(module.Id);
            if (d is not null)
                Add(results, q, new CommandItem($"{d.Name} settings", d.Summary, _ => ((App)Application.Current).OpenSettings("module:" + d.Id), "Settings", -20));
        }
        Add(results, q, new CommandItem($"{AppInfo.Name} settings", "Choose features and shortcuts", _ => ((App)Application.Current).OpenSettings(), "Settings"));

        if (Settings.SearchWindows)
            foreach (var w in WindowList.Read())
                Add(results, q, new CommandItem(w.Title, $"Switch to window · {w.Process}", _ => WindowList.Activate(w.Handle), "Window", 5));

        if (Settings.SearchApps && q.Length > 0)
            foreach (var app in _apps.Apps)
                Add(results, q, new CommandItem(app.Name, "Open app", _ => AppIndex.Launch(app), "App", 10));

        var ordered = results.OrderByDescending(r => r.Score).Select(r => r.Item).Take(40).ToList();
        if (q.Length > 0 && Engines.TryGetValue(Settings.SearchEngine, out var url))
            ordered.Add(new CommandItem($"Search {Settings.SearchEngine} for \"{q}\"", "Opens your default browser", _ => OpenUrl(url + Uri.EscapeDataString(q)), "Web"));
        return ordered;
    }

    private static void Add(List<(CommandItem, int)> results, string query, CommandItem item)
    {
        if (query.Length == 0)
        {
            if (item.Kind is "Action") results.Add((item, 1 + item.Boost));
            return;
        }
        int score = Math.Max(Match(query, item.Title), Match(query, item.Subtitle) / 3);
        if (score > 0) results.Add((item, score + item.Boost));
    }

    /// <summary>
    /// Fuzzy score, but for 3+ characters only "real" matches count: the text contains the query, or the query
    /// spells the starts of its words ("vsc" → Visual Studio Code). Scattered letters are noise in a launcher.
    /// </summary>
    internal static int Match(string query, string text)
    {
        int score = FuzzyMatcher.Score(query, text);
        if (score == 0 || query.Length < 3) return score;
        if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) return score;
        return Initials(text).StartsWith(query.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ? score : 0;
    }

    private static string Initials(string text) =>
        new(text.Split([' ', '-', '_', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries).Select(w => w[0]).ToArray());

    private static void Copy(string text)
    {
        ClipboardMonitor.Retry(() => WpfClipboard.SetText(text));
        Osd.Show("Copied " + (text.Length > 40 ? text[..40] + "…" : text));
    }

    private static async void TypeInto(IntPtr target, string text)
    {
        try
        {
            if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
            await Task.Delay(80);
            InputSender.Text(text);
        }
        catch (Exception ex) { Log.Error("Typing into window failed", ex); }
    }

    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    public override FrameworkElement CreateTile() => Ui.Stack(
        Ui.Wrap(Ui.Button("Open Command Bar", Open, accent: true)),
        Ui.Muted($"{Settings.Shortcut} from anywhere. Try an app name, \"2*21\", \"5 km to mi\", \":heart\"."));

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Open the Command Bar", hk),
            Ui.Row("Web search with", Ui.Combo(Engines.Keys, Settings.SearchEngine, e => e, e => { Settings.SearchEngine = e; SaveSettings(); })),
            Ui.Toggle("Search installed apps", Settings.SearchApps, v => { Settings.SearchApps = v; SaveSettings(); if (v) _apps.Refresh(); }),
            Ui.Toggle("Search open windows", Settings.SearchWindows, v => { Settings.SearchWindows = v; SaveSettings(); }),
            Ui.Muted("Also finds actions from your installed features (mute mic, keep awake, toggles…), clipboard history and snippets. Start with \":\" for emoji."),
            Ui.Button("Re-scan apps", () => _apps.Refresh())));
    }
}
