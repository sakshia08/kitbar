// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Features;
using Kitbar.Core.Settings;

namespace Kitbar.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kitbar-tests-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public SettingsStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Demo { public int Count { get; set; } = 3; public string Name { get; set; } = "x"; }

    [Fact]
    public void Section_round_trips_through_disk()
    {
        var a = new SettingsStore(SettingsPath);
        a.Section<Demo>("demo").Count = 42;
        a.Save();

        var b = new SettingsStore(SettingsPath);
        Assert.Equal(42, b.Section<Demo>("demo").Count);
        Assert.Equal("x", b.Section<Demo>("demo").Name);
    }

    [Fact]
    public void Missing_file_gives_defaults_and_default_installs()
    {
        var s = new SettingsStore(SettingsPath);
        Assert.Equal(3, s.Section<Demo>("demo").Count);
        foreach (var f in FeatureCatalog.All.Where(f => f.Available && f.InstalledByDefault))
            Assert.True(s.IsInstalled(f.Id), f.Id);
    }

    [Fact]
    public void Corrupt_file_falls_back_to_defaults_and_keeps_backup()
    {
        File.WriteAllText(SettingsPath, "{ this is not json");
        var s = new SettingsStore(SettingsPath);
        Assert.Equal(3, s.Section<Demo>("demo").Count);
        Assert.True(File.Exists(SettingsPath + ".bad"));
    }

    [Fact]
    public void Installed_set_persists()
    {
        var a = new SettingsStore(SettingsPath);
        a.SetInstalled("keepAwake", false);
        a.SetInstalled("scratchpad", true);
        a.Save();

        var b = new SettingsStore(SettingsPath);
        Assert.False(b.IsInstalled("keepAwake"));
        Assert.True(b.IsInstalled("scratchpad"));
    }

    [Fact]
    public void Export_then_import_restores_values()
    {
        var a = new SettingsStore(SettingsPath);
        a.Section<Demo>("demo").Count = 7;
        var json = a.Export();

        var b = new SettingsStore(Path.Combine(_dir, "other.json"));
        b.Import(json);
        Assert.Equal(7, b.Section<Demo>("demo").Count);
    }

    [Fact]
    public void New_default_features_install_once_but_removed_ones_stay_removed()
    {
        // A settings file from v0.1: no "seen" list, user had removed scratchpad.
        File.WriteAllText(SettingsPath, """{ "installed": ["keepAwake"], "sections": {} }""");
        var s = new SettingsStore(SettingsPath);
        Assert.True(s.IsInstalled("keepAwake"));
        Assert.False(s.IsInstalled("scratchpad"));   // existed in v0.1 and was removed: respected
        Assert.True(s.IsInstalled("commandBar"));    // new since v0.1 and on by default: added
        Assert.False(s.IsInstalled("smoothScroll")); // new but off by default

        s.SetInstalled("commandBar", false);
        s.Save();
        Assert.False(new SettingsStore(SettingsPath).IsInstalled("commandBar")); // not re-added once seen
    }

    [Fact]
    public void Portable_marker_puts_settings_next_to_exe()
    {
        File.WriteAllText(Path.Combine(_dir, "portable.txt"), "");
        Assert.Equal(Path.Combine(_dir, "data", "settings.json"), SettingsStore.DefaultPath(_dir));
    }

    [Fact]
    public void Catalog_ids_are_unique_and_removed_features_absent()
    {
        var ids = FeatureCatalog.All.Select(f => f.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        foreach (var removed in new[] { "scrollInverter", "mouseClickDebounce", "keyboardDebounce", "superKey", "fanControl" })
            Assert.DoesNotContain(removed, ids);
    }
}
