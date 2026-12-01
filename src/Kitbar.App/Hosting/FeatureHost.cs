// SPDX-License-Identifier: GPL-3.0-or-later
using Kitbar.App.Services;
using Kitbar.Core.Features;

namespace Kitbar.App.Hosting;

/// <summary>Starts installed features and stops removed ones. A failing feature never takes the others down.</summary>
public sealed class FeatureHost(FeatureContext ctx, IReadOnlyDictionary<string, Func<FeatureContext, IFeatureModule>> factories)
{
    private readonly Dictionary<string, IFeatureModule> _running = new();
    private readonly HashSet<string> _failed = new();

    public event Action? Changed;

    public bool CanRun(string id) => factories.ContainsKey(id);
    public bool HasFailed(string id) => _failed.Contains(id);

    /// <summary>Running modules in catalog order.</summary>
    public IReadOnlyList<IFeatureModule> Running =>
        FeatureCatalog.All.Select(f => _running.GetValueOrDefault(f.Id)).OfType<IFeatureModule>().ToList();

    public void Sync()
    {
        foreach (var (id, factory) in factories)
        {
            bool wanted = ctx.Settings.IsInstalled(id);
            if (wanted && !_running.ContainsKey(id))
            {
                try
                {
                    var module = factory(ctx);
                    module.Start();
                    _running[id] = module;
                    _failed.Remove(id);
                    Log.Info($"Started {id}");
                }
                catch (Exception ex)
                {
                    _failed.Add(id);
                    Log.Error($"Could not start {id}", ex);
                }
            }
            else if (!wanted && _running.Remove(id, out var module))
            {
                StopSafely(module);
            }
        }
        Changed?.Invoke();
    }

    public void SetInstalled(string id, bool installed)
    {
        ctx.Settings.SetInstalled(id, installed);
        ctx.Settings.Save();
        Sync();
    }

    public void StopAll()
    {
        foreach (var m in _running.Values) StopSafely(m);
        _running.Clear();
    }

    private static void StopSafely(IFeatureModule module)
    {
        try { module.Stop(); Log.Info($"Stopped {module.Id}"); }
        catch (Exception ex) { Log.Error($"Could not stop {module.Id}", ex); }
    }
}
