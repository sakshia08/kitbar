// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;
using Kitbar.Core.Startup;
using Microsoft.Win32;

namespace Kitbar.App.Features.Apps;

public sealed class StartupManagerSettings { }

/// <summary>One thing that starts when you sign in.</summary>
public sealed class StartupEntry
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required string Source { get; init; }     // shown to the user
    public required string ProgramPath { get; init; }
    public string Publisher { get; init; } = "";
    public bool Enabled { get; set; }
    public bool Missing { get; init; }
    public bool NeedsAdmin { get; init; }
    // where it lives
    internal RegistryHive Hive { get; init; }
    internal string? RunKey { get; init; }           // registry Run key path (null for startup-folder items)
    internal string? ApprovedKey { get; init; }      // StartupApproved subkey path
    internal string ValueName { get; init; } = "";   // registry value name, or the shortcut file name
    internal string? FilePath { get; init; }         // startup-folder item

    public string State => (Enabled ? "On" : "Off") + (Missing ? " · file missing" : "") + (NeedsAdmin ? " · admin" : "");
}

/// <summary>Lists apps that start at sign-in and turns them on or off the same way Task Manager does.</summary>
public sealed class StartupManagerModule(FeatureContext ctx) : FeatureModule<StartupManagerSettings>(ctx, "startupManager"), ICommandProvider
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private Window? _window;

    protected override void OnStart() { }
    protected override void OnStop() { _window?.Close(); _window = null; }

    // ---- reading

    public static List<StartupEntry> Read()
    {
        var list = new List<StartupEntry>();
        ReadRun(list, RegistryHive.CurrentUser, RunPath, "Run", "Registry (you)");
        ReadRun(list, RegistryHive.LocalMachine, RunPath, "Run", "Registry (all users)");
        ReadRun(list, RegistryHive.LocalMachine, Run32, "Run32", "Registry (all users, 32-bit)");
        ReadFolder(list, RegistryHive.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Startup folder (you)");
        ReadFolder(list, RegistryHive.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Startup folder (all users)");
        return list.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ReadRun(List<StartupEntry> list, RegistryHive hive, string path, string approvedName, string source)
    {
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = root.OpenSubKey(path);
        if (key is null) return;
        using var approved = root.OpenSubKey(Approved + approvedName);
        foreach (var name in key.GetValueNames())
        {
            if (key.GetValue(name) is not string command || command.Trim().Length == 0) continue;
            var expanded = Environment.ExpandEnvironmentVariables(command);
            var program = StartupApproval.ProgramPath(expanded, File.Exists);
            list.Add(new StartupEntry
            {
                Name = name, Command = command, Source = source, ProgramPath = program, Publisher = Publisher(program),
                Enabled = StartupApproval.IsEnabled(approved?.GetValue(name) as byte[]),
                Missing = program.Contains('\\') && !File.Exists(program),
                NeedsAdmin = hive == RegistryHive.LocalMachine,
                Hive = hive, RunKey = path, ApprovedKey = Approved + approvedName, ValueName = name,
            });
        }
    }

    private static void ReadFolder(List<StartupEntry> list, RegistryHive hive, string folder, string source)
    {
        if (!Directory.Exists(folder)) return;
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approved = root.OpenSubKey(Approved + "StartupFolder");
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fileName = System.IO.Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(file) ?? file : file;
            list.Add(new StartupEntry
            {
                Name = System.IO.Path.GetFileNameWithoutExtension(file), Command = target, Source = source, ProgramPath = target,
                Publisher = Publisher(target), Enabled = StartupApproval.IsEnabled(approved?.GetValue(fileName) as byte[]),
                Missing = !File.Exists(target) && !Directory.Exists(target), NeedsAdmin = hive == RegistryHive.LocalMachine,
                Hive = hive, ApprovedKey = Approved + "StartupFolder", ValueName = fileName, FilePath = file,
            });
        }
    }

    private static string Publisher(string program)
    {
        try { return File.Exists(program) ? FileVersionInfo.GetVersionInfo(program).CompanyName?.Trim() ?? "" : ""; }
        catch (Exception) { return ""; }
    }

    private static string? ShortcutTarget(string lnk)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return null;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(lnk);
            string target = shortcut.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch (Exception) { return null; }
    }

    // ---- changing

    /// <summary>Turns an entry on or off (Task Manager's way: the entry itself stays). Returns an error message or null.</summary>
    public static string? SetEnabled(StartupEntry e, bool enabled)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(e.Hive, RegistryView.Registry64);
            using var key = root.CreateSubKey(e.ApprovedKey!, writable: true);
            key.SetValue(e.ValueName, enabled ? StartupApproval.Enabled() : StartupApproval.Disabled(DateTime.UtcNow), RegistryValueKind.Binary);
            e.Enabled = enabled;
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return "This one is set up for all users, so changing it needs administrator rights. Task Manager → Startup apps can change it.";
        }
    }

    /// <summary>Deletes a per-user entry for good (a .reg/.lnk backup is kept). All-users entries are left to admins.</summary>
    public string? Remove(StartupEntry e)
    {
        if (e.NeedsAdmin) return "This one is set up for all users; removing it needs administrator rights.";
        try
        {
            var backups = System.IO.Path.Combine(Ctx.DataDir, "backups");
            Directory.CreateDirectory(backups);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            if (e.FilePath is { } file)
            {
                File.Copy(file, System.IO.Path.Combine(backups, $"startup-{stamp}-{System.IO.Path.GetFileName(file)}"), overwrite: true);
                File.Delete(file);
            }
            else if (e.RunKey is { } runKey)
            {
                // reg export keeps the exact value type (e.g. REG_EXPAND_SZ) for a faithful restore
                var backup = System.IO.Path.Combine(backups, $"startup-{stamp}-{Safe(e.ValueName)}.reg");
                if (!ExportKey(@"HKCU\" + runKey, backup)) return "Couldn't make a backup first, so nothing was removed.";
                using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
                key?.DeleteValue(e.ValueName, throwOnMissingValue: false);
            }
            using (var approved = Registry.CurrentUser.OpenSubKey(e.ApprovedKey!, writable: true))
                approved?.DeleteValue(e.ValueName, throwOnMissingValue: false);
            Log.Info($"Removed startup entry {e.Name} (backup in {backups})");
            return null;
        }
        catch (Exception ex) { Log.Error("Removing startup entry failed", ex); return ex.Message; }
    }

    private static bool ExportKey(string key, string file)
    {
        var psi = new ProcessStartInfo("reg.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("export");
        psi.ArgumentList.Add(key);
        psi.ArgumentList.Add(file);
        psi.ArgumentList.Add("/y");
        using var p = Process.Start(psi)!;
        _ = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(15_000)) { try { p.Kill(); } catch (Exception) { } return false; }
        return p.ExitCode == 0 && File.Exists(file) && new FileInfo(file).Length > 0;
    }
    private static string Safe(string s) => string.Concat(s.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    // ---- UI

    public void Open()
    {
        if (_window is not null) { _window.Activate(); return; }
        _window = new StartupWindow(this);
        _window.Closed += (_, _) => _window = null;
        _window.Show();
    }

    public IEnumerable<CommandItem> Commands() => [new("Startup apps", "Choose what starts when you sign in", _ => Open(), Id: "startupManager.open")];

    public override FrameworkElement CreateTile()
    {
        var info = Ui.Muted("");
        return Bind(Ui.Stack(Ui.Wrap(Ui.Button("Manage startup apps", Open, accent: true)), info), () =>
        {
            _ = Task.Run(Read).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) info.Text = $"{t.Result.Count(e => e.Enabled)} of {t.Result.Count} start when you sign in";
            }, TaskScheduler.FromCurrentSynchronizationContext());
        });
    }

    private sealed class StartupWindow : Window
    {
        private readonly StartupManagerModule _module;
        private readonly ListView _list = new() { SelectionMode = SelectionMode.Single };
        private readonly TextBlock _status = Ui.Muted("");

        public StartupWindow(StartupManagerModule module)
        {
            _module = module;
            Title = "Startup apps";
            Width = 900;
            Height = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kitbar.ico"));
            Ui.ApplyWindowBackground(this);

            var view = new GridView();
            foreach (var (header, path, width) in new[] { ("State", "State", 150.0), ("Name", "Name", 200.0), ("Publisher", "Publisher", 170.0), ("Where", "Source", 190.0), ("Command", "Command", 420.0) })
                view.Columns.Add(new GridViewColumn { Header = header, DisplayMemberBinding = new Binding(path), Width = width });
            _list.View = view;

            var buttons = Ui.Wrap(
                Ui.Button("Turn on", () => Change(true), accent: true),
                Ui.Button("Turn off", () => Change(false)),
                Ui.Button("Open file location", OpenLocation),
                Ui.Button("Remove…", Remove),
                Ui.Button("Refresh", () => _ = LoadAsync()));
            var root = new DockPanel { Margin = new Thickness(14) };
            var top = Ui.Stack(Ui.Heading("Startup apps", 18), Ui.Muted("Turning an app off keeps it installed and in the list — the same switch as Task Manager. Fewer startup apps means a faster sign-in."), Ui.Spacer(8));
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(_status, Dock.Bottom);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(_status);
            root.Children.Add(buttons);
            root.Children.Add(_list);
            Content = root;
            _ = LoadAsync();
        }

        private StartupEntry? Selected => _list.SelectedItem as StartupEntry;

        private async Task LoadAsync()
        {
            _status.Text = "Loading…";
            try
            {
                var entries = await Task.Run(Read);
                _list.ItemsSource = entries;
                _status.Text = $"{entries.Count(e => e.Enabled)} of {entries.Count} on. Scheduled tasks and Store apps' own startup switches are in Task Manager.";
            }
            catch (Exception ex) { Log.Error("Reading startup apps failed", ex); _status.Text = "Couldn't read startup apps: " + ex.Message; }
        }

        private void Change(bool on)
        {
            if (Selected is not { } e) return;
            if (SetEnabled(e, on) is { } error) { MessageBox.Show(this, error, AppInfo.Name); return; }
            _list.Items.Refresh();
            Osd.Show($"{e.Name} will {(on ? "" : "not ")}start at sign-in");
        }

        private void OpenLocation()
        {
            if (Selected is not { } e) return;
            var path = e.FilePath ?? e.ProgramPath;
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (e.RunKey is not null) MessageBox.Show(this, $"The file isn't there any more:\n{path}\n\nYou can remove this entry.", AppInfo.Name);
        }

        private void Remove()
        {
            if (Selected is not { } e) return;
            if (MessageBox.Show(this, $"Remove \"{e.Name}\" from startup for good?\n\nTurning it off is usually enough. A backup is kept in Kitbar's settings folder.",
                    AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            if (_module.Remove(e) is { } error) { MessageBox.Show(this, error, AppInfo.Name); return; }
            _ = LoadAsync();
        }
    }
}
