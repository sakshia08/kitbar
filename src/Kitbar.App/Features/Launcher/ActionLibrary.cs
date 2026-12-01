// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Kitbar.App.Features.CommandBar;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Launcher;

/// <summary>One slot of the radial menu or quick panel.</summary>
public sealed class LauncherItem
{
    /// <summary>Command (a feature action by id), App, Keys or Open (file, folder or link).</summary>
    public string Kind { get; set; } = "Command";
    public string Value { get; set; } = "";
    /// <summary>Optional custom label.</summary>
    public string Label { get; set; } = "";

    public static LauncherItem Command(string id) => new() { Kind = "Command", Value = id };
}

/// <summary>Everything the radial menu and quick panel can run.</summary>
public static class ActionLibrary
{
    public static readonly string[] Kinds = ["Command", "App", "Keys", "Open"];

    public static IEnumerable<CommandItem> BuiltIns() =>
    [
        new("Play / pause", "Media", _ => Media(0xB3), Id: "media.playpause"),
        new("Next track", "Media", _ => Media(0xB0), Id: "media.next"),
        new("Previous track", "Media", _ => Media(0xB1), Id: "media.previous"),
        new("Volume up", "Media", _ => Media(0xAF), Id: "media.volumeUp"),
        new("Volume down", "Media", _ => Media(0xAE), Id: "media.volumeDown"),
        new("Mute sound", "Media", _ => Media(0xAD), Id: "media.mute"),
        new($"{AppInfo.Name} settings", "App", _ => ((App)Application.Current).OpenSettings(), Id: "kitbar.settings"),
    ];

    private static void Media(ushort vk) => InputSender.Post(() => InputSender.Chord(vk));

    /// <summary>All actions with a stable id, from built-ins and installed features.</summary>
    public static List<CommandItem> Commands(FeatureContext ctx)
    {
        var list = BuiltIns().ToList();
        foreach (var m in ctx.Running())
        {
            if (m is not ICommandProvider p) continue;
            try { list.AddRange(p.Commands().Where(c => c.Id is not null)); }
            catch (Exception ex) { Log.Error($"Commands from {m.Id} failed", ex); }
        }
        return list.GroupBy(c => c.Id).Select(g => g.First()).ToList();
    }

    public static string LabelFor(LauncherItem item, FeatureContext ctx)
    {
        if (item.Label.Length > 0) return item.Label;
        return item.Kind switch
        {
            "Command" => Commands(ctx).FirstOrDefault(c => c.Id == item.Value)?.Title ?? "(not installed)",
            "App" => item.Value,
            "Keys" => item.Value,
            "Open" => System.IO.Path.GetFileName(item.Value.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : item.Value,
            _ => item.Value,
        };
    }

    /// <param name="target">The window that was active before the launcher opened (key presses go there).</param>
    public static void Run(LauncherItem item, FeatureContext ctx, IntPtr target)
    {
        try
        {
            switch (item.Kind)
            {
                case "Command":
                    var cmd = Commands(ctx).FirstOrDefault(c => c.Id == item.Value);
                    if (cmd is null) { Osd.Show("That action's feature isn't installed"); return; }
                    cmd.Run(target);
                    break;
                case "App":
                    var app = AppIndex.Shared.Apps.FirstOrDefault(a => a.Name.Equals(item.Value, StringComparison.OrdinalIgnoreCase));
                    if (app is null) { Osd.Show($"Couldn't find {item.Value}"); return; }
                    AppIndex.Launch(app);
                    break;
                case "Keys":
                    if (!Hotkey.TryParse(item.Value, out var hk)) return;
                    if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
                    InputSender.Post(() => { Thread.Sleep(60); InputSender.Chord(hk); });
                    break;
                case "Open":
                    Process.Start(new ProcessStartInfo(item.Value) { UseShellExecute = true });
                    break;
            }
        }
        catch (Exception ex) { Log.Error($"Launcher item {item.Kind}:{item.Value} failed", ex); Osd.Show("That didn't work: " + ex.Message); }
    }

    /// <summary>Editor for a list of launcher items (used by radial menu and quick panel settings).</summary>
    public static FrameworkElement Editor(List<LauncherItem> items, FeatureContext ctx, Action save, int maxItems)
    {
        var rows = new StackPanel();
        void Fill()
        {
            rows.Children.Clear();
            var commands = Commands(ctx).OrderBy(c => c.Title).ToList();
            for (int i = 0; i < items.Count; i++)
            {
                int index = i;
                var item = items[i];
                var kind = Ui.Combo(Kinds, item.Kind, k => k == "Open" ? "Open file/link" : k, k => { item.Kind = k; item.Value = ""; save(); Fill(); });
                kind.MinWidth = 120;
                FrameworkElement value = item.Kind switch
                {
                    "Command" => Ui.Combo(commands.Select(c => c.Id!).Prepend(item.Value).Distinct(), item.Value,
                        id => commands.FirstOrDefault(c => c.Id == id)?.Title ?? (id.Length == 0 ? "Choose…" : id + " (not installed)"),
                        id => { item.Value = id; save(); }),
                    "App" => AppPicker(item, save),
                    "Keys" => KeysBox(item, save),
                    _ => PathBox(item, save),
                };
                if (value is FrameworkElement fe) fe.MinWidth = 220;
                var label = new TextBox { Text = item.Label, Width = 120, ToolTip = "Custom label (optional)" };
                label.LostFocus += (_, _) => { item.Label = label.Text.Trim(); save(); };
                var buttons = Ui.Horizontal(
                    Ui.Button("↑", () => { if (index > 0) { (items[index], items[index - 1]) = (items[index - 1], items[index]); save(); Fill(); } }),
                    Ui.Button("↓", () => { if (index < items.Count - 1) { (items[index], items[index + 1]) = (items[index + 1], items[index]); save(); Fill(); } }),
                    Ui.Button("Remove", () => { items.RemoveAt(index); save(); Fill(); }));
                var row = Ui.Horizontal(Ui.Label($"{index + 1}.  "), kind, new Border { Width = 6 }, value, new Border { Width = 6 }, label, new Border { Width = 6 }, buttons);
                row.Margin = new Thickness(0, 0, 0, 6);
                rows.Children.Add(row);
            }
        }
        Fill();
        return Ui.Stack(rows, Ui.Button("Add", () =>
        {
            if (items.Count >= maxItems) { Osd.Show($"Up to {maxItems} items"); return; }
            items.Add(new LauncherItem());
            save();
            Fill();
        }, accent: true));
    }

    private static FrameworkElement AppPicker(LauncherItem item, Action save)
    {
        var box = new ComboBox { IsEditable = true, Text = item.Value, IsTextSearchEnabled = true };
        foreach (var a in AppIndex.Shared.Apps) box.Items.Add(a.Name);
        box.LostFocus += (_, _) => { item.Value = box.Text; save(); };
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is string s) { item.Value = s; save(); } };
        return box;
    }

    private static FrameworkElement KeysBox(LauncherItem item, Action save)
    {
        var box = new HotkeyBox(item.Value, allowBareKeys: true);
        box.HotkeyChanged += s => { item.Value = s; save(); };
        return box;
    }

    private static FrameworkElement PathBox(LauncherItem item, Action save)
    {
        var box = new TextBox { Text = item.Value, MinWidth = 160, ToolTip = "A file, folder or https:// link" };
        box.LostFocus += (_, _) => { item.Value = box.Text.Trim(); save(); };
        var browse = Ui.Button("…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog();
            if (dlg.ShowDialog() == true) { box.Text = dlg.FileName; item.Value = dlg.FileName; save(); }
        });
        browse.Margin = new Thickness(4, 0, 0, 0);
        return Ui.Horizontal(box, browse);
    }
}
