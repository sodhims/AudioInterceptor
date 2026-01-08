using System.Numerics;

namespace AudioInterceptor.Analysis;

/// <summary>
/// Audio quality metrics for gating and filtering.
/// </summary>
public class AudioQualityMetrics
{
    /// <summary>
    /// Root Mean Square level (0-1 range for normalized audio).
    /// </summary>
    public float RmsLevel { get; init; }

    /// <summary>
    /// RMS level in decibels (dBFS).
    /// </summary>
    public float RmsDb { get; init; }

    /// <summary>
    /// Peak level (0-1 range).
    /// </summary>
    public float PeakLevel { get; init; }

    /// <summary>
    /// Spectral flatness (0-1). Higher = more noise-like, Lower = more tonal.
    /// Music typically has lower spectral flatness than speech or noise.
    /// </summary>
    public float SpectralFlatness { get; init; }

    /// <summary>
    /// Harmonic ratio (0-1). Higher = more harmonic content.
    /// Music typically has higher harmonic content than speech.
    /// </summary>
    public float HarmonicRatio { get; init; }

    /// <summary>
    /// Spectral centroid in Hz. Higher = brighter sound.
    /// </summary>
    public float SpectralCentroid { get; init; }

    /// <summary>
    /// Zero crossing rate (crossings per second).
    /// Speech has higher ZCR than music.
    /// </summary>
    public float ZeroCrossingRate { get; init; }

    /// <summary>
    /// Estimated "music-likeness" score (0-1).
    /// Combines multiple heuristics.
    /// </summary>
    public float MusicLikeness { get; init; }

    /// <summary>
    /// Whether the audio passes the minimum level gate.
    /// </summary>
    public bool PassesGate { get; init; }

    /// <summary>
    /// Whether the audio is likely music (vs speech/noise).
    /// </summary>
    public bool IsLikelyMusic { get; init; }

    public override string ToString()
    {
        return $"RMS={RmsDb:F1}dB, Flatness={SpectralFlatness:F2}, " +
               $"Harmonic={HarmonicRatio:F2}, Music={MusicLikeness:F2}";
    }
}

/// <summary>
/// Configuration for audio quality analysis.
/// </summary>
public class AudioQualityConfig
{
    /// <summary>
    /// Minimum RMS level in dB to pass gate. Default: -40 dBFS.
    /// </summary>
    public float MinRmsDb { get; set; } = -40f;

    /// <summary>
    /// Maximum spectral flatness for music (0-1). Default: 0.5.
    /// Higher values = more permissive (allows noisier audio).
    /// </summary>
    public float MaxSpectralFlatness { get; set; } = 0.5f;

    /// <summary>
    /// Minimum harmonic ratio for music (0-1). Default: 0.3.
    /// Lower values = more permissive.
    /// </summary>
    public float MinHarmonicRatio { get; set; } = 0.3f;

    /// <summary>
    /// Minimum music-likeness score to accept (0-1). Default: 0.4.
    /// </summary>
    public float MinMusicLikeness { get; set; } = 0.4f;

    /// <summary>
    /// Maximum zero crossing rate for music (crossings/sec). Default: 3000.
    /// Speech typically has 1000-3000+ crossings/sec.
    /// </summary>
    public float MaxZeroCrossingRate { get; set; } = 3000f;

    /// <summary>
    /// Whether to enforce music-likeness check.
    /// </summary>
    public bool EnforceMusicLikeness { get; set; } = true;
}

/// <summary>
/// Analyzes audio quality metrics for gating and music detection.
/// </summary>
public class AudioQualityAnalyzer
{
    private const int FftSize = 2048;
    private readonly float[] _window;
    private readonly AudioQualityConfig _config;

    public AudioQualityAnalyzer(AudioQualityConfig? config = null)
    {
        _config = config ?? new AudioQualityConfig();
        _window = CreateHannWindow(FftSize);
    }

    /// <summary>
    /// Configuration for this analyzer.
    /// </summary>
    public AudioQualityConfig Config => _config;

    /// <summary>
    /// Analyze audio samples and return quality metrics.
    /// </summary>
    /// <param name="samples">Mono float samples.</param>
    /// <param name="sampleRate">Sample rate in Hz.</param>
    public AudioQualityMetrics Analyze(float[] samples, int sampleRate = 22050)
    {
        if (samples.Length == 0)
        {
            return new AudioQualityMetrics
            {
                PassesGate = false,
                IsLikelyMusic = false
            };
        }

        // Calculate RMS
        float rms = CalculateRms(samples);
        float rmsDb = 20 * (float)Math.Log10(Math.Max(rms, 1e-10));
        float peak = samples.Max(Math.Abs);

        // Calculate zero crossing rate
        float zcr = CalculateZeroCrossingRate(samples, sampleRate);

        // Calculate spectral features
        var (spectralFlatness, spectralCentroid) = CalculateSpectralFeatures(samples, sampleRate);

        // Calculate harmonic ratio
        float harmonicRatio = CalculateHarmonicRatio(samples, sampleRate);

        // Calculate music-likeness score
        float musicLikeness = CalculateMusicLikeness(
            spectralFlatness, harmonicRatio, zcr, rmsDb);

        // Determine if passes gate
        bool passesGate = rmsDb >= _config.MinRmsDb;

        // Determine if likely music
        bool isLikelyMusic = !_config.EnforceMusicLikeness ||
            (musicLikeness >= _config.MinMusicLikeness &&
             spectralFlatness <= _config.MaxSpectralFlatness);

        return new AudioQualityMetrics
        {
            RmsLevel = rms,
            RmsDb = rmsDb,
            PeakLevel = peak,
            SpectralFlatness = spectralFlatness,
            HarmonicRatio = harmonicRatio,
            SpectralCentroid = spectralCentroid,
            ZeroCrossingRate = zcr,
            MusicLikeness = musicLikeness,
            PassesGate = passesGate,
            IsLikelyMusic = isLikelyMusic
        };
    }

    /// <summary>
    /// Quick gate check - just RMS level.
    /// </summary>
    public bool PassesGate(float[] samples)
    {
        float rms = CalculateRms(samples);
        float rmsDb = 20 * (float)Math.Log10(Math.Max(rms, 1e-10));
        return rmsDb >= _config.MinRmsDb;
    }

    private static float CalculateRms(float[] samples)
    {
        if (samples.Length == 0) return 0;

        double sum = 0;
        foreach (var s in samples)
        {
            sum += s * s;
        }
        return (float)Math.Sqrt(sum / samples.Length);
    }

    private static float CalculateZeroCrossingRate(float[] samples, int sampleRate)
    {
        if (samples.Length < 2) return 0;

        int crossings = 0;
        for (int i = 1; i < samples.Length; i++)
        {
            if ((samples[i] >= 0 && samples[i - 1] < 0) ||
                (samples[i] < 0 && samples[i - 1] >= 0))
            {
                crossings++;
            }
        }

        float durationSeconds = (float)samples.Length / sampleRate;
        return crossings / durationSeconds;
    }

    private (float flatness, float centroid) CalculateSpectralFeatures(float[] samples, int sampleRate)
    {
        if (samples.Length < FftSize)
        {
            return (0.5f, 0);
        }

        // Use middle portion of samples
        int startOffset = (samples.Length - FftSize) / 2;
        var complex = new Complex[FftSize];

        for (int i = 0; i < FftSize; i++)
        {
            complex[i] = new Complex(samples[startOffset + i] * _window[i], 0);
        }

        FFT(complex);

        // Compute magnitude spectrum (first half)
        int numBins = FftSize / 2;
        var magnitudes = new float[numBins];
        float sumMag = 0;

        for (int i = 1; i < numBins; i++) // Skip DC
        {
            magnitudes[i] = (float)complex[i].Magnitude;
            sumMag += magnitudes[i];
        }

        if (sumMag < 1e-10) return (0.5f, 0);

        // Spectral flatness = geometric mean / arithmetic mean
        double logSum = 0;
        int validBins = 0;
        for (int i = 1; i < numBins; i++)
        {
            if (magnitudes[i] > 1e-10)
            {
                logSum += Math.Log(magnitudes[i]);
                validBins++;
            }
        }

        float geometricMean = validBins > 0
            ? (float)Math.Exp(logSum / validBins)
            : 0;
        float arithmeticMean = sumMag / (numBins - 1);
        float flatness = arithmeticMean > 1e-10
            ? Math.Clamp(geometricMean / arithmeticMean, 0, 1)
            : 0.5f;

        // Spectral centroid
        float weightedSum = 0;
        float binWidth = (float)sampleRate / FftSize;
        for (int i = 1; i < numBins; i++)
        {
            weightedSum += i * binWidth * magnitudes[i];
        }
        float centroid = weightedSum / sumMag;

        return (flatness, centroid);
    }

    private float CalculateHarmonicRatio(float[] samples, int sampleRate)
    {
        if (samples.Length < FftSize * 2)
        {
            return 0.5f;
        }

        // Compute autocorrelation to find fundamental frequency
        int maxLag = sampleRate / 50; // Min 50 Hz
        int minLag = sampleRate / 500; // Max 500 Hz

        if (maxLag >= samples.Length / 2) maxLag = samples.Length / 2 - 1;
        if (minLag < 1) minLag = 1;

        float maxCorr = 0;
        int bestLag = 0;

        // Normalized autocorrelation
        float energy = 0;
        for (int i = 0; i < samples.Length / 2; i++)
        {
            energy += samples[i] * samples[i];
        }

        if (energy < 1e-10) return 0;

        for (int lag = minLag; lag <= maxLag; lag++)
        {
            float corr = 0;
            for (int i = 0; i < samples.Length / 2; i++)
            {
                if (i + lag < samples.Length)
                {
                    corr += samples[i] * samples[i + lag];
                }
            }
            corr /= energy;

            if (corr > maxCorr)
            {
                maxCorr = corr;
                bestLag = lag;
            }
        }

        // Harmonic ratio is the peak autocorrelation value
        // Higher = more periodic/harmonic
        return Math.Clamp(maxCorr, 0, 1);
    }

    private float CalculateMusicLikeness(
        float spectralFlatness,
        float harmonicRatio,
        float zeroCrossingRate,
        float rmsDb)
    {
        // Music typically has:
        // - Lower spectral flatness (more tonal, less noise-like)
        // - Higher harmonic ratio (more periodic)
        // - Moderate zero crossing rate
        // - Reasonable volume

        // Score each component (0-1)
        float flatnessScore = 1 - spectralFlatness; // Lower is better
        float harmonicScore = harmonicRatio;
        float zcrScore = zeroCrossingRate < _config.MaxZeroCrossingRate
            ? 1 - (zeroCrossingRate / _config.MaxZeroCrossingRate) * 0.5f
            : 0.5f * (_config.MaxZeroCrossingRate / zeroCrossingRate);
        float levelScore = rmsDb > -20 ? 1 :
                          rmsDb > -40 ? (rmsDb + 40) / 20 :
                          0;

        // Weighted combination
        float score = flatnessScore * 0.3f +
                     harmonicScore * 0.4f +
                     zcrScore * 0.2f +
                     levelScore * 0.1f;

        return Math.Clamp(score, 0, 1);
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

    private static void FFT(Complex[] data)
    {
        int n = data.Length;
        if (n <= 1) return;

        int bits = (int)Math.Log2(n);
        for (int i = 0; i < n; i++)
        {
            int j = ReverseBits(i, bits);
            if (j > i)
            {
                (data[i], data[j]) = (data[j], data[i]);
            }
        }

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
