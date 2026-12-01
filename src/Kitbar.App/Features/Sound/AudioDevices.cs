// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace Kitbar.App.Features.Sound;

public sealed record AudioDevice(string Id, string Name);

/// <summary>Core Audio helpers: list endpoints, change the default device, mute microphones.</summary>
public static class AudioDevices
{
    public static List<AudioDevice> List(DataFlow flow)
    {
        using var e = new MMDeviceEnumerator();
        var result = new List<AudioDevice>();
        foreach (var d in e.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            using (d) result.Add(new AudioDevice(d.ID, d.FriendlyName));
        }
        return result;
    }

    public static string? DefaultId(DataFlow flow)
    {
        using var e = new MMDeviceEnumerator();
        if (!e.HasDefaultAudioEndpoint(flow, Role.Multimedia)) return null;
        using var d = e.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        return d.ID;
    }

    public static void SetDefault(string deviceId, bool includeCommunications)
    {
        var policy = (IPolicyConfig)new PolicyConfigClient();
        try
        {
            Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(deviceId, Role.Console));
            Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(deviceId, Role.Multimedia));
            if (includeCommunications) Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(deviceId, Role.Communications));
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    /// <summary>Mutes or unmutes every active microphone. Returns how many were changed.</summary>
    public static int SetMicrophonesMuted(bool muted)
    {
        using var e = new MMDeviceEnumerator();
        int count = 0;
        foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (d)
            {
                if (d.AudioEndpointVolume.Mute != muted) { d.AudioEndpointVolume.Mute = muted; count++; }
            }
        }
        return count;
    }

    /// <summary>True when there is at least one microphone and all of them are muted.</summary>
    public static bool AllMicrophonesMuted()
    {
        using var e = new MMDeviceEnumerator();
        bool any = false;
        foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (d)
            {
                any = true;
                if (!d.AudioEndpointVolume.Mute) return false;
            }
        }
        return any;
    }

    // Undocumented but stable since Windows 7; used by every audio switcher (EarTrumpet, SoundSwitch…).
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient;

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, Role role);
        [PreserveSig] int SetEndpointVisibility(IntPtr a, int b);
    }
}
