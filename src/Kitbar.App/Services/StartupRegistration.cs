// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;

namespace Kitbar.App.Services;

/// <summary>Start at login through the per-user Run key (no admin needed).</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static string Command => $"\"{Environment.ProcessPath}\" --background";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(AppInfo.Name) is string s && s == Command;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(AppInfo.Name, Command);
        else key.DeleteValue(AppInfo.Name, throwOnMissingValue: false);
    }
}
