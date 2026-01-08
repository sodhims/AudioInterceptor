using System.Runtime.CompilerServices;

namespace AudioInterceptor.Analysis;

/// <summary>
/// Thread-safe ring buffer for audio analysis.
/// Stores mono float samples at a fixed sample rate (22050 Hz).
/// </summary>
public sealed class AnalysisRingBuffer
{
    /// <summary>
    /// Analysis format sample rate (22050 Hz for fingerprinting).
    /// </summary>
    public const int AnalysisSampleRate = 22050;

    private readonly float[] _buffer;
    private readonly int _capacity;
    private readonly object _lock = new();

    private int _writePos;
    private int _sampleCount; // Actual samples written (up to capacity)

    /// <summary>
    /// Create a ring buffer that holds the specified duration of audio.
    /// </summary>
    /// <param name="durationSeconds">Buffer duration in seconds (default: 10).</param>
    public AnalysisRingBuffer(float durationSeconds = 10f)
    {
        _capacity = (int)(durationSeconds * AnalysisSampleRate);
        _buffer = new float[_capacity];
    }

    /// <summary>
    /// Total capacity in samples.
    /// </summary>
    public int Capacity => _capacity;

    /// <summary>
    /// Current number of samples available (up to capacity).
    /// </summary>
    public int SampleCount
    {
        get { lock (_lock) return _sampleCount; }
    }

    /// <summary>
    /// Duration in seconds currently available.
    /// </summary>
    public float AvailableDurationSeconds => SampleCount / (float)AnalysisSampleRate;

    /// <summary>
    /// Write samples to the ring buffer (already converted to analysis format).
    /// </summary>
    /// <param name="samples">Mono float samples at 22050 Hz.</param>
    public void Write(float[] samples)
    {
        if (samples.Length == 0) return;

        lock (_lock)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                _buffer[_writePos] = samples[i];
                _writePos = (_writePos + 1) % _capacity;
            }

            _sampleCount = Math.Min(_sampleCount + samples.Length, _capacity);
        }
    }

    /// <summary>
    /// Write samples with resampling from source sample rate.
    /// Uses simple linear interpolation for resampling.
    /// </summary>
    /// <param name="samples">Mono float samples at source rate.</param>
    /// <param name="sourceSampleRate">Source sample rate.</param>
    public void WriteResampled(float[] samples, int sourceSampleRate)
    {
        if (samples.Length == 0) return;

        if (sourceSampleRate == AnalysisSampleRate)
        {
            Write(samples);
            return;
        }

        // Resample to analysis rate using linear interpolation
        float ratio = (float)sourceSampleRate / AnalysisSampleRate;
        int outputLength = (int)(samples.Length / ratio);

        if (outputLength == 0) return;

        var resampled = new float[outputLength];
        for (int i = 0; i < outputLength; i++)
        {
            float srcIndex = i * ratio;
            int srcIndexInt = (int)srcIndex;
            float frac = srcIndex - srcIndexInt;

            if (srcIndexInt + 1 < samples.Length)
            {
                // Linear interpolation
                resampled[i] = samples[srcIndexInt] * (1 - frac) + samples[srcIndexInt + 1] * frac;
            }
            else if (srcIndexInt < samples.Length)
            {
                resampled[i] = samples[srcIndexInt];
            }
        }

        Write(resampled);
    }

    /// <summary>
    /// Get the latest N seconds of audio as a float array.
    /// </summary>
    /// <param name="durationSeconds">Duration to retrieve.</param>
    /// <returns>Float array of mono samples, or empty if not enough data.</returns>
    public float[] GetLatestSnippet(float durationSeconds)
    {
        int requestedSamples = (int)(durationSeconds * AnalysisSampleRate);

        lock (_lock)
        {
            int availableSamples = Math.Min(requestedSamples, _sampleCount);
            if (availableSamples == 0) return Array.Empty<float>();

            var result = new float[availableSamples];

            // Calculate start position (going backwards from write position)
            int startPos = (_writePos - availableSamples + _capacity) % _capacity;

            // Copy in correct order
            for (int i = 0; i < availableSamples; i++)
            {
                result[i] = _buffer[(startPos + i) % _capacity];
            }

            return result;
        }
    }

    /// <summary>
    /// Get the latest N seconds of audio as 16-bit PCM bytes.
    /// </summary>
    /// <param name="durationSeconds">Duration to retrieve.</param>
    /// <returns>Byte array of 16-bit PCM samples (little-endian).</returns>
    public byte[] GetLatestSnippetPcm16(float durationSeconds)
    {
        var floats = GetLatestSnippet(durationSeconds);
        if (floats.Length == 0) return Array.Empty<byte>();

        var bytes = new byte[floats.Length * 2];
        for (int i = 0; i < floats.Length; i++)
        {
            // Clamp and convert to 16-bit PCM
            float sample = Math.Clamp(floats[i], -1f, 1f);
            short pcmSample = (short)(sample * 32767);
            bytes[i * 2] = (byte)(pcmSample & 0xFF);
            bytes[i * 2 + 1] = (byte)((pcmSample >> 8) & 0xFF);
        }

        return bytes;
    }

    /// <summary>
    /// Clear the buffer.
    /// </summary>
    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_buffer);
            _writePos = 0;
            _sampleCount = 0;
        }
    }
}
