using NAudio.Dsp;
using NAudio.Wave;

namespace MyDesktopWife.Services;

/// <summary>
/// Real-time 2048-point FFT system audio visualizer powered by NAudio WASAPI Loopback.
/// Computes 48 perceptually log-spaced frequency bands (32 Hz – 15 kHz) with Hann windowing,
/// pink-noise tilt compensation, adaptive Auto-Gain Control (AGC), light spatial smoothing,
/// and smooth decay to zero when audio stops (0% CPU & 0 IPC while silent).
/// </summary>
public sealed class AudioVisualizerService : IDisposable
{
    public const int BandCount = 48;
    private const int FftLog2 = 11;
    private const int FftSize = 1 << FftLog2; // 2048 samples (~42.6 ms @ 48 kHz)
    private const double MinFreqHz = 32.0;
    private const double MaxFreqHz = 15000.0;
    private const double EmitIntervalMs = 33.0; // ~30 Hz (canvas smoothly interpolates to 60 FPS)
    private const float SilenceRmsThreshold = 0.00018f;
    private const float AgcFloor = 0.08f;

    private static readonly float[] HannWindow = new float[FftSize];
    private static readonly float[] BandTilt = new float[BandCount];

    static AudioVisualizerService()
    {
        for (int i = 0; i < FftSize; i++)
        {
            HannWindow[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
        }
        for (int b = 0; b < BandCount; b++)
        {
            float t = b / (float)(BandCount - 1);
            BandTilt[b] = 0.68f + 1.65f * MathF.Pow(t, 0.85f);
        }
    }

    private readonly object _sync = new();
    private WasapiLoopbackCapture? _capture;

    // Zero-allocation DSP buffers
    private readonly float[] _ring = new float[FftSize];
    private int _ringPos;
    private readonly Complex[] _fftBuf = new Complex[FftSize];
    private readonly int[] _bandStartBin = new int[BandCount];
    private readonly int[] _bandEndBin = new int[BandCount];
    private int _configuredSampleRate;

    private readonly float[] _rawBands = new float[BandCount];
    private readonly float[] _spatial = new float[BandCount];
    private readonly float[] _smoothed = new float[BandCount];
    private readonly float[] _latest = new float[BandCount];

    private float _agcPeak = 0.14f;
    private DateTime _lastEmitUtc = DateTime.MinValue;
    private bool _sentSilenceFrame = true;
    private bool _running;

    public event Action<float[]>? SpectrumUpdated;

    public bool IsRunning
    {
        get { lock (_sync) return _running; }
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_running) return;
            try
            {
                ResetDspState();
                var cap = new WasapiLoopbackCapture();
                EnsureBandMap(cap.WaveFormat.SampleRate);
                cap.DataAvailable += OnDataAvailable;
                cap.RecordingStopped += (_, _) =>
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_capture, cap))
                        {
                            _running = false;
                            try { cap.Dispose(); } catch { }
                            _capture = null;
                        }
                    }
                };
                cap.StartRecording();
                _capture = cap;
                _running = true;
            }
            catch
            {
                StopInternal();
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopInternal();
        }
    }

    private void StopInternal()
    {
        _running = false;
        var cap = _capture;
        _capture = null;
        if (cap != null)
        {
            try { cap.StopRecording(); } catch { }
            try { cap.Dispose(); } catch { }
        }
        ResetDspState();
    }

    private void ResetDspState()
    {
        Array.Clear(_ring);
        _ringPos = 0;
        Array.Clear(_rawBands);
        Array.Clear(_spatial);
        Array.Clear(_smoothed);
        Array.Clear(_latest);
        _agcPeak = 0.14f;
        _sentSilenceFrame = true;
    }

    private void EnsureBandMap(int sampleRate)
    {
        if (sampleRate <= 0) sampleRate = 48000;
        if (_configuredSampleRate == sampleRate) return;
        _configuredSampleRate = sampleRate;

        double maxHz = Math.Min(MaxFreqHz, sampleRate * 0.45);
        int nyquistBin = (FftSize / 2) - 1;
        int prevEnd = 1;

        for (int b = 0; b < BandCount; b++)
        {
            double f0 = MinFreqHz * Math.Pow(maxHz / MinFreqHz, (double)b / BandCount);
            double f1 = MinFreqHz * Math.Pow(maxHz / MinFreqHz, (double)(b + 1) / BandCount);

            int bin0 = Math.Clamp((int)Math.Floor(f0 * FftSize / sampleRate), 1, nyquistBin);
            int bin1 = Math.Clamp((int)Math.Ceiling(f1 * FftSize / sampleRate), bin0, nyquistBin);

            // Guarantee strictly non-decreasing bins and at least 1 bin per band
            if (b > 0 && bin0 < prevEnd)
                bin0 = Math.Min(nyquistBin, prevEnd);
            if (bin1 < bin0)
                bin1 = bin0;

            _bandStartBin[b] = bin0;
            _bandEndBin[b] = bin1;
            prevEnd = bin1;
        }
    }

    /// <summary>
    /// Feeds raw mono PCM samples into the exact same FFT/AGC pipeline used by WASAPI Loopback
    /// (useful for deterministic unit/DSP verification).
    /// </summary>
    public void AnalyzePcmSamples(ReadOnlySpan<float> monoSamples, int sampleRate, Span<float> outBands)
    {
        lock (_sync)
        {
            EnsureBandMap(sampleRate);
            for (int i = 0; i < monoSamples.Length; i++)
            {
                _ring[_ringPos] = monoSamples[i];
                _ringPos++;
                if (_ringPos >= FftSize) _ringPos = 0;
            }
            ComputeSpectrumFromRing(out bool shouldEmit);
            int count = Math.Min(BandCount, outBands.Length);
            for (int b = 0; b < count; b++) outBands[b] = _latest[b];
            _ = shouldEmit;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded < 16) return;

        var fmt = _capture?.WaveFormat;
        if (fmt == null || fmt.Encoding != WaveFormatEncoding.IeeeFloat || fmt.BitsPerSample != 32) return;

        int channels = Math.Max(1, fmt.Channels);
        int frameBytes = channels * 4;
        int frames = e.BytesRecorded / frameBytes;
        if (frames <= 0) return;

        bool emit = false;
        float[]? emitRef = null;

        lock (_sync)
        {
            if (!_running) return;
            EnsureBandMap(fmt.SampleRate);

            // Read EVERY sample frame directly via MemoryMarshal span cast (zero aliasing, minimal overhead!)
            var floatSpan = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, frames * frameBytes));
            int fOff = 0;
            float invCh = 1f / channels;
            for (int f = 0; f < frames; f++)
            {
                float mono = 0f;
                for (int c = 0; c < channels; c++)
                {
                    mono += floatSpan[fOff + c];
                }
                mono *= invCh;
                fOff += channels;

                _ring[_ringPos] = mono;
                _ringPos++;
                if (_ringPos >= FftSize) _ringPos = 0;
            }

            var now = DateTime.UtcNow;
            if ((now - _lastEmitUtc).TotalMilliseconds < EmitIntervalMs) return;
            _lastEmitUtc = now;

            ComputeSpectrumFromRing(out emit);
            if (emit) emitRef = _latest;
        }

        if (emit && emitRef != null)
        {
            SpectrumUpdated?.Invoke(emitRef);
        }
    }

    private void ComputeSpectrumFromRing(out bool shouldEmit)
    {
        // Copy windowed samples chronologically into FFT buffer and measure true RMS
        double sumSq = 0.0;
        int pos = _ringPos;
        for (int i = 0; i < FftSize; i++)
        {
            float s = _ring[pos];
            pos++;
            if (pos >= FftSize) pos = 0;

            sumSq += s * s;
            _fftBuf[i].X = s * HannWindow[i];
            _fftBuf[i].Y = 0f;
        }

        float rms = MathF.Sqrt((float)(sumSq / FftSize));

        // Clean silence gate: decay existing bars smoothly to 0, send one final zero frame, then sleep (0% CPU/IPC!)
        if (rms < SilenceRmsThreshold)
        {
            float maxActive = 0f;
            for (int b = 0; b < BandCount; b++)
            {
                float v = _smoothed[b] * 0.72f;
                if (v < 0.002f) v = 0f;
                _smoothed[b] = v;
                _latest[b] = v;
                if (v > maxActive) maxActive = v;
            }
            _agcPeak = MathF.Max(AgcFloor, _agcPeak * 0.992f + 0.14f * 0.008f);

            if (maxActive <= 0f)
            {
                if (_sentSilenceFrame)
                {
                    shouldEmit = false;
                    return;
                }
                _sentSilenceFrame = true;
                shouldEmit = true;
                return;
            }

            _sentSilenceFrame = false;
            shouldEmit = true;
            return;
        }

        _sentSilenceFrame = false;

        // Forward FFT (NAudio already divides by FftSize on forward FFT!)
        FastFourierTransform.FFT(true, FftLog2, _fftBuf);

        float framePeak = 0f;
        for (int b = 0; b < BandCount; b++)
        {
            int b0 = _bandStartBin[b];
            int b1 = _bandEndBin[b];
            int count = b1 - b0 + 1;

            double binSumSq = 0.0;
            float binMax = 0f;
            for (int k = b0; k <= b1; k++)
            {
                float re = _fftBuf[k].X;
                float im = _fftBuf[k].Y;
                float mag = MathF.Sqrt(re * re + im * im) * 2f; // single-sided normalized amplitude
                binSumSq += mag * mag;
                if (mag > binMax) binMax = mag;
            }

            float binRms = MathF.Sqrt((float)(binSumSq / Math.Max(1, count)));
            float energy = (0.62f * binRms + 0.38f * binMax) * BandTilt[b];
            float logE = MathF.Log10(1f + energy * 45f);
            _rawBands[b] = logE;
            if (logE > framePeak) framePeak = logE;
        }

        // Smooth Auto-Gain Control (fast rise so drops don't clip flat, gentle decay so quiet tracks pop)
        if (framePeak > _agcPeak)
            _agcPeak = _agcPeak * 0.82f + framePeak * 0.18f;
        else
            _agcPeak = MathF.Max(AgcFloor, _agcPeak * 0.993f);

        float normDiv = MathF.Max(AgcFloor, _agcPeak * 1.06f);
        for (int b = 0; b < BandCount; b++)
        {
            float n = Math.Clamp(_rawBands[b] / normDiv, 0f, 1f);
            _rawBands[b] = MathF.Pow(n, 1.18f);
        }

        // Light 3-tap spatial smoothing [0.12, 0.76, 0.12]
        for (int b = 0; b < BandCount; b++)
        {
            float left = b > 0 ? _rawBands[b - 1] : _rawBands[b];
            float center = _rawBands[b];
            float right = b < BandCount - 1 ? _rawBands[b + 1] : _rawBands[b];
            _spatial[b] = left * 0.12f + center * 0.76f + right * 0.12f;
        }

        // Fast attack / controlled release smoothing
        for (int b = 0; b < BandCount; b++)
        {
            float target = _spatial[b];
            float cur = _smoothed[b];
            float next = target > cur
                ? (cur * 0.22f + target * 0.78f)
                : (cur * 0.58f + target * 0.42f);
            if (next < 0.002f) next = 0f;
            _smoothed[b] = next;
            _latest[b] = next;
        }

        shouldEmit = true;
    }

    public void Dispose()
    {
        Stop();
    }
}
