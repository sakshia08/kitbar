// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Apps;

public sealed class UninstallerSettings
{
    /// <summary>Last choice of the "Quiet" box (only offered when the app supports it).</summary>
    public bool PreferQuiet { get; set; }
}

/// <summary>Removes apps with their own uninstaller, then offers to remove what they left behind.</summary>
public sealed class UninstallerModule(FeatureContext ctx) : FeatureModule<UninstallerSettings>(ctx, "uninstaller"), ICommandProvider
{
    private UninstallerWindow? _window;

    protected override void OnStart() { }

    protected override void OnStop() => _window?.Close();

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem("Uninstall an app…", "Remove an app and its leftovers", _ => Open(), Id: "uninstaller.open");
    }

    public void Open()
    {
        if (_window is null)
        {
            _window = new UninstallerWindow(Settings, SaveSettings, Ctx.DataDir);
            _window.Closed += (_, _) => _window = null;
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public override FrameworkElement CreateTile() => Ui.Stack(Ui.Button("Uninstall an app…", Open, accent: true));

    public override FrameworkElement CreateSettings() => Ui.Card(Ui.Stack(
        Ui.Muted("Runs each app's own uninstaller, then lists leftover folders, dead Start-menu shortcuts and settings. " +
                 "Nothing is removed until you tick it and confirm; files go to the Recycle Bin and registry keys are backed up first."),
        Ui.Spacer(8),
        Ui.Button("Open Uninstaller…", Open, accent: true)));
}
