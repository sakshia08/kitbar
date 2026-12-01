// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using Kitbar.App.Hosting;
using Kitbar.App.Services;
using Kitbar.App.UI;

namespace Kitbar.App.Features.Mouse;

/// <summary>Base for mouse features: shared "apps to leave alone" list.</summary>
public abstract class MouseFeature<TSettings>(FeatureContext ctx, string id) : FeatureModule<TSettings>(ctx, id)
    where TSettings : class, new()
{
    public const string CommonKey = "mouseCommon";

    protected MouseCommonSettings Common => Ctx.Settings.Section<MouseCommonSettings>(CommonKey);

    /// <summary>
    /// True when the window under the pointer belongs to an excluded app, or to an admin app our synthesized
    /// input can't reach (then the original event must pass through untouched). Hook-thread safe.
    /// </summary>
    protected bool ExcludedAt(int x, int y)
    {
        var hwnd = WindowInfo.RootAt(x, y);
        if (WindowInfo.IsProtectedFromUs(hwnd)) return true;
        return Common.ExcludedApps.Length > 0 && Common.IsExcluded(WindowInfo.ProcessNameOf(hwnd));
    }

    protected FrameworkElement ExclusionEditor()
    {
        var box = new TextBox { Text = Common.ExcludedApps, MinWidth = 260 };
        box.LostFocus += (_, _) => { Common.ExcludedApps = box.Text; SaveSettings(); };
        return Ui.Card(Ui.Row("Apps to leave alone", box, "Applies to all mouse features. Process names, comma separated (e.g. valorant, photoshop)"));
    }
}
