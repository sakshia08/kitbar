// SPDX-License-Identifier: GPL-3.0-or-later
namespace Kitbar.App;

/// <summary>Product identity. Renaming the app starts here (plus project/assembly names).</summary>
public static class AppInfo
{
    public const string Name = "Kitbar";
    public const string Tagline = "Your Windows toolkit, one tray icon";
    public static string Version => typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
