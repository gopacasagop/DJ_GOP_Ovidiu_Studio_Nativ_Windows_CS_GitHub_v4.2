using System;
using NAudio.Dsp;
using NAudio.Wave;

namespace DjGopStudio.Audio
{
    public class EqualizerSampleProvider : ISampleProvider
    {
        public static readonly float[] Frequencies = { 60f, 170f, 310f, 600f, 1000f, 3000f, 6000f, 12000f, 14000f, 16000f };
        public static readonly string[] Labels = { "60", "170", "310", "600", "1K", "3K", "6K", "12K", "14K", "16K" };

        private readonly ISampleProvider _source;
        private readonly int _channels;
        private readonly BiQuadFilter[,] _filters;
        private readonly float[] _gains = new float[10];
        private readonly object _lock = new object();
        private bool _enabled;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public EqualizerSampleProvider(ISampleProvider source)
        {
            _source = source;
            _channels = source.WaveFormat.Channels;
            _filters = new BiQuadFilter[_channels, 10];
            UpdateFilters();
        }

        public void SetBands(float[] gains, bool enabled)
        {
            lock (_lock)
            {
                _enabled = enabled;
                if (gains != null)
                {
                    for (int i = 0; i < Math.Min(10, gains.Length); i++)
                        _gains[i] = Math.Clamp(gains[i], -12f, 12f);
                }
                UpdateFilters();
            }
        }

        private void UpdateFilters()
        {
            float sr = _source.WaveFormat.SampleRate;
            for (int ch = 0; ch < _channels; ch++)
            {
                for (int b = 0; b < 10; b++)
                {
                    float freq = Math.Min(Frequencies[b], sr * 0.45f);
                    if (b == 0)
                        _filters[ch, b] = BiQuadFilter.LowShelf(sr, freq, 1.0f, _gains[b]);
                    else if (b == 9)
                        _filters[ch, b] = BiQuadFilter.HighShelf(sr, freq, 1.0f, _gains[b]);
                    else
                        _filters[ch, b] = BiQuadFilter.PeakingEQ(sr, freq, 1.4f, _gains[b]);
                }
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int samplesRead = _source.Read(buffer, offset, count);
            lock (_lock)
            {
                if (!_enabled || samplesRead <= 0) return samplesRead;
                for (int i = 0; i < samplesRead; i++)
                {
                    int ch = i % _channels;
                    float sample = buffer[offset + i];
                    for (int b = 0; b < 10; b++)
                        sample = _filters[ch, b].Transform(sample);
                    buffer[offset + i] = sample;
                }
            }
            return samplesRead;
        }
    }

    public class MeteringSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly SpectrumAnalyzer _analyzer;
        private float _peakL;
        private float _peakR;

        public WaveFormat WaveFormat => _source.WaveFormat;
        public float Peak => Math.Max(_peakL, _peakR);

        public MeteringSampleProvider(ISampleProvider source, SpectrumAnalyzer analyzer = null)
        {
            _source = source;
            _analyzer = analyzer;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            if (read <= 0) { _peakL = 0; _peakR = 0; return read; }
            int ch = _source.WaveFormat.Channels;
            float maxL = 0, maxR = 0;
            for (int i = 0; i < read; i += ch)
            {
                float l = Math.Abs(buffer[offset + i]);
                if (l > maxL) maxL = l;
                if (ch > 1 && i + 1 < read)
                {
                    float r = Math.Abs(buffer[offset + i + 1]);
                    if (r > maxR) maxR = r;
                }
                else maxR = maxL;
            }
            _peakL = maxL;
            _peakR = maxR;
            _analyzer?.AddSamples(buffer, offset, read, ch);
            return read;
        }
    }
}
