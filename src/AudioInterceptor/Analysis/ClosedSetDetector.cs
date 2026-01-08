using NAudio.Wave;

namespace AudioInterceptor.Analysis;

/// <summary>
/// Candidate match from detection.
/// </summary>
public class DetectionCandidate
{
    public string TrackId { get; init; } = "";
    public float Confidence { get; init; }
    public int MatchingHashes { get; init; }
    public int BestOffset { get; init; }
}

/// <summary>
/// Result of a detection query.
/// </summary>
public class DetectionMatchResult
{
    public bool IsMatch { get; init; }
    public string? MatchedTrackId { get; init; }
    public float Confidence { get; init; }
    public int MatchingHashes { get; init; }
    public int QueryHashes { get; init; }
    public int BestOffset { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// Top candidates for debugging.
    /// </summary>
    public List<DetectionCandidate> TopCandidates { get; init; } = new();

    /// <summary>
    /// Whether this result was confirmed by multi-snapshot agreement.
    /// </summary>
    public bool WasConfirmed { get; init; }

    /// <summary>
    /// Reason why this was not a match (for debugging).
    /// </summary>
    public string? RejectReason { get; init; }

    public static DetectionMatchResult NoMatch => new()
    {
        IsMatch = false,
        Confidence = 0,
        Timestamp = DateTime.UtcNow
    };
}

/// <summary>
/// Closed-set audio detector using spectral peak fingerprinting.
///
/// Matching Algorithm:
/// 1. For each query hash, look up in the database hash table
/// 2. For each hit, compute offset = db_anchor_time - query_anchor_time
/// 3. Accumulate votes for each (track_id, offset) pair
/// 4. The (track, offset) with highest votes wins
/// 5. Confidence = matching_hashes / query_hashes (normalized)
///
/// This is a "closed-set" detector meaning it only recognizes tracks
/// that were pre-loaded into the library. It returns the best match
/// from the known set, or "no match" if confidence is below threshold.
/// </summary>
public class ClosedSetDetector
{
    private readonly SpectralPeakFingerprinter _fingerprinter;
    private readonly Dictionary<string, TrackFingerprint> _library = new();
    private readonly Dictionary<string, string> _trackToMappingId = new();
    private readonly object _libraryLock = new();

    // Detection parameters
    private readonly float _confidenceThreshold;
    private readonly int _minMatchingHashes;

    // Multi-snapshot confirmation
    private readonly int _confirmationWindowSize;
    private readonly int _requiredConfirmations;
    private readonly Queue<string?> _recentMatches = new();
    private readonly object _confirmationLock = new();

    // Cooldown tracking
    private readonly Dictionary<string, DateTime> _lastTriggerTime = new();
    private readonly TimeSpan _cooldownPeriod;

    public event EventHandler<string>? LogMessage;

    /// <summary>
    /// Create a closed-set detector.
    /// </summary>
    /// <param name="confidenceThreshold">Minimum confidence (0-1) for a match.</param>
    /// <param name="minMatchingHashes">Minimum hash matches required.</param>
    /// <param name="cooldownSeconds">Cooldown between triggers for same track.</param>
    /// <param name="confirmationWindowSize">Number of recent polls to consider for confirmation.</param>
    /// <param name="requiredConfirmations">Number of agreeing polls required to confirm (e.g., 2 of 3).</param>
    public ClosedSetDetector(
        float confidenceThreshold = 0.1f,
        int minMatchingHashes = 10,
        float cooldownSeconds = 60f,
        int confirmationWindowSize = 3,
        int requiredConfirmations = 2)
    {
        _fingerprinter = new SpectralPeakFingerprinter();
        _confidenceThreshold = confidenceThreshold;
        _minMatchingHashes = minMatchingHashes;
        _cooldownPeriod = TimeSpan.FromSeconds(cooldownSeconds);
        _confirmationWindowSize = confirmationWindowSize;
        _requiredConfirmations = requiredConfirmations;
    }

    /// <summary>
    /// Number of tracks in the library.
    /// </summary>
    public int TrackCount
    {
        get { lock (_libraryLock) return _library.Count; }
    }

    /// <summary>
    /// Load a track from an audio file into the library.
    /// </summary>
    /// <param name="filePath">Path to audio file.</param>
    /// <param name="trackId">Unique identifier for this track.</param>
    /// <param name="mappingId">Optional mapping ID for replacement lookup.</param>
    public async Task LoadTrackAsync(string filePath, string trackId, string? mappingId = null)
    {
        var samples = await Task.Run(() => LoadAndResample(filePath));

        var fingerprint = _fingerprinter.Fingerprint(samples, trackId, filePath);

        lock (_libraryLock)
        {
            _library[trackId] = fingerprint;
            if (mappingId != null)
            {
                _trackToMappingId[trackId] = mappingId;
            }
        }

        Log($"Loaded track '{trackId}': {fingerprint.TotalHashes} hashes, {fingerprint.Duration.TotalSeconds:F1}s");
    }

    /// <summary>
    /// Load multiple tracks from mappings.
    /// </summary>
    public async Task LoadFromMappingsAsync(
        IEnumerable<(string TriggerFile, string Id, string Name)> mappings,
        IProgress<string>? progress = null)
    {
        foreach (var (triggerFile, id, name) in mappings)
        {
            if (!File.Exists(triggerFile))
            {
                progress?.Report($"Warning: Trigger file not found: {triggerFile}");
                continue;
            }

            try
            {
                progress?.Report($"Fingerprinting: {name}");
                await LoadTrackAsync(triggerFile, id, id);
            }
            catch (Exception ex)
            {
                progress?.Report($"Error loading {triggerFile}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Match a query snippet against the library.
    /// </summary>
    /// <param name="samples">Mono float samples at 22050 Hz.</param>
    /// <param name="requireConfirmation">Whether to require multi-snapshot confirmation.</param>
    /// <returns>Detection result with best match.</returns>
    public DetectionMatchResult Match(float[] samples, bool requireConfirmation = true)
    {
        if (samples.Length < SpectralPeakFingerprinter.FftSize)
        {
            return DetectionMatchResult.NoMatch;
        }

        // Generate query hashes
        var queryHashes = _fingerprinter.FingerprintQuery(samples);
        if (queryHashes.Count < _minMatchingHashes)
        {
            return new DetectionMatchResult
            {
                IsMatch = false,
                RejectReason = $"Insufficient query hashes ({queryHashes.Count} < {_minMatchingHashes})"
            };
        }

        // Vote accumulator: (trackId, offset) -> vote count
        var votes = new Dictionary<(string trackId, int offset), int>();
        int totalMatches = 0;

        lock (_libraryLock)
        {
            foreach (var queryHash in queryHashes)
            {
                foreach (var (trackId, fingerprint) in _library)
                {
                    if (fingerprint.HashTable.TryGetValue(queryHash.Hash, out var dbTimes))
                    {
                        foreach (var dbTime in dbTimes)
                        {
                            int offset = dbTime - queryHash.AnchorTime;
                            var key = (trackId, offset);

                            if (!votes.TryGetValue(key, out int count))
                            {
                                votes[key] = 1;
                            }
                            else
                            {
                                votes[key] = count + 1;
                            }
                            totalMatches++;
                        }
                    }
                }
            }
        }

        if (votes.Count == 0)
        {
            AddToConfirmationWindow(null);
            return new DetectionMatchResult
            {
                IsMatch = false,
                RejectReason = "No hash matches found"
            };
        }

        // Get top-3 candidates per track (aggregate offsets)
        var topCandidates = GetTopCandidates(votes, queryHashes.Count, 3);

        // Find best (track, offset) pair
        var best = votes.MaxBy(kv => kv.Value);
        string bestTrackId = best.Key.trackId;
        int bestOffset = best.Key.offset;
        int bestVotes = best.Value;

        // Compute confidence
        float confidence = (float)bestVotes / queryHashes.Count;

        // Check threshold
        if (confidence < _confidenceThreshold || bestVotes < _minMatchingHashes)
        {
            AddToConfirmationWindow(null);
            return new DetectionMatchResult
            {
                IsMatch = false,
                MatchedTrackId = bestTrackId,
                Confidence = confidence,
                MatchingHashes = bestVotes,
                QueryHashes = queryHashes.Count,
                BestOffset = bestOffset,
                TopCandidates = topCandidates,
                RejectReason = confidence < _confidenceThreshold
                    ? $"Below threshold ({confidence:P1} < {_confidenceThreshold:P1})"
                    : $"Insufficient hash matches ({bestVotes} < {_minMatchingHashes})"
            };
        }

        // Add to confirmation window
        AddToConfirmationWindow(bestTrackId);

        // Check multi-snapshot confirmation
        bool confirmed = !requireConfirmation || CheckConfirmation(bestTrackId);
        if (!confirmed)
        {
            return new DetectionMatchResult
            {
                IsMatch = false,
                MatchedTrackId = bestTrackId,
                Confidence = confidence,
                MatchingHashes = bestVotes,
                QueryHashes = queryHashes.Count,
                BestOffset = bestOffset,
                TopCandidates = topCandidates,
                WasConfirmed = false,
                RejectReason = $"Awaiting confirmation ({GetConfirmationCount(bestTrackId)}/{_requiredConfirmations})"
            };
        }

        // Check cooldown
        if (IsOnCooldown(bestTrackId))
        {
            return new DetectionMatchResult
            {
                IsMatch = false,
                MatchedTrackId = bestTrackId,
                Confidence = confidence,
                MatchingHashes = bestVotes,
                QueryHashes = queryHashes.Count,
                BestOffset = bestOffset,
                TopCandidates = topCandidates,
                WasConfirmed = true,
                RejectReason = $"On cooldown ({GetRemainingCooldown(bestTrackId).TotalSeconds:F0}s remaining)"
            };
        }

        // Record trigger time and clear confirmation window
        RecordTrigger(bestTrackId);
        ClearConfirmationWindow();

        return new DetectionMatchResult
        {
            IsMatch = true,
            MatchedTrackId = bestTrackId,
            Confidence = confidence,
            MatchingHashes = bestVotes,
            QueryHashes = queryHashes.Count,
            BestOffset = bestOffset,
            TopCandidates = topCandidates,
            WasConfirmed = true
        };
    }

    /// <summary>
    /// Get top N candidates aggregated by track.
    /// </summary>
    private List<DetectionCandidate> GetTopCandidates(
        Dictionary<(string trackId, int offset), int> votes,
        int queryHashCount,
        int topN)
    {
        // Aggregate votes by track (take best offset per track)
        var trackBest = new Dictionary<string, (int votes, int offset)>();

        foreach (var ((trackId, offset), voteCount) in votes)
        {
            if (!trackBest.TryGetValue(trackId, out var current) || voteCount > current.votes)
            {
                trackBest[trackId] = (voteCount, offset);
            }
        }

        return trackBest
            .OrderByDescending(kv => kv.Value.votes)
            .Take(topN)
            .Select(kv => new DetectionCandidate
            {
                TrackId = kv.Key,
                Confidence = (float)kv.Value.votes / queryHashCount,
                MatchingHashes = kv.Value.votes,
                BestOffset = kv.Value.offset
            })
            .ToList();
    }

    /// <summary>
    /// Add a match result to the confirmation window.
    /// </summary>
    private void AddToConfirmationWindow(string? trackId)
    {
        lock (_confirmationLock)
        {
            _recentMatches.Enqueue(trackId);
            while (_recentMatches.Count > _confirmationWindowSize)
            {
                _recentMatches.Dequeue();
            }
        }
    }

    /// <summary>
    /// Check if a track has enough confirmations.
    /// </summary>
    private bool CheckConfirmation(string trackId)
    {
        return GetConfirmationCount(trackId) >= _requiredConfirmations;
    }

    /// <summary>
    /// Get the number of recent matches for a track.
    /// </summary>
    private int GetConfirmationCount(string trackId)
    {
        lock (_confirmationLock)
        {
            return _recentMatches.Count(m => m == trackId);
        }
    }

    /// <summary>
    /// Clear the confirmation window (after a successful trigger).
    /// </summary>
    private void ClearConfirmationWindow()
    {
        lock (_confirmationLock)
        {
            _recentMatches.Clear();
        }
    }

    /// <summary>
    /// Get the mapping ID for a track ID.
    /// </summary>
    public string? GetMappingId(string trackId)
    {
        lock (_libraryLock)
        {
            return _trackToMappingId.TryGetValue(trackId, out var mappingId) ? mappingId : trackId;
        }
    }

    /// <summary>
    /// Check if a track is on cooldown.
    /// </summary>
    public bool IsOnCooldown(string trackId)
    {
        lock (_lastTriggerTime)
        {
            if (_lastTriggerTime.TryGetValue(trackId, out var lastTime))
            {
                return DateTime.UtcNow - lastTime < _cooldownPeriod;
            }
            return false;
        }
    }

    /// <summary>
    /// Get remaining cooldown time for a track.
    /// </summary>
    public TimeSpan GetRemainingCooldown(string trackId)
    {
        lock (_lastTriggerTime)
        {
            if (_lastTriggerTime.TryGetValue(trackId, out var lastTime))
            {
                var elapsed = DateTime.UtcNow - lastTime;
                if (elapsed < _cooldownPeriod)
                {
                    return _cooldownPeriod - elapsed;
                }
            }
            return TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Reset cooldown for a specific track or all tracks.
    /// </summary>
    public void ResetCooldown(string? trackId = null)
    {
        lock (_lastTriggerTime)
        {
            if (trackId != null)
            {
                _lastTriggerTime.Remove(trackId);
            }
            else
            {
                _lastTriggerTime.Clear();
            }
        }
    }

    /// <summary>
    /// Clear the library.
    /// </summary>
    public void Clear()
    {
        lock (_libraryLock)
        {
            _library.Clear();
            _trackToMappingId.Clear();
        }
        lock (_lastTriggerTime)
        {
            _lastTriggerTime.Clear();
        }
    }

    private void RecordTrigger(string trackId)
    {
        lock (_lastTriggerTime)
        {
            _lastTriggerTime[trackId] = DateTime.UtcNow;
        }
    }

    private void Log(string message)
    {
        LogMessage?.Invoke(this, message);
    }

    /// <summary>
    /// Load audio file and resample to analysis format (mono, 22050 Hz).
    /// </summary>
    private static float[] LoadAndResample(string filePath)
    {
        using var reader = new AudioFileReader(filePath);

        int sourceRate = reader.WaveFormat.SampleRate;
        int channels = reader.WaveFormat.Channels;

        // Read all samples
        var allSamples = new List<float>();
        var buffer = new float[sourceRate * channels];
        int read;

        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            // Convert to mono
            for (int i = 0; i < read; i += channels)
            {
                float sum = 0;
                for (int c = 0; c < channels && i + c < read; c++)
                {
                    sum += buffer[i + c];
                }
                allSamples.Add(sum / channels);
            }
        }

        var monoSamples = allSamples.ToArray();

        // Resample to 22050 Hz if needed
        if (sourceRate != SpectralPeakFingerprinter.SampleRate)
        {
            return Resample(monoSamples, sourceRate, SpectralPeakFingerprinter.SampleRate);
        }

        return monoSamples;
    }

    /// <summary>
    /// Simple linear interpolation resampling.
    /// </summary>
    private static float[] Resample(float[] samples, int fromRate, int toRate)
    {
        double ratio = (double)fromRate / toRate;
        int outputLength = (int)(samples.Length / ratio);

        var output = new float[outputLength];
        for (int i = 0; i < outputLength; i++)
        {
            double srcIndex = i * ratio;
            int srcIndexInt = (int)srcIndex;
            double frac = srcIndex - srcIndexInt;

            if (srcIndexInt + 1 < samples.Length)
            {
                output[i] = (float)(samples[srcIndexInt] * (1 - frac) + samples[srcIndexInt + 1] * frac);
            }
            else if (srcIndexInt < samples.Length)
            {
                output[i] = samples[srcIndexInt];
            }
        }

        return output;
    }
}
