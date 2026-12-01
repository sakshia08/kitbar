// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.App.Features.Clipboard;
using Kitbar.App.Features.Energy;
using Kitbar.App.Features.Keyboard;
using Kitbar.App.Features.Sound;
using Kitbar.App.Features.Tools;
using Kitbar.App.Hosting;

namespace Kitbar.App.Features;

/// <summary>Every feature that can run today. Catalog entries without a factory show as "coming soon".</summary>
public static class ModuleRegistry
{
    public static IReadOnlyDictionary<string, Func<FeatureContext, IFeatureModule>> Factories { get; } =
        new Dictionary<string, Func<FeatureContext, IFeatureModule>>
        {
            ["keepAwake"] = c => new KeepAwakeModule(c),
            ["urlCleaner"] = c => new UrlCleanerModule(c),
            ["pastePlain"] = c => new PastePlainModule(c),
            ["clipboardHistory"] = c => new ClipboardHistoryModule(c),
            ["textSnippets"] = c => new TextSnippetsModule(c),
            ["quitProtection"] = c => new QuitProtectionModule(c),
            ["micMute"] = c => new MicMuteModule(c),
            ["soundOutputSwitcher"] = c => new OutputSwitcherModule(c),
            ["quickToggles"] = c => new QuickTogglesModule(c),
            ["scratchpad"] = c => new ScratchpadModule(c),
            ["killProcess"] = c => new KillProcessModule(c),
            ["portManager"] = c => new PortManagerModule(c),
        };
}
