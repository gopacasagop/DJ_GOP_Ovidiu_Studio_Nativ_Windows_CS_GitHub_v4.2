using System;
using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using DjGopStudio.Models;

namespace DjGopStudio.Audio
{
    public static class NativeAudioDeviceManager
    {
        private static readonly PropertyKey PKEY_FormFactor =
            new PropertyKey(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);

        public static List<AudioDeviceItem> GetOutputDevices(string defaultLabel = "Implicit Sistem")
        {
            var list = new List<AudioDeviceItem>
            {
                new AudioDeviceItem { Id = "", Name = defaultLabel, IsDefault = true }
            };

            try
            {
                using var enumerator = new MMDeviceEnumerator();
                string sysDefaultId = null;
                try { sysDefaultId = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)?.ID; } catch { }

                var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                foreach (var dev in devices)
                {
                    string prefix = (dev.ID == sysDefaultId) ? "★ " : "🔊 ";
                    list.Add(new AudioDeviceItem
                    {
                        Id = dev.ID,
                        Name = $"{prefix}{dev.FriendlyName}",
                        IsDefault = (dev.ID == sysDefaultId)
                    });
                }
            }
            catch { }
            return list;
        }

        public static MMDevice ResolveOutputDevice(string requestedId, string fallbackMasterId = "")
        {
            using var enumerator = new MMDeviceEnumerator();
            string targetId = !string.IsNullOrEmpty(requestedId) ? requestedId : fallbackMasterId;

            if (!string.IsNullOrEmpty(targetId))
            {
                try
                {
                    var dev = enumerator.GetDevice(targetId);
                    if (dev != null && dev.State == DeviceState.Active)
                        return dev;
                }
                catch { }
            }

            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }

        public static bool IsMasterDevice(string requestedId, string masterDeviceId)
        {
            if (string.IsNullOrEmpty(requestedId)) return true;
            if (!string.IsNullOrEmpty(masterDeviceId)) return requestedId == masterDeviceId;
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var sysDef = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                return sysDef != null && requestedId == sysDef.ID;
            }
            catch { return true; }
        }

        public static List<ChannelModeItem> GetSupportedChannelModes(string deviceId)
        {
            var result = new List<ChannelModeItem>();
            try
            {
                using var dev = ResolveOutputDevice(deviceId);
                if (dev == null) return result;

                int activeCh = 2;
                int sampleRate = 48000;
                try
                {
                    var mix = dev.AudioClient.MixFormat;
                    activeCh = mix.Channels;
                    sampleRate = mix.SampleRate;
                }
                catch { }

                var candidates = new (int ch, string label)[]
                {
                    (1, "1.0 Mono"),
                    (2, "2.0 Stereo"),
                    (4, "4.0 Quad"),
                    (6, "5.1 Surround"),
                    (8, "7.1 Surround")
                };

                foreach (var (ch, label) in candidates)
                {
                    bool supported = (ch == activeCh);
                    if (!supported)
                    {
                        try
                        {
                            var fmt = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, ch);
                            supported = dev.AudioClient.IsFormatSupported(AudioClientShareMode.Shared, fmt);
                        }
                        catch { }
                    }
                    if (!supported && ch <= activeCh && (ch == 1 || ch == 2))
                        supported = true;

                    if (supported)
                    {
                        result.Add(new ChannelModeItem
                        {
                            Channels = ch,
                            Label = label,
                            IsActiveInWindows = (ch == activeCh)
                        });
                    }
                }

                if (result.Count == 0)
                {
                    result.Add(new ChannelModeItem { Channels = activeCh, Label = $"{activeCh} Canale", IsActiveInWindows = true });
                }
            }
            catch
            {
                result.Add(new ChannelModeItem { Channels = 2, Label = "2.0 Stereo", IsActiveInWindows = true });
            }
            return result;
        }

        public static List<CaptureChannelModel> GetCaptureDevices(bool includeInactive = false)
        {
            var list = new List<CaptureChannelModel>();
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var mask = includeInactive
                    ? (DeviceState.Active | DeviceState.Disabled | DeviceState.Unplugged)
                    : DeviceState.Active;
                var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, mask);
                foreach (var dev in devices)
                {
                    bool isLineIn = false;
                    try
                    {
                        if (dev.Properties.Contains(PKEY_FormFactor))
                        {
                            int ff = Convert.ToInt32(dev.Properties[PKEY_FormFactor].Value);
                            if (ff == 2) isLineIn = true;
                        }
                    }
                    catch { }

                    string friendly = "";
                    try { friendly = dev.FriendlyName; } catch { friendly = "Intrare Audio"; }
                    string lower = (friendly ?? "").ToLowerInvariant();
                    if (!isLineIn && (lower.Contains("line in") || lower.Contains("line-in") ||
                                      lower.Contains("aux") || lower.Contains("intrare linie") ||
                                      lower.Contains("stereo mix") || lower.Contains("what u hear") ||
                                      lower.Contains("mixer") || lower.Contains("spdif")))
                    {
                        isLineIn = true;
                    }

                    bool isActive = dev.State == DeviceState.Active;
                    string stLabel = dev.State == DeviceState.Active ? "ACTIV"
                        : (dev.State == DeviceState.Unplugged ? "DECONECTAT" : "DEZACTIVAT");

                    float vol = 1.0f;
                    bool muted = true;
                    if (isActive)
                    {
                        try
                        {
                            vol = dev.AudioEndpointVolume.MasterVolumeLevelScalar;
                            muted = dev.AudioEndpointVolume.Mute;
                        }
                        catch { }
                    }

                    list.Add(new CaptureChannelModel
                    {
                        DeviceId = dev.ID,
                        Name = friendly,
                        IsLineIn = isLineIn,
                        IsActive = isActive,
                        StateLabel = stLabel,
                        Volume = vol,
                        IsOn = isActive && !muted,
                        DuckPercent = 20,
                        MonitorDeviceId = ""
                    });
                }
            }
            catch { }
            return list;
        }
    }
}
