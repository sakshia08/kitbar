// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.Core.Startup;

namespace Kitbar.Tests;

public class StartupApprovalTests
{
    [Fact]
    public void Missing_value_means_enabled() => Assert.True(StartupApproval.IsEnabled(null));

    [Theory]
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, false)]
    [InlineData(new byte[] { 7, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, false)]
    [InlineData(new byte[0], true)]
    public void Reads_task_manager_flags(byte[] value, bool enabled) => Assert.Equal(enabled, StartupApproval.IsEnabled(value));

    [Fact]
    public void Disabled_value_carries_the_time()
    {
        var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var bytes = StartupApproval.Disabled(at);
        Assert.Equal(12, bytes.Length);
        Assert.False(StartupApproval.IsEnabled(bytes));
        Assert.Equal(at.ToFileTimeUtc(), BitConverter.ToInt64(bytes, 4));
    }

    [Fact]
    public void Enabled_value_round_trips() => Assert.True(StartupApproval.IsEnabled(StartupApproval.Enabled()));

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --minimized", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Tools\\tool.exe -silent", "C:\\Tools\\tool.exe")]
    [InlineData("C:\\Program Files\\No Quotes\\app.exe /background", "C:\\Program Files\\No Quotes\\app.exe")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe")]
    [InlineData("", "")]
    public void Extracts_the_program_path(string command, string expected) =>
        Assert.Equal(expected, StartupApproval.ProgramPath(command, path => path.EndsWith("app.exe", StringComparison.OrdinalIgnoreCase)));
}
