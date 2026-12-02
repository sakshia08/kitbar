// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Packages;

namespace Kitbar.Tests;

public class WingetParserTests
{
    private static string Lines(params string[] lines) => string.Join("\r\n", lines) + "\r\n";

    // Captured from winget v1.29 with stdout redirected (trimmed).
    private const string Upgrades =
        "Name                                                               Id                                 Version                 Available                 Source\r\n" +
        "---------------------------------------------------------------------------------------------------------------------------------------------------------------\r\n" +
        "Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.42.34433 Microsoft.VCRedist.2015+.x64       14.42.34433.0           14.52.37029.0             winget\r\n" +
        "OBS Studio                                                         XPFFH613W8V6LV                     32.2.2                  33.0.1                    msstore\r\n" +
        "Spotify                                                            Spotify.Spotify                    1.3.8.620.g39b276d5d7ac 1.3.11.2657.gab535a3f4acc winget\r\n" +
        "Zoom Workplace                                                     Zoom.Zoom.EXE                      7.1.9 (48550)           7.2.5 (51704)             winget\r\n" +
        "4 upgrades available.\r\n";

    [Fact]
    public void Parses_real_upgrade_output()
    {
        var p = WingetParser.ParseTable(Upgrades);
        Assert.Equal(4, p.Count);
        Assert.Equal(new WingetPackage("Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.42.34433", "Microsoft.VCRedist.2015+.x64",
            "14.42.34433.0", "14.52.37029.0", "winget"), p[0]);
        Assert.Equal("msstore", p[1].Source);
        Assert.Equal("1.3.11.2657.gab535a3f4acc", p[2].Available);
        Assert.Equal(new WingetPackage("Zoom Workplace", "Zoom.Zoom.EXE", "7.1.9 (48550)", "7.2.5 (51704)", "winget"), p[3]);
        Assert.All(p, x => Assert.False(x.ExplicitOnly));
    }

    [Fact]
    public void Ignores_spinners_progress_bars_and_ansi()
    {
        var output =
            "   - \r   \\ \r   | \r   / \r                                                                    \r" +
            "  ██████████████████████████████  1.00 MB / 2.00 MB\r  ████████████████████████████████████  2.00 MB / 2.00 MB\r\n" +
            "\x1b[2K\x1b[0GName   Id            Version Available Source\r\n" +
            "-----------------------------------------------\r\n" +
            "\x1b[32mGit\x1b[0m    Git.Git       2.47.1  2.56.1    winget\r\n" +
            "1 upgrades available.\r\n";
        var p = Assert.Single(WingetParser.ParseTable(output));
        Assert.Equal(new WingetPackage("Git", "Git.Git", "2.47.1", "2.56.1", "winget"), p);
    }

    [Fact]
    public void Spinner_on_the_header_line_itself_is_dropped()
    {
        var output = "   \\ \r   | \rName   Id      Version\r\n----------------------\r\nGit    Git.Git 2.47.1\r\n";
        Assert.Equal(new WingetPackage("Git", "Git.Git", "2.47.1", null, null), Assert.Single(WingetParser.ParseTable(output)));
    }

    [Fact]
    public void Backspace_spinners_are_applied()
    {
        var lines = WingetParser.CleanLines("-\b\\\b|\b/\bName  Id\n");
        Assert.Equal("Name  Id", lines[0]);
    }

    [Fact]
    public void Second_table_needs_explicit_targeting()
    {
        var output = Lines(
            "Name   Id            Version Available Source",
            "---------------------------------------------",
            "Git    Git.Git       2.47.1  2.56.1    winget",
            "VLC    VideoLAN.VLC  3.0.23  3.0.24    winget",
            "2 upgrades available.",
            "",
            "The following packages have an upgrade available, but require explicit targeting for upgrade:",
            "Name    Id              Version Available Source",
            "-----------------------------------------------",
            "Discord Discord.Discord 1.0.90  1.0.91    winget",
            "1 package(s) have pins that prevent upgrade. Use the 'winget pin' command to view and edit pins.");
        var p = WingetParser.ParseTable(output);
        Assert.Equal(new[] { "Git.Git", "VideoLAN.VLC", "Discord.Discord" }, p.Select(x => x.Id));
        Assert.Equal(new[] { false, false, true }, p.Select(x => x.ExplicitOnly));
        Assert.Equal("1.0.91", p[2].Available);
    }

    [Fact]
    public void Long_footer_sentence_is_not_a_row()
    {
        // The sentence is long enough to reach every column.
        var output = Lines(
            "Name Id      Version Available Source",
            "-------------------------------------",
            "Git  Git.Git 2.47.1  2.56.1    winget",
            "The following packages have an upgrade available, but require explicit targeting for upgrade:");
        Assert.Single(WingetParser.ParseTable(output));
    }

    [Fact]
    public void Truncated_values_keep_the_ellipsis()
    {
        var output = Lines(
            "Name                      Id                        Version      Available    Source",
            "-----------------------------------------------------------------------------------",
            "Microsoft Visual Studio … Microsoft.VisualStudio.2… 17.10.35013… 17.12.35527… winget");
        var p = Assert.Single(WingetParser.ParseTable(output));
        Assert.Equal("Microsoft Visual Studio …", p.Name);
        Assert.Equal("Microsoft.VisualStudio.2…", p.Id);
        Assert.True(p.IdTruncated);
        Assert.Equal("17.12.35527…", p.Available);
    }

    [Fact]
    public void Resolves_truncated_ids_from_export()
    {
        var pkgs = new[]
        {
            new WingetPackage("VS", "Microsoft.VisualStudio.2…", "17", "18", "winget"),
            new WingetPackage("Ambiguous", "Microsoft.DotNet.Runtime…", "8", "9", "winget"),
            new WingetPackage("Git", "Git.Git", "2", "3", "winget"),
        };
        var full = new[] { "Microsoft.VisualStudio.2022.Community", "Microsoft.DotNet.Runtime.8", "Microsoft.DotNet.Runtime.9", "Git.Git" };
        var r = WingetParser.ResolveTruncatedIds(pkgs, full);
        Assert.Equal("Microsoft.VisualStudio.2022.Community", r[0].Id);
        Assert.Equal("Microsoft.DotNet.Runtime…", r[1].Id); // two candidates: leave it
        Assert.Equal("Git.Git", r[2].Id);
    }

    [Fact]
    public void Wide_characters_take_two_cells()
    {
        // "微信" is 4 cells wide, so it gets 6 spaces of padding to reach the 10-cell Name column.
        var output = Lines(
            "Name      Id              Version Available Source",
            "--------------------------------------------------",
            "微信      Tencent.WeChat  3.9.1   3.9.2     winget",
            "카카오톡  Kakao.KakaoTalk 4.0     4.1       winget",
            "Café Ünï  Cafe.Uni        1.0     1.1       winget");
        var p = WingetParser.ParseTable(output);
        Assert.Equal(3, p.Count);
        Assert.Equal(new WingetPackage("微信", "Tencent.WeChat", "3.9.1", "3.9.2", "winget"), p[0]);
        Assert.Equal("카카오톡", p[1].Name);
        Assert.Equal("Kakao.KakaoTalk", p[1].Id);
        Assert.Equal("4.1", p[1].Available);
        Assert.Equal(new WingetPackage("Café Ünï", "Cafe.Uni", "1.0", "1.1", "winget"), p[2]);
    }

    [Fact]
    public void Text_running_into_the_next_column_is_not_a_row()
    {
        var output = Lines(
            "Name   Id      Version",
            "----------------------",
            "Git    Git.Git 2.47.1",
            "微信微信Tencent.WeChat 1.0");
        Assert.Equal("Git.Git", Assert.Single(WingetParser.ParseTable(output)).Id);
    }

    [Fact]
    public void Wide_name_filling_its_column()
    {
        var output = Lines(
            "Name                 Id          Version",
            "----------------------------------------",
            "腾讯会议 Tencent Mtg Tencent.TM  3.20",
            "Short                Short.App   1.0");
        var p = WingetParser.ParseTable(output);
        Assert.Equal(("腾讯会议 Tencent Mtg", "Tencent.TM", "3.20"), (p[0].Name, p[0].Id, p[0].Version));
        Assert.Equal("Short.App", p[1].Id);
    }

    [Fact]
    public void Display_width()
    {
        Assert.Equal(4, DisplayWidth.Of("abcd"));
        Assert.Equal(4, DisplayWidth.Of("微信"));
        Assert.Equal(6, DisplayWidth.Of("ｶﾞ全角")); // half-width katakana take one cell each, 全角 four
        Assert.Equal(1, DisplayWidth.Of("é"));
        Assert.Equal(2, DisplayWidth.Of("😀"));
        Assert.Equal(7, DisplayWidth.Of("Intel® "));
    }

    /// <summary>Builds a table the way winget does: each column as wide as its longest cell plus one space.</summary>
    private static string Table(string[] header, params string[][] rows)
    {
        var widths = header.Select((h, i) => rows.Select(r => r[i].Length).Append(h.Length).Max() + 1).ToArray();
        string Row(string[] cells) => string.Concat(cells.Select((c, i) => c.PadRight(widths[i]))).TrimEnd();
        return Lines([Row(header), new string('-', widths.Sum()), .. rows.Select(Row)]);
    }

    [Fact]
    public void List_output_with_empty_cells_and_odd_versions()
    {
        var output = Table(["Name", "Id", "Version", "Available", "Source"],
            ["Active Pen", "MSIX\\WacomTechnologyCorp.DellActivePen_7.7.58.0", "7.7.58.0", "", ""],
            ["Intel® Driver Assistant", "Intel.IntelDriverAndSupportAssistant", "26.2.0.7", "", "winget"],
            ["Compat Fix Database", "ARP\\Machine\\X64\\{22221111-1111-1111}.sdb", "Unknown", "", ""],
            ["WindowsAppRuntime.1.8", "Microsoft.WindowsAppRuntime.1.8", "< 1.8.12", "", "winget"],
            ["Steam App 1234", "ARP\\Machine\\X86\\Steam App 1234", "1.0", "", ""],
            ["Zoom Workplace", "Zoom.Zoom.EXE", "7.1.9 (48550)", "7.2.5", "winget"]);
        var p = WingetParser.ParseTable(output);
        Assert.Equal(6, p.Count);
        Assert.Equal(new WingetPackage("Active Pen", "MSIX\\WacomTechnologyCorp.DellActivePen_7.7.58.0", "7.7.58.0", null, null), p[0]);
        Assert.Equal(new WingetPackage("Intel® Driver Assistant", "Intel.IntelDriverAndSupportAssistant", "26.2.0.7", null, "winget"), p[1]);
        Assert.Equal("Unknown", p[2].Version);
        Assert.Equal("< 1.8.12", p[3].Version);
        Assert.Equal("ARP\\Machine\\X86\\Steam App 1234", p[4].Id);
        Assert.Equal("7.2.5", p[5].Available);
    }

    [Fact]
    public void German_headers_map_the_unknown_columns_by_position()
    {
        var output = Table(["Name", "ID", "Version", "Verfügbar", "Quelle"], ["Git", "Git.Git", "2.47.1", "2.56.1", "winget"]);
        Assert.Equal(new WingetPackage("Git", "Git.Git", "2.47.1", "2.56.1", "winget"), Assert.Single(WingetParser.ParseTable(output)));
    }

    [Fact]
    public void Search_output_has_no_available_column()
    {
        var output = Lines(
            "Name                       Id                         Version    Match        Source",
            "-------------------------------------------------------------------------------------",
            "VLC                        XPDM1ZW6815MQM             Unknown                 msstore",
            "VLC media player           VideoLAN.VLC               3.0.24     Moniker: vlc winget",
            "Jellyfin VLC Bridge        CrySer66.JellyfinVlcBridge 1.21.0     Tag: vlc     winget");
        var p = WingetParser.ParseTable(output);
        Assert.Equal(3, p.Count);
        Assert.Equal(new WingetPackage("VLC", "XPDM1ZW6815MQM", "Unknown", null, "msstore"), p[0]);
        Assert.Equal(new WingetPackage("VLC media player", "VideoLAN.VLC", "3.0.24", null, "winget"), p[1]);
        Assert.Equal("CrySer66.JellyfinVlcBridge", p[2].Id);
    }

    [Fact]
    public void Search_without_match_or_source_columns()
    {
        var output = Lines(
            "Name             Id           Version",
            "-------------------------------------",
            "VLC media player VideoLAN.VLC 3.0.24");
        Assert.Equal(new WingetPackage("VLC media player", "VideoLAN.VLC", "3.0.24", null, null), Assert.Single(WingetParser.ParseTable(output)));
    }

    [Fact]
    public void Localized_headers_fall_back_to_position()
    {
        var output = Lines(
            "名前             ID           バージョン 利用可能 ソース",
            "-------------------------------------------------------",
            "VLC media player VideoLAN.VLC 3.0.23     3.0.24   winget");
        Assert.Equal(new WingetPackage("VLC media player", "VideoLAN.VLC", "3.0.23", "3.0.24", "winget"), Assert.Single(WingetParser.ParseTable(output)));

        var search = Lines(
            "Nom              ID           Version Correspondance Source",
            "-----------------------------------------------------------",
            "VLC media player VideoLAN.VLC 3.0.24  Moniker: vlc   winget");
        Assert.Equal(new WingetPackage("VLC media player", "VideoLAN.VLC", "3.0.24", null, "winget"), Assert.Single(WingetParser.ParseTable(search)));
    }

    [Theory]
    [InlineData("No package found matching input criteria.\r\n")]
    [InlineData("No installed package found matching input criteria.\r\n")]
    [InlineData("")]
    [InlineData("   - \r   \\ \r")]
    public void Nothing_to_parse(string output) => Assert.Empty(WingetParser.ParseTable(output));

    [Fact]
    public void Parses_export_json()
    {
        const string json = """
        {
          "$schema" : "https://aka.ms/winget-packages.schema.2.0.json",
          "Sources" : [
            { "Packages" : [ { "PackageIdentifier" : "Git.Git", "Version" : "2.47.1" }, { "PackageIdentifier" : "VideoLAN.VLC" } ],
              "SourceDetails" : { "Name" : "winget", "Argument" : "https://cdn.winget.microsoft.com/cache" } },
            { "Packages" : [ { "PackageIdentifier" : "XPFFH613W8V6LV", "Version" : "32.2.2" } ],
              "SourceDetails" : { "Name" : "msstore" } }
          ]
        }
        """;
        var e = WingetParser.ParseExport(json);
        Assert.Equal(new WingetExportEntry[] { new("Git.Git", "2.47.1", "winget"), new("VideoLAN.VLC", null, "winget"), new("XPFFH613W8V6LV", "32.2.2", "msstore") }, e);
        Assert.Empty(WingetParser.ParseExport("not json"));
        Assert.Empty(WingetParser.ParseExport("{}"));
    }

    [Fact]
    public void Error_line_picks_the_useful_one()
    {
        string[] lines =
        [
            "Found VLC media player [VideoLAN.VLC] Version 3.0.24",
            "This application is licensed to you by its owner.",
            "Downloading https://get.videolan.org/vlc/3.0.24/win64/vlc-3.0.24-win64.exe",
            "  ██████████████████████████████  40.0 MB / 40.0 MB",
            "Successfully verified installer hash",
            "Starting package install...",
            "Installer failed with exit code: 1602",
            "",
        ];
        Assert.Equal("Installer failed with exit code: 1602", WingetParser.ErrorLine(lines, unchecked((int)0x8A150006)));
        Assert.Equal("No applicable update found", WingetParser.ErrorLine(["Found Git [Git.Git]", "-----"], WingetParser.UpdateNotApplicable));
        Assert.Equal("winget exited with code 0x8A15FFFF", WingetParser.ErrorLine([], unchecked((int)0x8A15FFFF)));
        Assert.Equal("Restart Windows to finish", WingetParser.Describe(WingetParser.RebootRequiredToFinish));
        Assert.Null(WingetParser.Describe(1));
    }
}
