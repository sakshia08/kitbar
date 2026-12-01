// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using Kitbar.App.Hosting;
using Kitbar.App.UI;
using NAudio.CoreAudioApi;

namespace Kitbar.App.Features.Sound;

public sealed class OutputSwitcherSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+O";
    public bool SwitchCommunications { get; set; } = true;
    /// <summary>Device ids skipped when cycling with the shortcut.</summary>
    public List<string> SkippedIds { get; set; } = [];
}

public sealed class OutputSwitcherModule(FeatureContext ctx) : FeatureModule<OutputSwitcherSettings>(ctx, "soundOutputSwitcher"), ICommandProvider
{
    protected override void OnStart() => Hotkey(Settings.Shortcut, Cycle);

    private void Cycle()
    {
        var devices = AudioDevices.List(DataFlow.Render).Where(d => !Settings.SkippedIds.Contains(d.Id)).ToList();
        if (devices.Count == 0) { Osd.Show("No audio outputs to switch to"); return; }
        var current = AudioDevices.DefaultId(DataFlow.Render);
        var next = devices[(devices.FindIndex(d => d.Id == current) + 1) % devices.Count];
        Use(next);
    }

    private void Use(AudioDevice device)
    {
        AudioDevices.SetDefault(device.Id, Settings.SwitchCommunications);
        Osd.Show("🔊 " + device.Name);
        NotifyUpdated();
    }

    public IEnumerable<CommandItem> Commands() =>
        AudioDevices.List(DataFlow.Render).Select(d => new CommandItem($"Play sound through {d.Name}", "Output switcher", _ => Use(d)));

    public override FrameworkElement CreateTile()
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        bool filling = false;
        combo.SelectionChanged += (_, _) =>
        {
            if (!filling && combo.SelectedItem is ComboBoxItem { Tag: AudioDevice d }) Run(() => Use(d));
        };
        void Fill()
        {
            filling = true;
            try
            {
                combo.Items.Clear();
                var current = AudioDevices.DefaultId(DataFlow.Render);
                foreach (var d in AudioDevices.List(DataFlow.Render))
                {
                    var item = new ComboBoxItem { Content = d.Name, Tag = d };
                    combo.Items.Add(item);
                    if (d.Id == current) combo.SelectedItem = item;
                }
            }
            catch (Exception ex) { Services.Log.Error("Listing outputs failed", ex); }
            finally { filling = false; }
        }
        combo.DropDownOpened += (_, _) => Fill();
        return Bind(Ui.Stack(combo, Ui.Muted($"{Settings.Shortcut} cycles outputs.")), Fill);
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        var list = new StackPanel();
        foreach (var d in AudioDevices.List(DataFlow.Render))
            list.Children.Add(Ui.Toggle(d.Name, !Settings.SkippedIds.Contains(d.Id), on =>
            {
                Settings.SkippedIds.Remove(d.Id);
                if (!on) Settings.SkippedIds.Add(d.Id);
                SaveSettings();
            }));
        return Ui.Stack(
            Ui.Card(Ui.Stack(
                Ui.Row("Cycle shortcut", hk),
                Ui.Toggle("Also switch the device used for calls", Settings.SwitchCommunications, v => { Settings.SwitchCommunications = v; SaveSettings(); }))),
            Ui.Card(list, "Include in the cycle"));
    }
}
