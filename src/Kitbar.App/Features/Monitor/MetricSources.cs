// SPDX-License-Identifier: GPL-3.0-or-later
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Kitbar.App.Interop;
using Kitbar.Core.Monitor;
using Forms = System.Windows.Forms;

namespace Kitbar.App.Features.Monitor;

/// <param name="Graph">Value plotted in the sparkline.</param>
/// <param name="Percent">0–100 value for tray readouts and alerts, when the metric has one.</param>
public sealed record Reading(double Graph, double? Percent, string Value, string Detail);

/// <summary>Alert rule: fires when <see cref="Reading.Percent"/> passes the threshold for the duration.</summary>
public sealed record AlertRule(double DefaultThreshold, bool Above, TimeSpan Duration, string Message, string Label);

/// <summary>Samples one kind of metric. <see cref="Sample"/> runs on a background thread.</summary>
public abstract class MetricSource : IDisposable
{
    public abstract string Title { get; }
    public virtual TimeSpan Interval => TimeSpan.FromSeconds(1);
    /// <summary>Fixed graph scale (e.g. 100 for percentages); null = scale to the largest value shown.</summary>
    public virtual double? GraphMax => 100;
    public virtual AlertRule? Alert => null;
    public virtual bool HasTrayReadout => true;
    /// <summary>Extra detail for alert messages ({1} in <see cref="AlertRule.Message"/>).</summary>
    public virtual string AlertSubject => "";
    public abstract Reading Sample();
    public virtual void Dispose() { }
}

public sealed class CpuSource : MetricSource
{
    private ulong _idle, _kernel, _user;

    public CpuSource() => Native.GetSystemTimes(out _idle, out _kernel, out _user);

    public override string Title => "CPU";
    public override AlertRule Alert => new(90, true, TimeSpan.FromMinutes(1), "CPU has been above {0}% for a minute", "Notify me when CPU stays above the limit for a minute");

    public override Reading Sample()
    {
        Native.GetSystemTimes(out var idle, out var kernel, out var user);
        var usage = CpuMath.Usage(_idle, _kernel, _user, idle, kernel, user);
        (_idle, _kernel, _user) = (idle, kernel, user);
        return new Reading(usage, usage, $"{usage:0}%", $"{Environment.ProcessorCount} logical processors · temperature needs admin rights (coming later)");
    }
}

public sealed class GpuSource : MetricSource
{
    private const string Engine = @"\GPU Engine(*)\Utilization Percentage";
    private const string Dedicated = @"\GPU Adapter Memory(*)\Dedicated Usage";
    private const string Shared = @"\GPU Adapter Memory(*)\Shared Usage";
    private readonly PdhQuery? _pdh;
    private readonly string? _error;

    public GpuSource()
    {
        try { _pdh = new PdhQuery(); _pdh.Add(Engine); _pdh.Add(Dedicated); _pdh.Add(Shared); _pdh.Collect(); }
        catch (Exception ex) { _error = ex.Message; }
    }

    public override string Title => "GPU";

    public override Reading Sample()
    {
        if (_pdh is null) return new Reading(0, null, "Not available", _error ?? "");
        _pdh.Collect();
        // Busiest engine type wins (3D, video decode, compute…), like Task Manager.
        var byType = new[] { "engtype_3D", "engtype_VideoDecode", "engtype_VideoEncode", "engtype_Compute", "engtype_Copy" }
            .Select(t => _pdh.Sum(Engine, name => name.Contains(t, StringComparison.OrdinalIgnoreCase)));
        var usage = Math.Clamp(byType.Max(), 0, 100);
        var dedicated = _pdh.Sum(Dedicated);
        var shared = _pdh.Sum(Shared);
        var memory = dedicated > 0 ? $"Graphics memory: {Units.Bytes(dedicated)} dedicated · {Units.Bytes(shared)} shared" : $"Graphics memory: {Units.Bytes(shared)} (shared with the system)";
        return new Reading(usage, usage, $"{usage:0}%", memory);
    }

    public override void Dispose() => _pdh?.Dispose();
}

public sealed class MemorySource : MetricSource
{
    public override string Title => "Memory";
    public override AlertRule Alert => new(90, true, TimeSpan.FromSeconds(30), "Memory use has been above {0}% for 30 seconds", "Notify me when memory stays above the limit");

    public override Reading Sample()
    {
        var s = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        Native.GlobalMemoryStatusEx(ref s);
        double used = s.ullTotalPhys - s.ullAvailPhys;
        double commit = s.ullTotalPageFile - s.ullAvailPageFile;
        return new Reading(s.dwMemoryLoad, s.dwMemoryLoad, $"{s.dwMemoryLoad}%",
            $"{Units.Bytes(used)} of {Units.Bytes(s.ullTotalPhys)} in use · committed {Units.Bytes(commit)} of {Units.Bytes(s.ullTotalPageFile)}");
    }
}

public sealed class NetworkSource : MetricSource
{
    private long _lastRx, _lastTx, _startRx, _startTx;
    private DateTime _lastAt;
    private string _ip = "";
    private DateTime _ipAt;

    public NetworkSource()
    {
        (_lastRx, _lastTx) = Totals();
        (_startRx, _startTx) = (_lastRx, _lastTx);
        _lastAt = DateTime.UtcNow;
    }

    public override string Title => "Network";
    public override double? GraphMax => null;
    public override bool HasTrayReadout => false;

    private static (long Rx, long Tx) Totals()
    {
        long rx = 0, tx = 0;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try { var st = n.GetIPStatistics(); rx += st.BytesReceived; tx += st.BytesSent; }
            catch (NetworkInformationException) { }
        }
        return (rx, tx);
    }

    private static string LocalIp()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var props = n.GetIPProperties();
            if (props.GatewayAddresses.Count == 0) continue;
            var v4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (v4 is not null) return v4.Address.ToString();
        }
        return "offline";
    }

    public override Reading Sample()
    {
        var now = DateTime.UtcNow;
        var (rx, tx) = Totals();
        double secs = Math.Max(0.2, (now - _lastAt).TotalSeconds);
        double down = Math.Max(0, (rx - _lastRx) / secs), up = Math.Max(0, (tx - _lastTx) / secs);
        (_lastRx, _lastTx, _lastAt) = (rx, tx, now);
        if (now - _ipAt > TimeSpan.FromSeconds(15)) { _ip = LocalIp(); _ipAt = now; }
        return new Reading(down, null, $"↓ {Units.Rate(down)}   ↑ {Units.Rate(up)}",
            $"Since start: ↓ {Units.Bytes(Math.Max(0, rx - _startRx))} ↑ {Units.Bytes(Math.Max(0, tx - _startTx))} · Local IP {_ip}");
    }
}

public sealed class DiskSource : MetricSource
{
    private const string Read = @"\PhysicalDisk(_Total)\Disk Read Bytes/sec";
    private const string Write = @"\PhysicalDisk(_Total)\Disk Write Bytes/sec";
    private readonly PdhQuery? _pdh;

    public DiskSource()
    {
        try { _pdh = new PdhQuery(); _pdh.Add(Read); _pdh.Add(Write); _pdh.Collect(); }
        catch (Exception) { _pdh = null; }
    }

    public override string Title => "Disks";
    public override double? GraphMax => null;
    public override AlertRule Alert => new(90, true, TimeSpan.Zero, "Drive {1} is more than {0}% full", "Notify me when a drive gets fuller than the limit");

    public string FullestDrive { get; private set; } = "";
    public override string AlertSubject => FullestDrive;

    public override Reading Sample()
    {
        double read = 0, write = 0;
        if (_pdh is not null) { _pdh.Collect(); read = _pdh.Sum(Read); write = _pdh.Sum(Write); }
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList();
        var parts = drives.Select(d => $"{d.Name.TrimEnd('\\')} {Units.Bytes(d.AvailableFreeSpace)} free of {Units.Bytes(d.TotalSize)}");
        var fullest = drives.OrderByDescending(d => 1 - (double)d.AvailableFreeSpace / d.TotalSize).FirstOrDefault();
        double? usedPercent = fullest is null ? null : 100 * (1 - (double)fullest.AvailableFreeSpace / fullest.TotalSize);
        FullestDrive = fullest?.Name.TrimEnd('\\') ?? "";
        return new Reading(read + write, usedPercent, $"Read {Units.Rate(read)} · Write {Units.Rate(write)}", string.Join(" · ", parts));
    }

    public override void Dispose() => _pdh?.Dispose();
}

public sealed class PowerSource : MetricSource
{
    private string _extra = "";
    private DateTime _extraAt;

    public override string Title => "Power";
    public override TimeSpan Interval => TimeSpan.FromSeconds(5);
    public override AlertRule Alert => new(15, false, TimeSpan.Zero, "Battery is at {0}% or less", "Notify me when the battery drops to the limit");

    public override Reading Sample()
    {
        var ps = Forms.SystemInformation.PowerStatus;
        if (ps.BatteryChargeStatus == Forms.BatteryChargeStatus.Unknown)
            return new Reading(0, null, "Battery status unknown", "Windows isn't reporting the battery right now.");
        if (ps.BatteryChargeStatus.HasFlag(Forms.BatteryChargeStatus.NoSystemBattery))
            return new Reading(0, null, "No battery", "This PC runs on mains power.");
        double pct = Math.Round(ps.BatteryLifePercent * 100);
        bool plugged = ps.PowerLineStatus == Forms.PowerLineStatus.Online;
        bool charging = ps.BatteryChargeStatus.HasFlag(Forms.BatteryChargeStatus.Charging);
        string state = charging ? "charging" : plugged ? "plugged in" : ps.BatteryLifeRemaining > 0 ? $"{Units.Duration(TimeSpan.FromSeconds(ps.BatteryLifeRemaining))} left" : "on battery";
        if (DateTime.UtcNow - _extraAt > TimeSpan.FromSeconds(30)) { _extra = ReadWmi(); _extraAt = DateTime.UtcNow; }
        // Alerts only matter on battery: report no percent while plugged in.
        return new Reading(pct, plugged ? null : pct, $"{pct:0}% · {state}", _extra);
    }

    /// <summary>Charge/discharge rate and health from the battery driver (not every laptop reports these).</summary>
    private static string ReadWmi()
    {
        var parts = new List<string>();
        try
        {
            using var status = new ManagementObjectSearcher(@"root\wmi", "SELECT Charging, Discharging, ChargeRate, DischargeRate FROM BatteryStatus");
            foreach (var o in status.Get())
            {
                var charge = Convert.ToDouble(o["ChargeRate"] ?? 0);
                var discharge = Convert.ToDouble(o["DischargeRate"] ?? 0);
                if (o["Charging"] is true && charge > 0) parts.Add($"charging at {charge / 1000:0.#} W");
                else if (o["Discharging"] is true && discharge > 0) parts.Add($"using {discharge / 1000:0.#} W");
            }
            double full = 0, design = 0;
            using (var f = new ManagementObjectSearcher(@"root\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"))
                foreach (var o in f.Get()) full += Convert.ToDouble(o["FullChargedCapacity"] ?? 0);
            using (var d = new ManagementObjectSearcher(@"root\wmi", "SELECT DesignedCapacity FROM BatteryStaticData"))
                foreach (var o in d.Get()) design += Convert.ToDouble(o["DesignedCapacity"] ?? 0);
            if (full > 0 && design > 0) parts.Add($"health {Math.Min(100, full / design * 100):0}% of original capacity");
        }
        catch (Exception) { /* not reported by this battery */ }
        return parts.Count == 0 ? "" : string.Join(" · ", parts);
    }
}

public sealed class ConnectedDevicesSource : MetricSource
{
    public override string Title => "Connected devices";
    public override TimeSpan Interval => TimeSpan.FromSeconds(5);
    public override double? GraphMax => null;
    public override bool HasTrayReadout => false;

    public override Reading Sample()
    {
        var names = new List<string>();
        using var searcher = new ManagementObjectSearcher(
            "SELECT Name, PNPClass, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\\\VID%' AND Status = 'OK'");
        foreach (var o in searcher.Get())
        {
            var cls = o["PNPClass"] as string;
            if (cls is null or "USB" or "USBDevice") continue; // hubs, controllers and composite parents
            if (o["Name"] is string n && !names.Contains(n)) names.Add(n);
        }
        return new Reading(names.Count, null, $"{names.Count} USB device(s)",
            names.Count == 0 ? "" : string.Join(" · ", names.Take(8)) + (names.Count > 8 ? " …" : "") + " (built-in ones like webcams count too)");
    }
}
