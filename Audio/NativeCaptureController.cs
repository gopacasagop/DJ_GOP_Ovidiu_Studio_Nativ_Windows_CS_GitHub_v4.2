using System;
using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using DjGopStudio.Models;

namespace DjGopStudio.Audio
{
    public class NativeCaptureController : IDisposable
    {
        private class ActiveCapture : IDisposable
        {
            public WasapiCapture Capture;
            public WasapiOut MonitorOut;
            public BufferedWaveProvider MonitorBuffer;
            public VolumeSampleProvider MonitorVol;
            public float LatestPeak;

            public void Dispose()
            {
                try { Capture?.StopRecording(); } catch { }
                try { Capture?.Dispose(); } catch { }
                try { MonitorOut?.Stop(); } catch { }
                try { MonitorOut?.Dispose(); } catch { }
            }
        }

        private readonly Dictionary<string, ActiveCapture> _active = new Dictionary<string, ActiveCapture>();
        private readonly object _lock = new object();

        public void SyncChannel(CaptureChannelModel ch)
        {
            if (ch == null || !ch.IsActive || string.IsNullOrEmpty(ch.DeviceId)) return;

            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var dev = enumerator.GetDevice(ch.DeviceId);
                if (dev != null && dev.State == DeviceState.Active)
                {
                    dev.AudioEndpointVolume.MasterVolumeLevelScalar = ch.Volume;
                    dev.AudioEndpointVolume.Mute = !(ch.IsOn || ch.IsPttHeld);
                }
            }
            catch { }

            lock (_lock)
            {
                bool shouldCapture = ch.IsOn || ch.IsPttHeld;
                if (!shouldCapture)
                {
                    StopChannelInternal(ch.DeviceId);
                    return;
                }

                if (!_active.TryGetValue(ch.DeviceId, out var ac))
                {
                    ac = StartChannelInternal(ch);
                    if (ac != null) _active[ch.DeviceId] = ac;
                }
                else if (ac.MonitorVol != null)
                {
                    float boostGain = (float)Math.Pow(10.0, ch.BoostDb / 20.0);
                    ac.MonitorVol.Volume = Math.Clamp(ch.Volume * boostGain, 0f, 10f);
                }
            }
        }

        public void RestartMonitor(CaptureChannelModel ch)
        {
            lock (_lock) { StopChannelInternal(ch.DeviceId); }
            SyncChannel(ch);
        }

        private ActiveCapture StartChannelInternal(CaptureChannelModel ch)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var dev = enumerator.GetDevice(ch.DeviceId);
                if (dev == null || dev.State != DeviceState.Active) return null;

                var ac = new ActiveCapture();
                ac.Capture = new WasapiCapture(dev);

                if (!string.IsNullOrEmpty(ch.MonitorDeviceId))
                {
                    try
                    {
                        var outDev = enumerator.GetDevice(ch.MonitorDeviceId);
                        if (outDev != null && outDev.State == DeviceState.Active)
                        {
                            ac.MonitorBuffer = new BufferedWaveProvider(ac.Capture.WaveFormat)
                            {
                                DiscardOnBufferOverflow = true,
                                BufferDuration = TimeSpan.FromMilliseconds(200)
                            };
                            ISampleProvider sp = ac.MonitorBuffer.ToSampleProvider();
                            int targetSr = outDev.AudioClient.MixFormat.SampleRate;
                            if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
                            if (sp.WaveFormat.SampleRate != targetSr) sp = new WdlResamplingSampleProvider(sp, targetSr);
                            float boostGain = (float)Math.Pow(10.0, ch.BoostDb / 20.0);
                            ac.MonitorVol = new VolumeSampleProvider(sp) { Volume = Math.Clamp(ch.Volume * boostGain, 0f, 10f) };
                            ac.MonitorOut = new WasapiOut(outDev, AudioClientShareMode.Shared, true, 60);
                            ac.MonitorOut.Init(ac.MonitorVol);
                            ac.MonitorOut.Play();
                        }
                    }
                    catch { }
                }

                ac.Capture.DataAvailable += (s, e) =>
                {
                    if (e.BytesRecorded <= 0) return;
                    ac.MonitorBuffer?.AddSamples(e.Buffer, 0, e.BytesRecorded);

                    float max = 0;
                    if (ac.Capture.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat)
                    {
                        for (int i = 0; i + 3 < e.BytesRecorded; i += 4)
                        {
                            float sample = Math.Abs(BitConverter.ToSingle(e.Buffer, i));
                            if (sample > max) max = sample;
                        }
                    }
                    else if (ac.Capture.WaveFormat.BitsPerSample == 16)
                    {
                        for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                        {
                            float sample = Math.Abs(BitConverter.ToInt16(e.Buffer, i) / 32768f);
                            if (sample > max) max = sample;
                        }
                    }
                    ac.LatestPeak = max;
                };

                ac.Capture.StartRecording();
                return ac;
            }
            catch { return null; }
        }

        public float GetPeak(string deviceId)
        {
            lock (_lock) { return _active.TryGetValue(deviceId, out var ac) ? ac.LatestPeak : 0f; }
        }

        private void StopChannelInternal(string deviceId)
        {
            if (_active.TryGetValue(deviceId, out var ac)) { ac.Dispose(); _active.Remove(deviceId); }
        }

        public void Dispose()
        {
            lock (_lock) { foreach (var ac in _active.Values) ac.Dispose(); _active.Clear(); }
        }
    }
}
