using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NAudio.Wave;

namespace DjGopStudio.Audio
{
    public static class BpmDetector
    {
        public static Task<double?> DetectAsync(string filePath)
        {
            return Task.Run(() => Detect(filePath));
        }

        public static double? Detect(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            try
            {
                using var reader = new AudioFileReader(filePath);
                int sr = reader.WaveFormat.SampleRate;
                int ch = reader.WaveFormat.Channels;
                double totalSec = reader.TotalTime.TotalSeconds;
                if (totalSec < 6 || sr <= 0) return null;

                double startSec = totalSec > 40 ? 15.0 : (totalSec > 20 ? 5.0 : 0.0);
                double analyzeSec = Math.Min(18.0, totalSec - startSec);
                reader.CurrentTime = TimeSpan.FromSeconds(startSec);

                int hopFrames = Math.Max(1, (int)(sr * 0.02)); // 20ms hop
                int hopSamples = hopFrames * ch;
                float[] buf = new float[hopSamples];
                var energies = new List<float>((int)(analyzeSec / 0.02) + 10);

                // Simple one-pole low-pass (~160 Hz) to focus on kick drum
                float lpAlpha = (float)(2.0 * Math.PI * 160.0 / (sr + 2.0 * Math.PI * 160.0));
                float lpState = 0f;

                int maxHops = (int)(analyzeSec / 0.02);
                for (int h = 0; h < maxHops; h++)
                {
                    int read = reader.Read(buf, 0, hopSamples);
                    if (read < ch) break;
                    double sumSq = 0;
                    int frames = read / ch;
                    for (int i = 0; i < read; i += ch)
                    {
                        float mono = ch > 1 ? (buf[i] + buf[i + 1]) * 0.5f : buf[i];
                        lpState += lpAlpha * (mono - lpState);
                        sumSq += lpState * lpState;
                    }
                    energies.Add((float)Math.Sqrt(sumSq / frames));
                }

                if (energies.Count < 40) return null;

                var peaks = new List<int>();
                int win = 10;
                int minGap = 14; // ~280ms
                for (int i = win; i < energies.Count - win; i++)
                {
                    float sum = 0;
                    for (int k = -win; k <= win; k++) sum += energies[i + k];
                    float avg = sum / (win * 2 + 1);
                    if (energies[i] > avg * 1.32f && energies[i] > energies[i - 1] && energies[i] >= energies[i + 1])
                    {
                        if (peaks.Count == 0 || i - peaks[peaks.Count - 1] >= minGap)
                            peaks.Add(i);
                    }
                }

                if (peaks.Count < 4) return null;

                var hist = new Dictionary<int, int>();
                for (int i = 1; i < peaks.Count; i++)
                {
                    double dt = (peaks[i] - peaks[i - 1]) * 0.02;
                    if (dt <= 0.1) continue;
                    double bpm = 60.0 / dt;
                    while (bpm < 78.0) bpm *= 2.0;
                    while (bpm > 162.0) bpm /= 2.0;
                    int rounded = (int)Math.Round(bpm);
                    hist[rounded] = hist.TryGetValue(rounded, out int c) ? c + 1 : 1;
                }

                int bestBpm = 120;
                int bestScore = -1;
                foreach (var kv in hist)
                {
                    int score = kv.Value;
                    if (hist.TryGetValue(kv.Key - 1, out int cm)) score += cm / 2;
                    if (hist.TryGetValue(kv.Key + 1, out int cp)) score += cp / 2;
                    if (score > bestScore) { bestScore = score; bestBpm = kv.Key; }
                }
                return bestBpm;
            }
            catch { return null; }
        }
    }
}
