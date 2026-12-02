// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Cleanup;

namespace Kitbar.Tests;

public class PathRulesTests
{
    [Theory]
    [InlineData(@"c:/Users/a/AppData/", @"C:\Users\a\AppData")]
    [InlineData(@"C:\\Program Files\\\App", @"C:\Program Files\App")]
    [InlineData(@"D:\", @"D:\")]
    public void Normalizes(string input, string expected) => Assert.Equal(expected, PathRules.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"relative\path")]
    [InlineData(@"\\server\share\x")]
    [InlineData(@"\\?\C:\x")]
    [InlineData(@"C:\a\..\Windows")]
    [InlineData(@"C:\a\.\b")]
    [InlineData(@"C:\a\*")]
    [InlineData(@"C:\a\file.txt:stream")]
    [InlineData(@"C:")]
    [InlineData(@"C:\a\b. ")]
    public void Rejects_unsafe_paths(string? input) => Assert.Null(PathRules.Normalize(input));

    [Fact]
    public void Inside_checks_use_whole_segments()
    {
        Assert.True(PathRules.IsStrictlyInside(@"C:\Users\a\AppData\Roaming\X", @"C:\Users\a\AppData\Roaming"));
        Assert.False(PathRules.IsStrictlyInside(@"C:\Users\a\AppData\Roaming", @"C:\Users\a\AppData\Roaming"));
        Assert.False(PathRules.IsSameOrInside(@"C:\Users\a\AppData\RoamingEvil\X", @"C:\Users\a\AppData\Roaming"));
        Assert.True(PathRules.IsSameOrInside(@"c:\users\A\appdata\roaming", @"C:\Users\a\AppData\Roaming\"));
        Assert.Equal(0, PathRules.Depth(@"C:\"));
        Assert.Equal(2, PathRules.Depth(@"C:\a\b"));
    }
}

public class DeletionGuardTests
{
    private const string Profile = @"C:\Users\sam";
    private const string Roaming = Profile + @"\AppData\Roaming";
    private const string Local = Profile + @"\AppData\Local";
    private const string Documents = Profile + @"\Documents";

    private static DeletionGuard Guard() => new(
        allowedRoots: [Roaming, Local, @"C:\ProgramData", @"C:\Program Files"],
        neverInside: [@"C:\Windows", Documents, Profile + @"\Desktop", Profile + @"\Downloads"],
        neverRemove: [@"C:\", @"C:\Users", Profile, Roaming, Local, Local + @"\Programs", Roaming + @"\Microsoft", @"C:\Program Files", @"C:\Program Files\Common Files", @"C:\ProgramData"]);

    [Theory]
    [InlineData(Roaming + @"\Foo")]
    [InlineData(Local + @"\Vendor\Foo")]
    [InlineData(Local + @"\Programs\Foo")]
    [InlineData(@"C:\Program Files\Foo")]
    [InlineData(Roaming + @"\Microsoft\Teams")]
    public void Allows_app_folders_inside_allowed_roots(string path) => Assert.Null(Guard().Check(path));

    [Theory]
    [InlineData(Roaming)]                         // the root itself
    [InlineData(Local + @"\Programs")]            // structural folder
    [InlineData(Roaming + @"\Microsoft")]         // shared vendor folder
    [InlineData(@"C:\Program Files\Common Files")]
    [InlineData(Profile + @"\AppData")]           // outside every allowed root (and a parent of them)
    [InlineData(Profile)]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Windows\System32\drivers")]
    [InlineData(Documents + @"\Foo")]
    [InlineData(@"D:\Foo\Bar")]
    [InlineData(Roaming + @"\..\..\Documents")]
    public void Refuses_everything_else(string path) => Assert.NotNull(Guard().Check(path));

    [Fact]
    public void Refuses_a_folder_that_contains_a_protected_folder()
    {
        var g = new DeletionGuard([@"D:\"], [@"D:\Stuff\Docs"], [], minDepth: 1);
        Assert.NotNull(g.Check(@"D:\Stuff"));
        Assert.Null(g.Check(@"D:\Other"));
    }

    [Fact]
    public void Expands_short_names_before_comparing()
    {
        string? Expand(string p) => p
            .Replace(@"C:\PROGRA~2", @"C:\Program Files (x86)", StringComparison.OrdinalIgnoreCase)
            .Replace(@"\DOCUME~1", @"\Documents", StringComparison.OrdinalIgnoreCase)
            .Replace(@"\APPDATA~1", @"\AppData", StringComparison.OrdinalIgnoreCase);
        var g = new DeletionGuard([@"C:\Program Files (x86)", Roaming], [Documents], [@"C:\Program Files (x86)"], expand: Expand);
        Assert.Null(g.Check(@"C:\PROGRA~2\Foo"));
        Assert.NotNull(g.Check(@"C:\PROGRA~2"));                                   // the root itself, via its short name
        Assert.NotNull(g.Check(Profile + @"\DOCUME~1\Foo"));                      // protected folder via its short name
        Assert.NotNull(g.Check(Profile + @"\AppData\Roaming\FOOBAR~1"));         // couldn't expand: refuse
        Assert.Equal(@"C:\Program Files (x86)", g.MatchingRoot(@"C:\PROGRA~2\Foo\bar.txt"));

        // roots given in short form are expanded too
        var g2 = new DeletionGuard([Profile + @"\APPDATA~1\Roaming"], [], [], expand: Expand);
        Assert.Null(g2.Check(Roaming + @"\Foo"));
    }

    [Fact]
    public void Refuses_short_names_without_an_expander()
    {
        Assert.NotNull(Guard().Check(@"C:\Users\sam\AppData\Roaming\MICROS~1\x"));
        Assert.True(PathRules.HasShortNameSegment(@"C:\PROGRA~1\x"));
        Assert.False(PathRules.HasShortNameSegment(@"C:\Program Files\x~y"));
    }

    [Fact]
    public void Finds_the_matching_root()
    {
        var g = new DeletionGuard([@"C:\a", @"C:\a\b"], [], [], minDepth: 1);
        Assert.Equal(@"C:\a\b", g.MatchingRoot(@"C:\a\b\c"));
        Assert.Equal(@"C:\a", g.MatchingRoot(@"C:\a\x"));
        Assert.Null(g.MatchingRoot(@"C:\a"));
        Assert.Null(g.MatchingRoot(@"D:\x"));
    }

    [Fact]
    public void Enforces_minimum_depth()
    {
        var g = new DeletionGuard([@"C:\"], [], []);
        Assert.NotNull(g.Check(@"C:\Python39"));
        Assert.Null(new DeletionGuard([@"C:\"], [], [], minDepth: 1).Check(@"C:\Python39"));
    }
}

public class LeftoverMatcherTests
{
    [Theory]
    [InlineData("GitHub Desktop", "githubdesktop")]
    [InlineData("GitHubDesktop", "githubdesktop")]
    [InlineData("Python 3.11.4 (64-bit)", "python")]
    [InlineData("7-Zip 23.01 (x64)", "7zip")]
    [InlineData("Notepad++ (64-bit x64)", "notepad")]
    [InlineData("Acme Software, Inc.", "acme")]
    [InlineData("Foo Setup v2.0.1", "foo")]
    [InlineData("Microsoft Visual Studio 2022", "microsoftvisualstudio")]
    [InlineData("Git for Windows", "git")]
    [InlineData("", "")]
    public void Builds_keys(string name, string key) => Assert.Equal(key, LeftoverMatcher.Key(name));

    [Theory]
    [InlineData("GitHubDesktop", "GitHub Desktop", "GitHub, Inc.", null)]
    [InlineData("Firefox", "Mozilla Firefox (x64 en-US)", "Mozilla", null)]
    [InlineData("Chrome", "Google Chrome", "Google LLC", null)]
    [InlineData("Python311", "Python 3.11.4 (64-bit)", "Python Software Foundation", null)]
    [InlineData("7-Zip", "7-Zip 23.01 (x64)", "Igor Pavlov", null)]
    [InlineData("Acme Editor", "Acme Editor 4.2", "Acme Software", null)]
    [InlineData("AcmeEd", "Acme Editor 4.2", "Acme Software", "AcmeEd")]
    [InlineData("Spotify", "Spotify", "Spotify AB", null)]
    public void Matches_the_apps_own_folders(string folder, string name, string publisher, string? installFolder) =>
        Assert.True(LeftoverMatcher.IsStrongMatch(folder, new AppIdentity(name, publisher, installFolder)));

    [Theory]
    [InlineData("Microsoft", "Microsoft Teams", "Microsoft Corporation")]
    [InlineData("Google", "Google Chrome", "Google LLC")]
    [InlineData("Python", "Python 3.11.4 (64-bit)", "Python Software Foundation")]   // shared by every Python version
    [InlineData("Temp", "Temp Cleaner", "Temp")]
    [InlineData("Programs", "Programs", "")]
    [InlineData("Acme", "Acme Editor", "Acme Software")]                             // vendor folder, not the app
    [InlineData("Editor", "Acme Editor", "Acme Software")]                           // product word alone is too generic
    [InlineData("Zoom", "Zoom Workplace", "Zoom Video Communications")]
    [InlineData("Code", "Visual Studio Code", "Microsoft Corporation")]
    [InlineData("Documents", "Documents", "")]
    [InlineData("Go", "Go", "")]
    [InlineData("Discord Helper", "Discord", "Discord Inc.")]
    public void Refuses_weak_or_shared_matches(string folder, string name, string publisher)
        => Assert.False(LeftoverMatcher.IsStrongMatch(folder, new AppIdentity(name, publisher)));

    [Fact]
    public void Ignores_shared_install_folder_names()
    {
        var app = new AppIdentity("Foo Viewer", "Foo Corp", "Microsoft");
        Assert.False(LeftoverMatcher.IsStrongMatch("Microsoft", app));
        var app2 = new AppIdentity("Foo Viewer", "Foo Corp", "Common Files");
        Assert.False(LeftoverMatcher.IsStrongMatch("Common Files", app2));
    }

    [Fact]
    public void Finds_vendor_folders_to_look_inside()
    {
        Assert.True(LeftoverMatcher.IsVendorFolder("Google", new AppIdentity("Google Chrome", "Google LLC")));
        Assert.True(LeftoverMatcher.IsVendorFolder("Mozilla", new AppIdentity("Mozilla Firefox", "Mozilla")));
        Assert.True(LeftoverMatcher.IsVendorFolder("Microsoft", new AppIdentity("Teams", "Microsoft Corporation")));
        Assert.False(LeftoverMatcher.IsVendorFolder("Google", new AppIdentity("Spotify", "Spotify AB")));
        Assert.False(LeftoverMatcher.IsVendorFolder("Temp", new AppIdentity("Foo", "Temp")));
    }

    [Fact]
    public void Offers_a_whole_vendor_folder_only_when_everything_in_it_belongs_to_the_app()
    {
        var app = new AppIdentity("Acme Editor", "Acme Software");
        Assert.True(LeftoverMatcher.CanOfferWholeVendorFolder("Acme", app, ["Acme Editor"], []));
        Assert.True(LeftoverMatcher.CanOfferWholeVendorFolder("Acme", app, ["Acme Editor"], ["desktop.ini"]));
        Assert.False(LeftoverMatcher.CanOfferWholeVendorFolder("Acme", app, [], []));                       // nothing that proves it's the app's
        Assert.False(LeftoverMatcher.CanOfferWholeVendorFolder("Acme", app, ["Acme Editor", "Acme Player"], []));
        Assert.False(LeftoverMatcher.CanOfferWholeVendorFolder("Google", new AppIdentity("Google Chrome", "Google LLC"), ["Chrome"], []));
        Assert.False(LeftoverMatcher.CanOfferWholeVendorFolder("JetBrains", new AppIdentity("PyCharm", "JetBrains s.r.o."), ["PyCharm2024.1"], []));
    }

    [Fact]
    public void Never_offers_a_whole_vendor_folder_or_key_holding_loose_items()
    {
        var app = new AppIdentity("Acme Editor", "Acme Software");
        Assert.False(LeftoverMatcher.CanOfferWholeVendorFolder("Acme", app, ["Acme Editor"], ["license.key"]));
        Assert.False(LeftoverMatcher.CanOfferWholeVendorFolder("Acme", app, ["Acme Editor"], [""]));        // registry default value
        Assert.False(LeftoverMatcher.CanOfferWholeVendorFolder("Acme", app, ["Acme Editor"], ["PlayerVolume"]));
    }

    [Theory]
    [InlineData("Launcher", "Launcher", "")]
    [InlineData("Agent", "Agent", "Acme")]
    [InlineData("Sync", "Sync", "")]
    [InlineData("Main", "Main", "")]
    [InlineData("Home", "Home", "")]
    public void Generic_app_names_never_match(string folder, string name, string publisher) =>
        Assert.False(LeftoverMatcher.IsStrongMatch(folder, new AppIdentity(name, publisher)));

    [Theory]
    [InlineData("Program")]
    [InlineData("Main")]
    [InlineData("Current")]
    [InlineData("Home")]
    public void Generic_install_folder_names_never_match(string installFolder) =>
        Assert.False(LeftoverMatcher.IsStrongMatch(installFolder, new AppIdentity("Acme Editor", "Acme Software", installFolder), underVendorFolder: true));

    [Fact]
    public void Short_install_folder_names_only_match_inside_the_vendor_folder()
    {
        var app = new AppIdentity("Acme Editor", "Acme Software", "AcmeE");
        Assert.False(LeftoverMatcher.IsStrongMatch("AcmeE", app));
        Assert.True(LeftoverMatcher.IsStrongMatch("AcmeE", app, underVendorFolder: true));
    }

    [Fact]
    public void Folders_shared_with_another_installed_version_belong_to_it()
    {
        Assert.True(LeftoverMatcher.BelongsToAnother("Blender", [new AppIdentity("Blender 3.6", "Blender Foundation")]));
        Assert.True(LeftoverMatcher.BelongsToAnother("Notepad++", [new AppIdentity("Notepad++ (32-bit x86)", "Notepad++ Team")]));
        Assert.True(LeftoverMatcher.BelongsToAnother("Spotify", [new AppIdentity("Spotify", "Spotify AB")]));
        Assert.False(LeftoverMatcher.BelongsToAnother("Blender", [new AppIdentity("GIMP", "The GIMP Team")]));
        Assert.False(LeftoverMatcher.BelongsToAnother("Blender", []));
    }
}

public class UninstallCommandTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\App\\uninst.exe\" /S", "C:\\Program Files\\App\\uninst.exe", "/S")]
    [InlineData("C:\\Program Files\\App\\uninst.exe /S /x", "C:\\Program Files\\App\\uninst.exe", "/S /x")]
    [InlineData("C:\\Program Files\\App\\uninst.exe", "C:\\Program Files\\App\\uninst.exe", "")]
    [InlineData("C:\\Apps\\my.exeutils\\un.exe --quiet", "C:\\Apps\\my.exeutils\\un.exe", "--quiet")]
    [InlineData("MsiExec.exe /X{11111111-2222-3333-4444-555555555555}", "MsiExec.exe", "/X{11111111-2222-3333-4444-555555555555}")]
    [InlineData("rundll32.exe dfshim.dll,ShArpMaintain app.application", "rundll32.exe", "dfshim.dll,ShArpMaintain app.application")]
    [InlineData("", "", "")]
    public void Splits_command_lines(string cmd, string file, string args) => Assert.Equal((file, args), UninstallCommand.Split(cmd));

    [Fact]
    public void Finds_msi_product_codes_and_always_removes()
    {
        const string code = "{11111111-2222-3333-4444-55555555AAAA}";
        Assert.Equal(code, UninstallCommand.MsiProductCode("MsiExec.exe /I{11111111-2222-3333-4444-55555555aaaa}", null, false));
        Assert.Equal(code, UninstallCommand.MsiProductCode("\"C:\\Windows\\System32\\msiexec.exe\" /x " + code, null, false));
        Assert.Equal(code, UninstallCommand.MsiProductCode(null, code, windowsInstaller: true));
        Assert.Null(UninstallCommand.MsiProductCode(null, code, windowsInstaller: false));
        Assert.Null(UninstallCommand.MsiProductCode("\"C:\\App\\unins000.exe\" {11111111-2222-3333-4444-555555555555}", "App", false));
        Assert.Equal("/x " + code, UninstallCommand.MsiArguments(code, quiet: false));
        Assert.StartsWith("/x " + code, UninstallCommand.MsiArguments(code, quiet: true));
    }

    [Theory]
    [InlineData("20240131", 2024, 1, 31)]
    [InlineData("2023-05-02", 2023, 5, 2)]
    public void Parses_install_dates(string value, int y, int m, int d) =>
        Assert.Equal(new DateTime(y, m, d), UninstallCommand.ParseInstallDate(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("00000000")]
    public void Ignores_bad_install_dates(string? value) => Assert.Null(UninstallCommand.ParseInstallDate(value));

    [Fact]
    public void Parses_icon_locations()
    {
        Assert.Equal(("C:\\App\\app.exe", 0), UninstallCommand.ParseIconLocation("\"C:\\App\\app.exe\",0"));
        Assert.Equal(("C:\\App\\app.exe", -101), UninstallCommand.ParseIconLocation("C:\\App\\app.exe,-101"));
        Assert.Equal(("C:\\App\\app.ico", 0), UninstallCommand.ParseIconLocation("C:\\App\\app.ico"));
        Assert.Null(UninstallCommand.ParseIconLocation(" "));
    }

    [Theory]
    [InlineData(null, 0, null, null, true)]
    [InlineData("App", 1, null, null, true)]
    [InlineData("KB123", 0, "Office", null, true)]
    [InlineData("Hotfix", 0, null, "Security Update", true)]
    [InlineData("App", 0, null, null, false)]
    public void Hides_components_and_updates(string? name, int sys, string? parent, string? release, bool hidden) =>
        Assert.Equal(hidden, UninstallCommand.IsHidden(name, sys, parent, release));
}

public class CleanRulesTests
{
    [Theory]
    [InlineData("thumbcache_256.db", true)]
    [InlineData("THUMBCACHE_IDX.DB", true)]
    [InlineData("thumbcache_.db", false)]
    [InlineData("iconcache_16.db", false)]
    [InlineData("thumbcache_256.db.bak", false)]
    [InlineData("..\\thumbcache_256.db", false)]
    [InlineData(null, false)]
    public void Recognizes_thumbnail_caches(string? name, bool expected) => Assert.Equal(expected, CleanRules.IsThumbnailCache(name));

    [Fact]
    public void Safety_age()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var day = TimeSpan.FromHours(24);
        Assert.True(CleanRules.IsOldEnough(now.AddHours(-25), now, day));
        Assert.False(CleanRules.IsOldEnough(now.AddHours(-23), now, day));
        Assert.False(CleanRules.IsOldEnough(now.AddHours(5), now, day)); // clock skew: never "old"
        Assert.True(CleanRules.IsOldEnough(now, now, TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromHours(1), CleanRules.SafetyAge(0));
        Assert.Equal(TimeSpan.FromHours(24), CleanRules.SafetyAge(24));
        Assert.Equal(CleanRules.DefaultSafetyAge, CleanRules.SafetyAge(double.NaN));
    }

    [Fact]
    public void Schedule()
    {
        var now = new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(CleanRules.IsDue(CleanSchedule.Off, null, now));
        Assert.True(CleanRules.IsDue(CleanSchedule.Weekly, now.AddDays(-8), now));
        Assert.False(CleanRules.IsDue(CleanSchedule.Weekly, now.AddDays(-6), now));
        Assert.False(CleanRules.IsDue(CleanSchedule.Monthly, now.AddDays(-20), now));
        Assert.True(CleanRules.IsDue(CleanSchedule.Monthly, now.AddMonths(-1), now));
    }

    [Fact]
    public void Scheduled_runs_only_use_chosen_schedulable_categories()
    {
        var ids = CleanRules.ScheduledCategories([CleanCategories.UserTemp, CleanCategories.RecycleBin, "bogus", CleanCategories.UserTemp]);
        Assert.Equal([CleanCategories.UserTemp], ids);
        Assert.Empty(CleanRules.ScheduledCategories(null));
    }

    [Fact]
    public void Developer_caches_and_recycle_bin_are_off_by_default()
    {
        Assert.False(CleanCategories.Find(CleanCategories.Developer)!.DefaultSelected);
        Assert.False(CleanCategories.Find(CleanCategories.RecycleBin)!.DefaultSelected);
        Assert.Equal(CleanCategories.All.Count, CleanCategories.All.Select(c => c.Id).Distinct().Count());
    }
}

public class InstallFolderRulesTests
{
    private static InstallFolderFacts Facts(bool standard = true, bool name = true, bool inside = true, bool still = false,
        bool store = false, bool modified = false, int unrelated = 0, bool project = false) =>
        new(standard, name, inside, still, store, modified, unrelated, project);

    [Fact]
    public void Ticks_only_a_clean_match_in_a_standard_root() =>
        Assert.Equal(InstallFolderOffer.Ticked, InstallFolderRules.Decide(Facts()));

    [Fact]
    public void Standard_root_with_partial_evidence_is_offered_unticked()
    {
        Assert.Equal(InstallFolderOffer.Unticked, InstallFolderRules.Decide(Facts(name: false)));   // only the uninstaller was inside
        Assert.Equal(InstallFolderOffer.Unticked, InstallFolderRules.Decide(Facts(inside: false)));
        Assert.Equal(InstallFolderOffer.Unticked, InstallFolderRules.Decide(Facts(modified: true)));
        Assert.Equal(InstallFolderOffer.Unticked, InstallFolderRules.Decide(Facts(still: true)));
        Assert.Equal(InstallFolderOffer.No, InstallFolderRules.Decide(Facts(name: false, inside: false)));
    }

    [Fact]
    public void Outside_standard_roots_needs_both_and_is_never_ticked()
    {
        Assert.Equal(InstallFolderOffer.Unticked, InstallFolderRules.Decide(Facts(standard: false)));
        Assert.Equal(InstallFolderOffer.No, InstallFolderRules.Decide(Facts(standard: false, name: false)));   // e.g. C:\Users\me\Projects
        Assert.Equal(InstallFolderOffer.No, InstallFolderRules.Decide(Facts(standard: false, inside: false)));
        Assert.Equal(InstallFolderOffer.No, InstallFolderRules.Decide(Facts(standard: false, modified: true)));
    }

    [Fact]
    public void Refuses_folders_that_look_like_someones_data()
    {
        Assert.Equal(InstallFolderOffer.No, InstallFolderRules.Decide(Facts(project: true)));
        Assert.Equal(InstallFolderOffer.No, InstallFolderRules.Decide(Facts(unrelated: InstallFolderRules.MaxUnrelatedEntries + 1)));
        Assert.Equal(InstallFolderOffer.Ticked, InstallFolderRules.Decide(Facts(unrelated: InstallFolderRules.MaxUnrelatedEntries)));
        Assert.Equal(InstallFolderOffer.No, InstallFolderRules.Decide(Facts(store: true)));
    }

    [Theory]
    [InlineData("report.docx", false, true)]
    [InlineData("holiday.JPG", false, true)]
    [InlineData("main.py", false, true)]
    [InlineData("app.exe", false, false)]
    [InlineData("resources.pak", false, false)]
    [InlineData("icon.png", false, false)]
    [InlineData(".git", true, true)]
    [InlineData("Projects", true, true)]
    [InlineData("locales", true, false)]
    public void Recognizes_user_content(string name, bool dir, bool expected) =>
        Assert.Equal(expected, InstallFolderRules.IsUserContent(name, dir));

    [Theory]
    [InlineData(".git", true)]
    [InlineData("MyApp.sln", true)]
    [InlineData("package.json", true)]
    [InlineData("app.exe", false)]
    public void Recognizes_project_markers(string name, bool expected) =>
        Assert.Equal(expected, InstallFolderRules.IsProjectMarker(name));

    [Fact]
    public void Changed_after_install_uses_the_end_of_the_install_day()
    {
        var installed = new DateTime(2025, 3, 10);
        Assert.False(InstallFolderRules.ChangedAfterInstall(new DateTime(2025, 3, 10, 23, 0, 0), installed));
        Assert.True(InstallFolderRules.ChangedAfterInstall(new DateTime(2025, 3, 12), installed));
        Assert.False(InstallFolderRules.ChangedAfterInstall(new DateTime(2030, 1, 1), null));
    }
}

public class RecycleRulesTests
{
    private const long GB = 1L << 30;

    [Fact]
    public void Allows_normal_items() =>
        Assert.Null(RecycleRules.CannotRecycleReason(true, true, false, 10 * GB, 200L << 20, 60, 120));

    [Theory]
    [InlineData(false, true, false, 10L, 1L, 60, 0)]          // removable / network drive
    [InlineData(true, false, false, 10L, 1L, 60, 0)]          // bin not available
    [InlineData(true, true, true, 10L, 1L, 60, 0)]            // "Don't move files to the Recycle Bin"
    [InlineData(true, true, false, 1L, 2L, 60, 0)]            // bigger than the bin
    [InlineData(true, true, false, 0L, 0L, 60, 0)]            // unknown capacity
    [InlineData(true, true, false, 10L, 1L, 260, 0)]          // item path too long
    [InlineData(true, true, false, 10L, 1L, 60, 200)]         // something inside would be too long in the bin
    public void Leaves_items_in_place_when_they_would_be_deleted_permanently(bool fixedDrive, bool available, bool off, long capGb, long sizeGb, int len, int inner) =>
        Assert.NotNull(RecycleRules.CannotRecycleReason(fixedDrive, available, off, capGb * GB, sizeGb * GB, len, inner));
}
