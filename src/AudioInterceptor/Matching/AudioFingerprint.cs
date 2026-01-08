using System.Numerics;

namespace AudioInterceptor.Matching;

/// <summary>
/// Represents an audio fingerprint computed from spectral features.
/// Uses a simplified chromaprint-like approach with spectral magnitude vectors.
/// </summary>
public class AudioFingerprint
{
    /// <summary>
    /// The fingerprint data as a series of spectral feature vectors.
    /// Each vector represents a time slice of the audio.
    /// </summary>
    public List<float[]> SpectralFrames { get; } = new();

    /// <summary>
    /// Sample rate used when generating this fingerprint.
    /// </summary>
    public int SampleRate { get; init; }

    /// <summary>
    /// FFT size used for spectral analysis.
    /// </summary>
    public int FftSize { get; init; }

    /// <summary>
    /// Hop size (samples between frames).
    /// </summary>
    public int HopSize { get; init; }

    /// <summary>
    /// Duration of audio this fingerprint represents.
    /// </summary>
    public TimeSpan Duration => TimeSpan.FromSeconds(
        (double)(SpectralFrames.Count * HopSize) / SampleRate);

    /// <summary>
    /// Source file path (if applicable).
    /// </summary>
    public string? SourceFile { get; init; }

    /// <summary>
    /// Associated mapping ID for replacement lookup.
    /// </summary>
    public string? MappingId { get; init; }
}

/// <summary>
/// Computes audio fingerprints using FFT-based spectral analysis.
/// </summary>
public class FingerprintGenerator
{
    private const int DefaultFftSize = 2048;
    private const int DefaultHopSize = 512;
    private const int NumBands = 32; // Number of frequency bands to use

    private readonly int _fftSize;
    private readonly int _hopSize;
    private readonly float[] _window;
    private readonly int[] _bandBoundaries;

    public FingerprintGenerator(int fftSize = DefaultFftSize, int hopSize = DefaultHopSize)
    {
        _fftSize = fftSize;
        _hopSize = hopSize;
        _window = CreateHannWindow(fftSize);
        _bandBoundaries = CreateLogBandBoundaries(fftSize / 2, NumBands);
    }

    /// <summary>
    /// Generate fingerprint from audio samples.
    /// </summary>
    /// <param name="samples">Mono float samples normalized to -1..1.</param>
    /// <param name="sampleRate">Sample rate of the audio.</param>
    /// <param name="sourceFile">Optional source file path.</param>
    /// <param name="mappingId">Optional mapping ID.</param>
    public AudioFingerprint Generate(float[] samples, int sampleRate,
        string? sourceFile = null, string? mappingId = null)
    {
        var fingerprint = new AudioFingerprint
        {
            SampleRate = sampleRate,
            FftSize = _fftSize,
            HopSize = _hopSize,
            SourceFile = sourceFile,
            MappingId = mappingId
        };

        // Process audio in overlapping frames
        for (int i = 0; i + _fftSize <= samples.Length; i += _hopSize)
        {
            var frame = ExtractFrame(samples, i);
            var spectrum = ComputeSpectrum(frame);
            var bands = ComputeBandEnergies(spectrum);

            fingerprint.SpectralFrames.Add(bands);
        }

        return fingerprint;
    }

    /// <summary>
    /// Generate fingerprint from a subset of samples (for sliding window matching).
    /// </summary>
    public float[][] GenerateFrames(float[] samples, int sampleRate)
    {
        var frames = new List<float[]>();

        for (int i = 0; i + _fftSize <= samples.Length; i += _hopSize)
        {
            var frame = ExtractFrame(samples, i);
            var spectrum = ComputeSpectrum(frame);
            var bands = ComputeBandEnergies(spectrum);
            frames.Add(bands);
        }

        return frames.ToArray();
    }

    private float[] ExtractFrame(float[] samples, int offset)
    {
        var frame = new float[_fftSize];
        for (int i = 0; i < _fftSize && offset + i < samples.Length; i++)
        {
            frame[i] = samples[offset + i] * _window[i];
        }
        return frame;
    }

    private float[] ComputeSpectrum(float[] frame)
    {
        // Convert to complex for FFT
        var complex = new Complex[_fftSize];
        for (int i = 0; i < _fftSize; i++)
        {
            complex[i] = new Complex(frame[i], 0);
        }

        // In-place FFT
        FFT(complex);

        // Compute magnitude spectrum (only first half)
        var spectrum = new float[_fftSize / 2];
        for (int i = 0; i < spectrum.Length; i++)
        {
            spectrum[i] = (float)complex[i].Magnitude;
        }

        return spectrum;
    }

    private float[] ComputeBandEnergies(float[] spectrum)
    {
        var bands = new float[NumBands];

        for (int b = 0; b < NumBands - 1; b++)
        {
            int start = _bandBoundaries[b];
            int end = _bandBoundaries[b + 1];

            float energy = 0;
            for (int i = start; i < end && i < spectrum.Length; i++)
            {
                energy += spectrum[i] * spectrum[i];
            }

            // Log scale for better perceptual matching
            bands[b] = (float)Math.Log10(1 + energy);
        }

        // Normalize the band vector
        float norm = 0;
        foreach (var b in bands) norm += b * b;
        norm = (float)Math.Sqrt(norm);

        if (norm > 0.0001f)
        {
            for (int i = 0; i < bands.Length; i++)
                bands[i] /= norm;
        }

        return bands;
    }

    private static float[] CreateHannWindow(int size)
    {
        var window = new float[size];
        for (int i = 0; i < size; i++)
        {
            window[i] = 0.5f * (1 - (float)Math.Cos(2 * Math.PI * i / (size - 1)));
        }
        return window;
    }

    private static int[] CreateLogBandBoundaries(int spectrumSize, int numBands)
    {
        var boundaries = new int[numBands + 1];
        double minFreq = 1;
        double maxFreq = spectrumSize;

        for (int i = 0; i <= numBands; i++)
        {
            double frac = (double)i / numBands;
            boundaries[i] = (int)(minFreq * Math.Pow(maxFreq / minFreq, frac));
        }

        return boundaries;
    }

    /// <summary>
    /// Simple Cooley-Tukey FFT implementation.
    /// </summary>
    private static void FFT(Complex[] data)
    {
        int n = data.Length;
        if (n <= 1) return;

        // Bit-reversal permutation
        int bits = (int)Math.Log2(n);
        for (int i = 0; i < n; i++)
        {
            int j = ReverseBits(i, bits);
            if (j > i)
            {
                (data[i], data[j]) = (data[j], data[i]);
            }
        }

        // Cooley-Tukey iterative FFT
        for (int len = 2; len <= n; len *= 2)
        {
            double angle = -2 * Math.PI / len;
            var wlen = new Complex(Math.Cos(angle), Math.Sin(angle));

            for (int i = 0; i < n; i += len)
            {
                Complex w = Complex.One;
                for (int j = 0; j < len / 2; j++)
                {
                    var u = data[i + j];
                    var v = data[i + j + len / 2] * w;
                    data[i + j] = u + v;
                    data[i + j + len / 2] = u - v;
                    w *= wlen;
                }
            }
        }
    }

    private static int ReverseBits(int num, int bits)
    {
        int result = 0;
        for (int i = 0; i < bits; i++)
        {
            result = (result << 1) | (num & 1);
            num >>= 1;
        }
        return result;
    }
}
