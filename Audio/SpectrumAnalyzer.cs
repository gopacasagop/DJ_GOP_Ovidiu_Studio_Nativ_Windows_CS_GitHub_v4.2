using System;
using NAudio.Dsp;

namespace DjGopStudio.Audio
{
    public class SpectrumAnalyzer
    {
        public const int FftLength = 1024;
        private const int FftM = 10; // log2(1024)
        public const int NumBars = 48;

        private readonly object _lock = new object();
        private readonly float[] _ring = new float[FftLength];
        private int _ringPos;
        private readonly Complex[] _fftBuf = new Complex[FftLength];
        private readonly float[] _window = new float[FftLength];

        public readonly float[] Bars = new float[NumBars];
        public readonly float[] Peaks = new float[NumBars];
        private readonly float[] _peakVel = new float[NumBars];

        public readonly float[] EqBands = new float[10];
        public readonly float[] EqPeaks = new float[10];

        public float PeakL { get; private set; }
        public float PeakR { get; private set; }
        public float Bass { get; private set; }
        public float Mid { get; private set; }
        public float High { get; private set; }

        private float _latestL;
        private float _latestR;
        private long _lastFeedTicks;

        public SpectrumAnalyzer()
        {
            for (int i = 0; i < FftLength; i++)
                _window[i] = (float)FastFourierTransform.HammingWindow(i, FftLength);
        }

        public void AddSamples(float[] buffer, int offset, int count, int channels)
        {
            if (count <= 0 || channels <= 0) return;
            lock (_lock)
            {
                float maxL = 0, maxR = 0;
                for (int i = 0; i + channels - 1 < count; i += channels)
                {
                    float l = buffer[offset + i];
                    float r = channels > 1 ? buffer[offset + i + 1] : l;
                    float al = Math.Abs(l);
                    float ar = Math.Abs(r);
                    if (al > maxL) maxL = al;
                    if (ar > maxR) maxR = ar;

                    _ring[_ringPos] = (l + r) * 0.5f;
                    _ringPos = (_ringPos + 1) & (FftLength - 1);
                }
                if (maxL > _latestL) _latestL = maxL;
                if (maxR > _latestR) _latestR = maxR;
                _lastFeedTicks = Environment.TickCount64;
            }
        }

        public void Update(bool anyPlaying)
        {
            bool hasSignal;
            lock (_lock)
            {
                hasSignal = anyPlaying && (Environment.TickCount64 - _lastFeedTicks < 250);
                if (hasSignal)
                {
                    int pos = _ringPos;
                    for (int i = 0; i < FftLength; i++)
                    {
                        _fftBuf[i].X = _ring[pos] * _window[i];
                        _fftBuf[i].Y = 0;
                        pos = (pos + 1) & (FftLength - 1);
                    }
                }
                PeakL = Math.Max(Math.Min(1f, _latestL), PeakL * 0.80f);
                PeakR = Math.Max(Math.Min(1f, _latestR), PeakR * 0.80f);
                _latestL = 0;
                _latestR = 0;
            }

            if (hasSignal)
            {
                FastFourierTransform.FFT(true, FftM, _fftBuf);
                int half = FftLength / 2;
                int minBin = 2;
                int maxBin = (int)(half * 0.78);

                float bSum = 0, mSum = 0, hSum = 0;
                for (int i = 0; i < NumBars; i++)
                {
                    double t0 = (double)i / NumBars;
                    double t1 = (double)(i + 1) / NumBars;
                    int sBin = Math.Min(maxBin - 1, (int)(minBin * Math.Pow((double)maxBin / minBin, t0)));
                    int eBin = Math.Max(sBin + 1, Math.Min(maxBin, (int)(minBin * Math.Pow((double)maxBin / minBin, t1))));

                    float maxMag = 0;
                    for (int b = sBin; b < eBin; b++)
                    {
                        float mag = (float)Math.Sqrt(_fftBuf[b].X * _fftBuf[b].X + _fftBuf[b].Y * _fftBuf[b].Y);
                        if (mag > maxMag) maxMag = mag;
                    }

                    // Convert to dB scale (-65 dB .. -6 dB)
                    float db = 20f * (float)Math.Log10(maxMag + 1e-6f);
                    float norm = Math.Clamp((db + 64f) / 56f, 0f, 1f);
                    float weight = i < 6 ? 0.92f : (i > NumBars - 12 ? 1.15f : 1.0f);
                    float val = Math.Clamp((float)Math.Pow(norm, 1.15) * weight, 0f, 1f);

                    Bars[i] = val > Bars[i] ? val : Bars[i] * 0.72f + val * 0.28f;
                    if (val > Peaks[i]) { Peaks[i] = val; _peakVel[i] = 0f; }
                    else { _peakVel[i] = Math.Min(0.035f, _peakVel[i] + 0.0028f); Peaks[i] = Math.Max(0f, Peaks[i] - _peakVel[i]); }

                    if (i < 8) bSum += val;
                    else if (i < 26) mSum += val;
                    else hSum += val;
                }
                Bass = Math.Clamp(bSum / 8f * 1.15f, 0f, 1f);
                Mid = Math.Clamp(mSum / 18f * 1.25f, 0f, 1f);
                High = Math.Clamp(hSum / (NumBars - 26) * 1.45f, 0f, 1f);
            }
            else
            {
                for (int i = 0; i < NumBars; i++)
                {
                    Bars[i] *= 0.70f;
                    if (Bars[i] < 0.005f) Bars[i] = 0f;
                    _peakVel[i] = Math.Min(0.035f, _peakVel[i] + 0.003f);
                    Peaks[i] = Math.Max(0f, Peaks[i] - _peakVel[i]);
                }
                Bass *= 0.75f; Mid *= 0.75f; High *= 0.75f;
            }

            // Map 48 bars into 10 EQ bands
            for (int b = 0; b < 10; b++)
            {
                int s = (b * NumBars) / 10;
                int e = ((b + 1) * NumBars) / 10;
                float mv = 0, mp = 0;
                for (int k = s; k < e; k++)
                {
                    if (Bars[k] > mv) mv = Bars[k];
                    if (Peaks[k] > mp) mp = Peaks[k];
                }
                EqBands[b] = mv;
                EqPeaks[b] = mp;
            }
        }
    }
}
