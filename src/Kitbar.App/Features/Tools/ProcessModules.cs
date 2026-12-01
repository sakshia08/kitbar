// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kitbar.App.Hosting;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Tools;

public sealed class KillProcessSettings
{
    public string Shortcut { get; set; } = "";
}

public sealed class KillProcessModule(FeatureContext ctx) : FeatureModule<KillProcessSettings>(ctx, "killProcess"), ICommandProvider
{
    protected override void OnStart() => Hotkey(Settings.Shortcut, () => ProcessWindow.Open(ports: false));
    protected override void OnStop() => ProcessWindow.CloseIfOpen();

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem("Kill process…", "Find a running app and end it", _ => ProcessWindow.Open(ports: false), Id: "killProcess.open");
    }

    public override FrameworkElement CreateTile()
    {
        var search = new TextBox { MinWidth = 180, ToolTip = "App name, then Enter" };
        search.KeyDown += (_, e) => { if (e.Key == Key.Enter) ProcessWindow.Open(ports: false, search.Text); };
        return Ui.Stack(Ui.Horizontal(search, new Border { Width = 8 }, Ui.Button("Find", () => ProcessWindow.Open(ports: false, search.Text), accent: true)));
    }

    public override FrameworkElement CreateSettings()
    {
        var hk = new HotkeyBox(Settings.Shortcut);
        hk.HotkeyChanged += s => { Settings.Shortcut = s; SaveAndRestart(); };
        return Ui.Card(Ui.Row("Open the process list", hk, "Optional shortcut"));
    }
}

public sealed class PortManagerSettings { }

public sealed class PortManagerModule(FeatureContext ctx) : FeatureModule<PortManagerSettings>(ctx, "portManager"), ICommandProvider
{
    protected override void OnStart() { }
    protected override void OnStop() => ProcessWindow.CloseIfOpen();

    public IEnumerable<CommandItem> Commands()
    {
        yield return new CommandItem("Ports in use…", "See which app listens on which port", _ => ProcessWindow.Open(ports: true, ""), Id: "portManager.open");
    }

    public override FrameworkElement CreateTile()
    {
        var port = new TextBox { Width = 90, ToolTip = "Port number, e.g. 3000" };
        port.KeyDown += (_, e) => { if (e.Key == Key.Enter) ProcessWindow.Open(ports: true, port.Text); };
        return Ui.Stack(
            Ui.Horizontal(Ui.Label("Port  "), port, new Border { Width = 8 },
                Ui.Button("Who's using it?", () => ProcessWindow.Open(ports: true, port.Text), accent: true),
                Ui.Button("All ports", () => ProcessWindow.Open(ports: true, ""))));
    }
}
