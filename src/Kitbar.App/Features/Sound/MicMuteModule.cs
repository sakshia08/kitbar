// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Sound;

public sealed class MicMuteSettings
{
    public string Shortcut { get; set; } = "Ctrl+Alt+M";
    /// <summary>While muted, also mute microphones that get plugged in or that another app unmutes.</summary>
    public bool KeepEnforcing { get; set; } = true;
}

public sealed class MicMuteModule(FeatureContext ctx) : FeatureModule<MicMuteSettings>(ctx, "micMute"), ICommandProvider
{
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _muted;

    protected override void OnStart()
    {
        _muted = SafeRead();
        UpdateBadge();
        _poll.Tick += OnPoll;
        _poll.Start();
        Track(() => { _poll.Stop(); _poll.Tick -= OnPoll; });
        Hotkey(Settings.Shortcut, Toggle);
    }

    protected override void OnStop() => Ctx.Tray.SetBadge(Id, false, default, "");

    private static bool SafeRead()
    {
        try { return AudioDevices.AllMicrophonesMuted(); }
        catch (Exception ex) { Log.Error("Reading microphone state failed", ex); return false; }
    }

    private void OnPoll(object? s, EventArgs e)
    {
        if (_muted && Settings.KeepEnforcing)
        {
            try
            {
                if (AudioDevices.SetMicrophonesMuted(true) > 0) Log.Info("Re-muted a microphone");
            }
            catch (Exception ex) { Log.Error("Enforcing mic mute failed", ex); }
        }
        else if (!_muted && SafeRead())
        {
            _muted = true; // muted elsewhere (e.g. a headset button)
            UpdateBadge();
        }
    }

    private void Toggle() => SetMuted(!_muted);

    private void SetMuted(bool muted)
    {
        AudioDevices.SetMicrophonesMuted(muted);
        _muted = muted;
        UpdateBadge();
        Osd.Show(muted ? "🎙 Microphone muted" : "🎙 Microphone on");
    }

    private void UpdateBadge()
    {
        Ctx.Tray.SetBadge(Id, _muted, System.Drawing.Color.FromArgb(232, 17, 35), "Mic muted", priority: 10);
        NotifyUpdated();
    }

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem(_muted ? "Unmute microphone" : "Mute microphone", Settings.Shortcut, _ => Toggle(), Id: "micMute.toggle");
    }

    public override FrameworkElement CreateTile()
    {
        var toggle = new CheckBox { Content = "Mute all microphones" };
        toggle.Checked += (_, _) => { if (!_muted) Run(() => SetMuted(true)); };
        toggle.Unchecked += (_, _) => { if (_muted) Run(() => SetMuted(false)); };
        var hint = Ui.Muted($"{Settings.Shortcut} toggles it from anywhere. The tray icon shows a red dot while muted.");
        return Bind(Ui.Stack(toggle, hint), () => toggle.IsChecked = _muted);
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Stack(
            Ui.Row("Toggle shortcut", hk),
            Ui.Toggle("Keep everything muted (also mics plugged in later)", Settings.KeepEnforcing, v => { Settings.KeepEnforcing = v; SaveSettings(); })));
    }
}
