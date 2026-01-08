namespace AudioInterceptor.Matching;

/// <summary>
/// Result of a fingerprint matching operation.
/// </summary>
public class MatchResult
{
    /// <summary>
    /// Whether a match was found above threshold.
    /// </summary>
    public bool IsMatch { get; init; }

    /// <summary>
    /// The mapping ID of the matched fingerprint.
    /// </summary>
    public string? MatchedMappingId { get; init; }

    /// <summary>
    /// Confidence score (0-1).
    /// </summary>
    public float Confidence { get; init; }

    /// <summary>
    /// Best offset position in the reference fingerprint.
    /// </summary>
    public int BestOffset { get; init; }

    public static MatchResult NoMatch => new() { IsMatch = false, Confidence = 0 };
}

/// <summary>
/// Matches live audio against fingerprint database using cross-correlation.
/// </summary>
public class AudioMatcher
{
    private readonly FingerprintDatabase _database;
    private readonly FingerprintGenerator _generator;
    private readonly float _threshold;
    private readonly int _windowFrames;

    // Sliding window buffer for incoming audio
    private readonly List<float> _sampleBuffer = new();
    private readonly object _bufferLock = new();

    private int _targetSampleRate = 44100;
    private int _consecutiveMatches;
    private string? _lastMatchedId;

    /// <summary>
    /// Fired when a match is detected.
    /// </summary>
    public event EventHandler<MatchResult>? MatchDetected;

    /// <summary>
    /// Fired when a previous match is no longer detected.
    /// </summary>
    public event EventHandler? MatchLost;

    /// <summary>
    /// Currently matched mapping ID (null if no active match).
    /// </summary>
    public string? CurrentMatchId => _lastMatchedId;

    public AudioMatcher(FingerprintDatabase database, float threshold = 0.65f,
        float windowSeconds = 3.0f, int minConsecutiveMatches = 2)
    {
        _database = database;
        _generator = new FingerprintGenerator();
        _threshold = threshold;
        _windowFrames = (int)(windowSeconds * _targetSampleRate / 512); // 512 = hop size
    }

    /// <summary>
    /// Set the sample rate for incoming audio.
    /// </summary>
    public void SetSampleRate(int sampleRate)
    {
        _targetSampleRate = sampleRate;
    }

    /// <summary>
    /// Add samples to the matching buffer and run detection.
    /// </summary>
    /// <param name="samples">Mono float samples.</param>
    public void AddSamples(float[] samples)
    {
        lock (_bufferLock)
        {
            _sampleBuffer.AddRange(samples);

            // Keep buffer at reasonable size (5 seconds max)
            int maxSamples = _targetSampleRate * 5;
            if (_sampleBuffer.Count > maxSamples)
            {
                _sampleBuffer.RemoveRange(0, _sampleBuffer.Count - maxSamples);
            }
        }
    }

    /// <summary>
    /// Run matching against the current buffer.
    /// </summary>
    public MatchResult RunMatch()
    {
        float[] samples;
        lock (_bufferLock)
        {
            if (_sampleBuffer.Count < _targetSampleRate) // Need at least 1 second
                return MatchResult.NoMatch;

            samples = _sampleBuffer.ToArray();
        }

        // Generate fingerprint frames for the buffer
        var liveFrames = _generator.GenerateFrames(samples, _targetSampleRate);

        if (liveFrames.Length < 5) // Need enough frames
            return MatchResult.NoMatch;

        // Compare against all fingerprints in database
        MatchResult bestMatch = MatchResult.NoMatch;

        foreach (var fingerprint in _database.Fingerprints)
        {
            var result = CompareFingerprints(liveFrames, fingerprint);

            if (result.Confidence > bestMatch.Confidence)
            {
                bestMatch = result;
            }
        }

        // Handle consecutive match tracking
        if (bestMatch.IsMatch)
        {
            if (bestMatch.MatchedMappingId == _lastMatchedId)
            {
                _consecutiveMatches++;
            }
            else
            {
                _consecutiveMatches = 1;
                if (_lastMatchedId != null)
                {
                    MatchLost?.Invoke(this, EventArgs.Empty);
                }
            }

            _lastMatchedId = bestMatch.MatchedMappingId;

            if (_consecutiveMatches >= 2) // MinConsecutiveMatches
            {
                MatchDetected?.Invoke(this, bestMatch);
            }
        }
        else
        {
            if (_lastMatchedId != null)
            {
                MatchLost?.Invoke(this, EventArgs.Empty);
            }
            _consecutiveMatches = 0;
            _lastMatchedId = null;
        }

        return bestMatch;
    }

    /// <summary>
    /// Compare live frames against a reference fingerprint.
    /// Uses sliding window cross-correlation.
    /// </summary>
    private MatchResult CompareFingerprints(float[][] liveFrames, AudioFingerprint reference)
    {
        if (reference.SpectralFrames.Count == 0 || liveFrames.Length == 0)
            return MatchResult.NoMatch;

        // Use a subset of live frames for comparison
        int compareLength = Math.Min(liveFrames.Length, _windowFrames);
        var liveSubset = liveFrames.Skip(liveFrames.Length - compareLength).Take(compareLength).ToArray();

        float bestCorrelation = 0;
        int bestOffset = 0;

        // Slide through the reference fingerprint
        var refFrames = reference.SpectralFrames;
        int maxOffset = Math.Max(0, refFrames.Count - compareLength);

        for (int offset = 0; offset <= maxOffset; offset += 2) // Step by 2 for speed
        {
            float correlation = ComputeCorrelation(liveSubset, refFrames, offset);

            if (correlation > bestCorrelation)
            {
                bestCorrelation = correlation;
                bestOffset = offset;
            }
        }

        return new MatchResult
        {
            IsMatch = bestCorrelation >= _threshold,
            MatchedMappingId = reference.MappingId,
            Confidence = bestCorrelation,
            BestOffset = bestOffset
        };
    }

    /// <summary>
    /// Compute normalized cross-correlation between live and reference frames.
    /// </summary>
    private static float ComputeCorrelation(float[][] live, List<float[]> reference, int offset)
    {
        int compareLength = Math.Min(live.Length, reference.Count - offset);
        if (compareLength <= 0) return 0;

        double dotProduct = 0;
        double normLive = 0;
        double normRef = 0;

        for (int i = 0; i < compareLength; i++)
        {
            var liveFrame = live[i];
            var refFrame = reference[offset + i];

            int bandCount = Math.Min(liveFrame.Length, refFrame.Length);

            for (int b = 0; b < bandCount; b++)
            {
                dotProduct += liveFrame[b] * refFrame[b];
                normLive += liveFrame[b] * liveFrame[b];
                normRef += refFrame[b] * refFrame[b];
            }
        }

        double norm = Math.Sqrt(normLive) * Math.Sqrt(normRef);
        if (norm < 0.0001) return 0;

        return (float)(dotProduct / norm);
    }

    /// <summary>
    /// Clear the sample buffer.
    /// </summary>
    public void ClearBuffer()
    {
        lock (_bufferLock)
        {
            _sampleBuffer.Clear();
        }
        _consecutiveMatches = 0;
        _lastMatchedId = null;
    }
}
