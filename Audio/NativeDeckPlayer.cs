using System;
using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DjGopStudio.Audio
{
    public class NativeDeckPlayer : IDisposable
    {
        private readonly object _lock = new object();
        private readonly SpectrumAnalyzer _analyzer;
        private MMDevice _activeDevice;
        private WasapiOut _output;
        private AudioFileReader _reader;
        private long _loadGeneration;
        private VarispeedSampleProvider _varispeed;
        private EqualizerSampleProvider _eq;
        private VolumeSampleProvider _volProvider;
        private MeteringSampleProvider _meter;

        private string _currentFile;
        private string _deviceId = "";
        private float _baseVolume = 1.0f;
        private float _fadeMultiplier = 1.0f;
        private float _externalMultiplier = 1.0f;
        private double _playbackRate = 1.0;
        private bool _isMasterRouted = true;
        private bool _eqEnabled;
        private float[] _eqBands = new float[10];

        public event Action TrackEnded;
        public event Action<string> LoadFailed;

        public NativeDeckPlayer(SpectrumAnalyzer analyzer = null)
        {
            _analyzer = analyzer;
        }

        public string CurrentFile => _currentFile;
        public bool IsPlaying => _output != null && _output.PlaybackState == PlaybackState.Playing;
        public float VuPeak => IsPlaying && _meter != null ? _meter.Peak : 0f;
        public double PlaybackRate => _playbackRate;

        public TimeSpan CurrentTime
        {
            get { lock (_lock) { return _reader?.CurrentTime ?? TimeSpan.Zero; } }
        }

        public TimeSpan TotalTime
        {
            get { lock (_lock) { return _reader?.TotalTime ?? TimeSpan.Zero; } }
        }

        public void SetDeviceTarget(string deviceId, string masterDeviceId)
        {
            lock (_lock)
            {
                _deviceId = deviceId ?? "";
                _isMasterRouted = NativeAudioDeviceManager.IsMasterDevice(_deviceId, masterDeviceId);
            }
        }

        public void SetDevice(string deviceId, string masterDeviceId)
        {
            lock (_lock)
            {
                string nextId = deviceId ?? "";
                bool nextMaster = NativeAudioDeviceManager.IsMasterDevice(nextId, masterDeviceId);
                if (nextId == _deviceId && nextMaster == _isMasterRouted) return;
                bool wasPlaying = IsPlaying;
                TimeSpan pos = CurrentTime;
                _deviceId = nextId;
                _isMasterRouted = nextMaster;

                if (!string.IsNullOrEmpty(_currentFile) && File.Exists(_currentFile))
                {
                    LoadInternal(_currentFile, masterDeviceId, pos, wasPlaying);
                }
            }
        }

        public void RefreshMasterRouting(string masterDeviceId)
        {
            lock (_lock)
            {
                bool nowMaster = NativeAudioDeviceManager.IsMasterDevice(_deviceId, masterDeviceId);
                if (nowMaster != _isMasterRouted || string.IsNullOrEmpty(_deviceId))
                {
                    bool wasPlaying = IsPlaying;
                    TimeSpan pos = CurrentTime;
                    _isMasterRouted = nowMaster;
                    if (!string.IsNullOrEmpty(_currentFile) && File.Exists(_currentFile))
                        LoadInternal(_currentFile, masterDeviceId, pos, wasPlaying);
                }
            }
        }

        public void Load(string filePath, string masterDeviceId, bool autoPlay)
        {
            lock (_lock)
            {
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
                _isMasterRouted = NativeAudioDeviceManager.IsMasterDevice(_deviceId, masterDeviceId);
                _fadeMultiplier = 1.0f;
                LoadInternal(filePath, masterDeviceId, TimeSpan.Zero, autoPlay);
            }
        }

        private void LoadInternal(string filePath, string masterDeviceId, TimeSpan startPos, bool autoPlay)
        {
            DisposeAudio();
            long gen = ++_loadGeneration;
            _currentFile = filePath;

            try
            {
                var dev = NativeAudioDeviceManager.ResolveOutputDevice(_deviceId, masterDeviceId);
                if (dev == null) return;
                _activeDevice = dev;

                int targetSr = 48000;
                try { targetSr = dev.AudioClient.MixFormat.SampleRate; } catch { }

                _reader = new AudioFileReader(filePath);
                if (startPos > TimeSpan.Zero && startPos < _reader.TotalTime)
                    _reader.CurrentTime = startPos;

                ISampleProvider chain = _reader;
                if (chain.WaveFormat.Channels == 1)
                    chain = new MonoToStereoSampleProvider(chain);
                if (chain.WaveFormat.SampleRate != targetSr)
                    chain = new WdlResamplingSampleProvider(chain, targetSr);

                _varispeed = new VarispeedSampleProvider(chain) { PlaybackRate = _playbackRate };
                chain = _varispeed;

                _eq = new EqualizerSampleProvider(chain);
                _eq.SetBands(_eqBands, _eqEnabled && _isMasterRouted);
                chain = _eq;

                _volProvider = new VolumeSampleProvider(chain)
                {
                    Volume = Math.Clamp(_baseVolume * _fadeMultiplier * _externalMultiplier, 0f, 1.5f)
                };
                chain = _volProvider;

                _meter = new MeteringSampleProvider(chain, _analyzer);
                chain = _meter;

                var output = new WasapiOut(dev, AudioClientShareMode.Shared, true, 120);
                _output = output;
                output.PlaybackStopped += (s, e) =>
                {
                    bool reachedEnd = false;
                    lock (_lock)
                    {
                        if (gen != _loadGeneration) return;
                        if (_reader != null && _reader.TotalTime.TotalSeconds > 0.5 &&
                            _reader.CurrentTime >= _reader.TotalTime - TimeSpan.FromMilliseconds(320))
                        {
                            reachedEnd = true;
                        }
                    }
                    if (reachedEnd) TrackEnded?.Invoke();
                };
                output.Init(chain);
                if (autoPlay) output.Play();
            }
            catch (Exception ex)
            {
                App.LogCrash("NativeDeckPlayer.Load", ex);
                DisposeAudio();
                LoadFailed?.Invoke(Path.GetFileNameWithoutExtension(filePath));
            }
        }

        public void Play() { lock (_lock) { _output?.Play(); } }
        public void Pause() { lock (_lock) { _output?.Pause(); } }
        public void Stop()
        {
            lock (_lock)
            {
                _output?.Stop();
                if (_reader != null) _reader.CurrentTime = TimeSpan.Zero;
                _varispeed?.Reset();
                _fadeMultiplier = 1.0f;
                ApplyVolume();
            }
        }

        public void Seek(double ratio)
        {
            lock (_lock)
            {
                if (_reader == null || _reader.TotalTime <= TimeSpan.Zero) return;
                _reader.CurrentTime = TimeSpan.FromSeconds(_reader.TotalTime.TotalSeconds * Math.Clamp(ratio, 0.0, 1.0));
                _varispeed?.Reset();
            }
        }

        public void SeekSeconds(double seconds)
        {
            lock (_lock)
            {
                if (_reader == null || _reader.TotalTime <= TimeSpan.Zero) return;
                _reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(seconds, 0.0, Math.Max(0.0, _reader.TotalTime.TotalSeconds - 0.05)));
                _varispeed?.Reset();
            }
        }

        public void SetPlaybackRate(double rate)
        {
            lock (_lock)
            {
                _playbackRate = Math.Clamp(rate, 0.84, 1.16);
                if (_varispeed != null) _varispeed.PlaybackRate = _playbackRate;
            }
        }

        public void SetVolume(float volume) { lock (_lock) { _baseVolume = Math.Clamp(volume, 0f, 1f); ApplyVolume(); } }
        public void SetFadeMultiplier(float mult) { lock (_lock) { _fadeMultiplier = Math.Clamp(mult, 0f, 1f); ApplyVolume(); } }
        public float GetFadeMultiplier() { lock (_lock) { return _fadeMultiplier; } }
        public void SetExternalMultiplier(float mult) { lock (_lock) { _externalMultiplier = Math.Clamp(mult, 0f, 1.5f); ApplyVolume(); } }

        private void ApplyVolume()
        {
            if (_volProvider != null)
                _volProvider.Volume = Math.Clamp(_baseVolume * _fadeMultiplier * _externalMultiplier, 0f, 1.5f);
        }

        public void UpdateEq(float[] bands, bool enabled)
        {
            lock (_lock)
            {
                _eqEnabled = enabled;
                if (bands != null) Array.Copy(bands, _eqBands, Math.Min(10, bands.Length));
                _eq?.SetBands(_eqBands, _eqEnabled && _isMasterRouted);
            }
        }

        private void DisposeAudio()
        {
            _loadGeneration++;
            var oldOut = _output;
            var oldReader = _reader;
            var oldDev = _activeDevice;
            _output = null; _reader = null; _activeDevice = null; _varispeed = null; _eq = null; _volProvider = null; _meter = null;
            try { oldOut?.Stop(); } catch { }
            try { oldOut?.Dispose(); } catch { }
            try { oldReader?.Dispose(); } catch { }
            try { oldDev?.Dispose(); } catch { }
        }

        public void Dispose() { lock (_lock) { DisposeAudio(); } }
    }
}
