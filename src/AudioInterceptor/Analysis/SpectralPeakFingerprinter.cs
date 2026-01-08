using System.Numerics;

namespace AudioInterceptor.Analysis;

/// <summary>
/// A spectral peak hash entry for fingerprinting.
///
/// Hash Format (32-bit):
/// - Bits 0-9:   Anchor frequency bin (0-1023)
/// - Bits 10-19: Target frequency bin (0-1023)
/// - Bits 20-31: Delta time in frames (0-4095)
///
/// This creates a hash from pairs of spectral peaks within a target zone,
/// similar to the Shazam algorithm.
/// </summary>
public readonly struct PeakHash : IEquatable<PeakHash>
{
    public readonly uint Hash;
    public readonly int AnchorTime; // Frame index of anchor peak

    public PeakHash(uint hash, int anchorTime)
    {
        Hash = hash;
        AnchorTime = anchorTime;
    }

    public static uint ComputeHash(int freq1, int freq2, int deltaTime)
    {
        // Pack into 32 bits: f1(10) | f2(10) | dt(12)
        uint f1 = (uint)(freq1 & 0x3FF);
        uint f2 = (uint)(freq2 & 0x3FF);
        uint dt = (uint)(deltaTime & 0xFFF);
        return (f1) | (f2 << 10) | (dt << 20);
    }

    public bool Equals(PeakHash other) => Hash == other.Hash && AnchorTime == other.AnchorTime;
    public override bool Equals(object? obj) => obj is PeakHash other && Equals(other);
    public override int GetHashCode() => (int)Hash;
}

/// <summary>
/// Represents a spectral peak in the spectrogram.
/// </summary>
public readonly struct SpectralPeak
{
    public readonly int Time;      // Frame index
    public readonly int Frequency; // Frequency bin
    public readonly float Magnitude;

    public SpectralPeak(int time, int frequency, float magnitude)
    {
        Time = time;
        Frequency = frequency;
        Magnitude = magnitude;
    }
}

/// <summary>
/// A track's fingerprint consisting of all its hashes.
/// </summary>
public class TrackFingerprint
{
    public string TrackId { get; init; } = string.Empty;
    public string? SourceFile { get; init; }
    public TimeSpan Duration { get; init; }

    // Hash -> list of anchor times where this hash occurs
    public Dictionary<uint, List<int>> HashTable { get; } = new();

    public int TotalHashes { get; set; }
}

/// <summary>
/// Shazam-like spectral peak fingerprinter.
///
/// Algorithm Overview:
/// 1. Compute STFT (Short-Time Fourier Transform) of audio
/// 2. Find local maxima (peaks) in the log-magnitude spectrogram
/// 3. For each peak (anchor), pair with nearby peaks in a "target zone"
/// 4. Create hash from (anchor_freq, target_freq, time_delta)
/// 5. Store hashes with their anchor times for matching
///
/// Matching:
/// 1. Compute hashes for the query snippet
/// 2. Look up each hash in the database
/// 3. For matching hashes, compute time offset (db_anchor_time - query_anchor_time)
/// 4. Count votes for each (track, offset) pair
/// 5. Track with most consistent offset votes wins
/// </summary>
public class SpectralPeakFingerprinter
{
    // STFT parameters
    public const int SampleRate = 22050;    // Analysis sample rate
    public const int FftSize = 2048;        // ~93ms window at 22050Hz
    public const int HopSize = 512;         // ~23ms hop, 75% overlap

    // Peak detection parameters
    private const int PeakNeighborhoodTime = 3;   // Frames to check for local max
    private const int PeakNeighborhoodFreq = 5;   // Bins to check for local max
    private const float PeakMinMagnitude = -60f;  // dB threshold for peaks

    // Target zone parameters (for pairing peaks)
    private const int TargetZoneTimeMin = 1;      // Min frames ahead for target
    private const int TargetZoneTimeMax = 63;     // Max frames ahead (~1.5s)
    private const int TargetZoneFreqRange = 128;  // Frequency bin range

    // Max peaks per frame to limit processing
    private const int MaxPeaksPerFrame = 5;

    private readonly float[] _window;

    public SpectralPeakFingerprinter()
    {
        _window = CreateHannWindow(FftSize);
    }

    /// <summary>
    /// Generate a fingerprint from audio samples.
    /// </summary>
    /// <param name="samples">Mono float samples at SampleRate (22050 Hz).</param>
    /// <param name="trackId">Unique identifier for this track.</param>
    /// <param name="sourceFile">Optional source file path.</param>
    public TrackFingerprint Fingerprint(float[] samples, string trackId, string? sourceFile = null)
    {
        var fingerprint = new TrackFingerprint
        {
            TrackId = trackId,
            SourceFile = sourceFile,
            Duration = TimeSpan.FromSeconds((double)samples.Length / SampleRate)
        };

        // Step 1: Compute spectrogram
        var spectrogram = ComputeSpectrogram(samples);
        if (spectrogram.Count == 0) return fingerprint;

        // Step 2: Find peaks
        var peaks = FindPeaks(spectrogram);
        if (peaks.Count == 0) return fingerprint;

        // Step 3: Generate hashes from peak pairs
        var hashes = GenerateHashes(peaks);

        // Step 4: Build hash table
        foreach (var hash in hashes)
        {
            if (!fingerprint.HashTable.TryGetValue(hash.Hash, out var times))
            {
                times = new List<int>();
                fingerprint.HashTable[hash.Hash] = times;
            }
            times.Add(hash.AnchorTime);
        }

        fingerprint.TotalHashes = hashes.Count;
        return fingerprint;
    }

    /// <summary>
    /// Generate hashes from a query snippet (for matching).
    /// </summary>
    public List<PeakHash> FingerprintQuery(float[] samples)
    {
        var spectrogram = ComputeSpectrogram(samples);
        if (spectrogram.Count == 0) return new List<PeakHash>();

        var peaks = FindPeaks(spectrogram);
        if (peaks.Count == 0) return new List<PeakHash>();

        return GenerateHashes(peaks);
    }

    /// <summary>
    /// Compute log-magnitude spectrogram.
    /// </summary>
    private List<float[]> ComputeSpectrogram(float[] samples)
    {
        var spectrogram = new List<float[]>();
        int numBins = FftSize / 2;

        for (int i = 0; i + FftSize <= samples.Length; i += HopSize)
        {
            // Apply window and compute FFT
            var complex = new Complex[FftSize];
            for (int j = 0; j < FftSize; j++)
            {
                complex[j] = new Complex(samples[i + j] * _window[j], 0);
            }

            FFT(complex);

            // Compute log magnitude
            var frame = new float[numBins];
            for (int j = 0; j < numBins; j++)
            {
                double mag = complex[j].Magnitude;
                // Convert to dB, with floor
                frame[j] = (float)(20 * Math.Log10(Math.Max(mag, 1e-10)));
            }

            spectrogram.Add(frame);
        }

        return spectrogram;
    }

    /// <summary>
    /// Find local maxima (peaks) in the spectrogram.
    /// </summary>
    private List<SpectralPeak> FindPeaks(List<float[]> spectrogram)
    {
        var allPeaks = new List<SpectralPeak>();
        int numFrames = spectrogram.Count;
        if (numFrames == 0) return allPeaks;

        int numBins = spectrogram[0].Length;

        for (int t = PeakNeighborhoodTime; t < numFrames - PeakNeighborhoodTime; t++)
        {
            var framePeaks = new List<SpectralPeak>();

            for (int f = PeakNeighborhoodFreq; f < numBins - PeakNeighborhoodFreq; f++)
            {
                float value = spectrogram[t][f];

                // Skip if below threshold
                if (value < PeakMinMagnitude) continue;

                // Check if local maximum
                bool isMax = true;
                for (int dt = -PeakNeighborhoodTime; dt <= PeakNeighborhoodTime && isMax; dt++)
                {
                    for (int df = -PeakNeighborhoodFreq; df <= PeakNeighborhoodFreq && isMax; df++)
                    {
                        if (dt == 0 && df == 0) continue;
                        if (spectrogram[t + dt][f + df] >= value)
                        {
                            isMax = false;
                        }
                    }
                }

                if (isMax)
                {
                    framePeaks.Add(new SpectralPeak(t, f, value));
                }
            }

            // Keep only top peaks per frame
            framePeaks.Sort((a, b) => b.Magnitude.CompareTo(a.Magnitude));
            for (int i = 0; i < Math.Min(framePeaks.Count, MaxPeaksPerFrame); i++)
            {
                allPeaks.Add(framePeaks[i]);
            }
        }

        // Sort by time for hash generation
        allPeaks.Sort((a, b) => a.Time.CompareTo(b.Time));
        return allPeaks;
    }

    /// <summary>
    /// Generate hashes by pairing peaks within target zones.
    /// </summary>
    private List<PeakHash> GenerateHashes(List<SpectralPeak> peaks)
    {
        var hashes = new List<PeakHash>();

        for (int i = 0; i < peaks.Count; i++)
        {
            var anchor = peaks[i];

            // Find targets in the target zone
            for (int j = i + 1; j < peaks.Count; j++)
            {
                var target = peaks[j];
                int deltaTime = target.Time - anchor.Time;

                // Check time bounds
                if (deltaTime < TargetZoneTimeMin) continue;
                if (deltaTime > TargetZoneTimeMax) break; // Peaks are sorted by time

                // Check frequency bounds
                int deltaFreq = Math.Abs(target.Frequency - anchor.Frequency);
                if (deltaFreq > TargetZoneFreqRange) continue;

                // Create hash
                uint hash = PeakHash.ComputeHash(anchor.Frequency, target.Frequency, deltaTime);
                hashes.Add(new PeakHash(hash, anchor.Time));
            }
        }

        return hashes;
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

    /// <summary>
    /// Cooley-Tukey FFT implementation.
    /// </summary>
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
