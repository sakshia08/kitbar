// SPDX-License-Identifier: GPL-3.0-or-later
using Windows.Devices.Enumeration;

namespace Kitbar.App.Features.Island.Accessories;

/// <param name="Id">Bluetooth container id (stable per physical device).</param>
/// <param name="Battery">Percent Windows last heard from the device, null when it never reports one.</param>
/// <param name="Connected">Null when unknown (a battery node without a matching paired endpoint).</param>
internal sealed record Accessory(string Id, string Name, int? Battery, bool? Connected);

/// <summary>
/// Reads Bluetooth battery levels the way the Settings app shows them: the PnP property DEVPKEY_Bluetooth_Battery
/// on the device nodes (classic devices report it on their "Hands-Free AG" node, LE devices on BTHLE\Dev_…),
/// joined by container id with the paired association endpoints for names and connection state.
/// </summary>
internal static class BluetoothBatteries
{
    public const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string ContainerKey = "System.Devices.ContainerId";
    public const string AepConnectedKey = "System.Devices.Aep.IsConnected";
    private const string AepContainerKey = "System.Devices.Aep.ContainerId";

    /// <summary>Paired Bluetooth Classic + Bluetooth LE endpoints.</summary>
    public const string PairedEndpoints =
        "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" OR System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\")"
        + " AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";

    /// <summary>BTHENUM\…, BTHLE\…, BTHLEDevice\… device nodes.</summary>
    private const string BluetoothNodes = "System.Devices.DeviceInstanceId:~<\"BTH\"";

    public static readonly string[] EndpointProperties = [AepConnectedKey, AepContainerKey];

    public static async Task<List<Accessory>> ReadAsync()
    {
        var endpointsTask = DeviceInformation.FindAllAsync(PairedEndpoints, EndpointProperties, DeviceInformationKind.AssociationEndpoint).AsTask();
        var nodesTask = DeviceInformation.FindAllAsync(BluetoothNodes, [BatteryKey, ContainerKey], DeviceInformationKind.Device).AsTask();
        var endpoints = await endpointsTask.ConfigureAwait(false);
        var nodes = await nodesTask.ConfigureAwait(false);

        // container → (battery, a node name to fall back on)
        var batteries = new Dictionary<string, (int Battery, string Name)>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes)
        {
            if (Prop(n, BatteryKey) is not { } raw || ContainerOf(n, ContainerKey) is not { } container) continue;
            int value;
            try { value = Convert.ToInt32(raw); } catch (Exception) { continue; }
            if (value is < 0 or > 100) continue;
            if (!batteries.TryGetValue(container, out var existing) || value > existing.Battery) batteries[container] = (value, n.Name);
        }

        var list = new List<Accessory>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in endpoints)
        {
            var container = ContainerOf(e, AepContainerKey) ?? e.Id;
            if (!seen.Add(container)) continue;
            bool? connected = Prop(e, AepConnectedKey) is bool b ? b : null;
            int? battery = batteries.TryGetValue(container, out var bat) ? bat.Battery : null;
            var name = string.IsNullOrWhiteSpace(e.Name) ? CleanName(bat.Name ?? "Bluetooth device") : e.Name;
            list.Add(new Accessory(container, name, battery, connected));
        }
        foreach (var (container, bat) in batteries)
            if (seen.Add(container)) list.Add(new Accessory(container, CleanName(bat.Name), bat.Battery, null));
        return list;
    }

    private static object? Prop(DeviceInformation d, string key) => d.Properties.TryGetValue(key, out var v) ? v : null;

    private static string? ContainerOf(DeviceInformation d, string key) => Prop(d, key) switch
    {
        Guid g when g != Guid.Empty => g.ToString(),
        string s when s.Length > 0 => s.Trim('{', '}'),
        _ => null,
    };

    /// <summary>"AirPods Hands-Free AG" → "AirPods".</summary>
    private static string CleanName(string name)
    {
        foreach (var suffix in new[] { " Hands-Free AG", " Hands-Free", " Avrcp Transport", " Stereo" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
        return name;
    }
}
