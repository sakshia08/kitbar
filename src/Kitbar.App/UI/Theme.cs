// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Kitbar.App.UI;

/// <summary>Our own brushes, matched to the Windows light/dark app setting and updated when it changes.</summary>
public static class Theme
{
    public const string Background = "Kb.Background", Card = "Kb.Card", Stroke = "Kb.Stroke", Muted = "Kb.Muted",
        Accent = "Kb.Accent", Text = "Kb.Text", Hover = "Kb.Hover";

    public static bool IsDark
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
    }

    public static void Install(Application app)
    {
        Apply(app.Resources);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
                app.Dispatcher.BeginInvoke(() => Apply(app.Resources));
        };
    }

    private static void Apply(ResourceDictionary r)
    {
        bool dark = IsDark;
        r[Background] = Brush(dark ? "#202020" : "#F3F3F3");
        r[Card] = Brush(dark ? "#2B2B2B" : "#FFFFFF");
        r[Stroke] = Brush(dark ? "#3A3A3A" : "#E5E5E5");
        r[Muted] = Brush(dark ? "#A0A0A0" : "#5F5F5F");
        r[Text] = Brush(dark ? "#FFFFFF" : "#1B1B1B");
        r[Hover] = Brush(dark ? "#353535" : "#F5F5F5");
        r[Accent] = Brush("#6E5BFF");
    }

    private static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
