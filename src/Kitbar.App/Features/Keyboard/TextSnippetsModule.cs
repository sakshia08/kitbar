// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Text;
using WpfClipboard = System.Windows.Clipboard;

namespace Kitbar.App.Features.KeyboardTools;

public sealed class TextSnippetsSettings
{
    public List<Snippet> Snippets { get; set; } =
    [
        new(";date", "{date}"),
        new(";time", "{time}"),
        new(";shrug", @"¯\_(ツ)_/¯"),
    ];
}

/// <summary>Type a trigger anywhere and it is replaced by its text. Variables: {date} {time} {clipboard}.</summary>
public sealed class TextSnippetsModule(FeatureContext ctx) : FeatureModule<TextSnippetsSettings>(ctx, "textSnippets"), ICommandProvider
{
    private const string ClipToken = "\u0001clip\u0001";
    private static readonly HashSet<uint> ResetKeys =
    [
        0x0D, 0x09, 0x1B, 0x2E, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, // enter tab esc del pgup pgdn end home arrows
    ];

    private readonly SnippetEngine _engine = new(() => ClipToken, () => DateTime.Now);
    private readonly object _gate = new();
    private IntPtr _lastWindow;

    protected override void OnStart()
    {
        SetSnippets();
        Track(Ctx.Keyboard.Subscribe(OnKey));
    }

    private void SetSnippets()
    {
        var copy = Settings.Snippets.ToList();
        lock (_gate) _engine.SetSnippets(copy);
    }

    // Runs on the hook thread.
    private bool OnKey(KeyEvent e)
    {
        lock (_gate) return OnKeyLocked(e);
    }

    private bool OnKeyLocked(KeyEvent e)
    {
        if (!e.IsDown || e.IsInjected) return false;
        var fg = Native.GetForegroundWindow();
        if (fg != _lastWindow) { _engine.Reset(); _lastWindow = fg; }
        if (e.VirtualKey == 0x08) { _engine.OnBackspace(); return false; }
        if (ResetKeys.Contains(e.VirtualKey) || KeyboardText.ShortcutModifierDown) { _engine.Reset(); return false; }
        if (KeyboardText.ForegroundProcessId() == (uint)Environment.ProcessId) return false; // don't expand inside our own editor
        if (KeyboardText.ToChar(e) is not char c) return false;
        if (_engine.OnChar(c) is { } match)
            Ctx.Dispatcher.BeginInvoke(() => _ = ExpandAsync(match));
        return false;
    }

    private async Task ExpandAsync(SnippetMatch match)
    {
        await Task.Delay(15); // let the trigger's last key reach the app
        var text = match.Text;
        if (text.Contains(ClipToken))
            text = text.Replace(ClipToken, ClipboardMonitor.Retry(() => WpfClipboard.ContainsText() ? WpfClipboard.GetText() : "") ?? "");
        InputSender.Backspaces(match.Backspaces);
        InputSender.Text(text);
    }

    private void Apply()
    {
        Settings.Snippets = Settings.Snippets.Where(s => !string.IsNullOrWhiteSpace(s.Trigger)).ToList();
        SaveSettings();
        SetSnippets();
        NotifyUpdated();
    }

    public IEnumerable<CommandItem> Commands() =>
        Settings.Snippets.Select(s => new CommandItem($"Snippet {s.Trigger}", s.Expansion.Length > 80 ? s.Expansion[..80] + "…" : s.Expansion,
            target => _ = InsertAsync(target, s.Expansion), "Snippet"));

    private static async Task InsertAsync(IntPtr target, string expansion)
    {
        var text = expansion.Replace("{date}", DateTime.Now.ToString("yyyy-MM-dd")).Replace("{time}", DateTime.Now.ToString("HH:mm"));
        if (text.Contains("{clipboard}"))
            text = text.Replace("{clipboard}", ClipboardMonitor.Retry(() => WpfClipboard.ContainsText() ? WpfClipboard.GetText() : "") ?? "");
        if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
        await Task.Delay(80);
        InputSender.Text(text);
    }

    public override FrameworkElement CreateTile()
    {
        var info = Ui.Muted("");
        return Bind(Ui.Stack(info, Ui.Spacer(6),
            Ui.Button("Edit snippets", () => ((App)Application.Current).OpenSettings("module:" + Id))),
            () => info.Text = $"{Settings.Snippets.Count} snippet(s). Type a trigger like {Settings.Snippets.FirstOrDefault()?.Trigger ?? ";sig"} anywhere.");
    }

    public override FrameworkElement CreateSettings()
    {
        var rows = new StackPanel();
        void Fill()
        {
            rows.Children.Clear();
            for (int i = 0; i < Settings.Snippets.Count; i++) rows.Children.Add(Row(i, Fill));
        }
        Fill();
        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Muted("Start triggers with a symbol (like ;sig) so they never fire inside normal words. Variables: {date} {time} {clipboard}."),
                Ui.Spacer(10),
                rows,
                Ui.Spacer(6),
                Ui.Button("Add snippet", () => { Settings.Snippets.Add(new Snippet(";new", "")); SaveSettings(); Fill(); }, accent: true))));
    }

    private FrameworkElement Row(int index, Action refill)
    {
        var s = Settings.Snippets[index];
        var trigger = new TextBox { Text = s.Trigger, Width = 120, VerticalAlignment = VerticalAlignment.Top };
        var text = new TextBox { Text = s.Expansion, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 32, Margin = new Thickness(8, 0, 8, 0) };
        void Commit()
        {
            if (index >= Settings.Snippets.Count) return;
            Settings.Snippets[index] = new Snippet(trigger.Text.Trim(), text.Text);
            SaveSettings();
            SetSnippets();
            NotifyUpdated();
        }
        trigger.LostFocus += (_, _) => Commit();
        text.LostFocus += (_, _) => Commit();
        var remove = Ui.Button("Remove", () => { Settings.Snippets.RemoveAt(index); Apply(); refill(); });
        remove.VerticalAlignment = VerticalAlignment.Top;
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(trigger, Dock.Left);
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(trigger);
        row.Children.Add(remove);
        row.Children.Add(text);
        return row;
    }
}
