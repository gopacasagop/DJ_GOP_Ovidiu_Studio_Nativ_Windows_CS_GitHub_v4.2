using System;
using NAudio.Wave;

namespace DjGopStudio.Audio
{
    public class VarispeedSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _channels;
        private float[] _srcBuf = new float[4096];
        private int _srcFramesAvailable;
        private double _srcFramePos;
        private float[] _prevFrame;
        private double _playbackRate = 1.0;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public double PlaybackRate
        {
            get => _playbackRate;
            set => _playbackRate = Math.Clamp(value, 0.5, 2.0);
        }

        public VarispeedSampleProvider(ISampleProvider source)
        {
            _source = source;
            _channels = source.WaveFormat.Channels;
            _prevFrame = new float[_channels];
        }

        public void Reset()
        {
            _srcFramesAvailable = 0;
            _srcFramePos = 0;
            Array.Clear(_prevFrame, 0, _prevFrame.Length);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            double rate = _playbackRate;
            if (Math.Abs(rate - 1.0) < 0.0005 && _srcFramesAvailable == 0)
            {
                return _source.Read(buffer, offset, count);
            }

            int framesWanted = count / _channels;
            int framesWritten = 0;

            while (framesWritten < framesWanted)
            {
                int idx0 = (int)Math.Floor(_srcFramePos);
                if (idx0 + 1 >= _srcFramesAvailable)
                {
                    if (_srcFramesAvailable > 0)
                    {
                        int lastStart = (_srcFramesAvailable - 1) * _channels;
                        for (int c = 0; c < _channels; c++) _prevFrame[c] = _srcBuf[lastStart + c];
                    }
                    int readSamples = _source.Read(_srcBuf, 0, _srcBuf.Length);
                    if (readSamples <= 0) break;
                    _srcFramesAvailable = readSamples / _channels;
                    _srcFramePos -= idx0;
                    if (_srcFramePos < 0) _srcFramePos = 0;
                    idx0 = 0;
                }

                double frac = _srcFramePos - idx0;
                int outPos = offset + framesWritten * _channels;
                int s0 = idx0 * _channels;
                int s1 = Math.Min(_srcFramesAvailable - 1, idx0 + 1) * _channels;

                for (int c = 0; c < _channels; c++)
                {
                    float v0 = _srcBuf[s0 + c];
                    float v1 = _srcBuf[s1 + c];
                    buffer[outPos + c] = (float)(v0 + (v1 - v0) * frac);
                }

                _srcFramePos += rate;
                framesWritten++;
            }

            return framesWritten * _channels;
        }
    }
}
