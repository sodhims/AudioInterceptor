using System.Timers;
using NAudio.Wave;

namespace AudioInterceptor.Analysis;

/// <summary>
/// Detection result from the audio analyzer.
/// </summary>
public class DetectionResult
{
    public string DetectedContent { get; init; } = "unknown";
    public string? MappingId { get; init; }
    public float Confidence { get; init; }
    public int MatchingHashes { get; init; }
    public int QueryHashes { get; init; }
    public bool IsMatch { get; init; }
    public bool WasCooldownSuppressed { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// Top-3 candidates for debugging.
    /// </summary>
    public List<DetectionCandidate> TopCandidates { get; init; } = new();

    /// <summary>
    /// Whether the match was confirmed by multi-snapshot agreement.
    /// </summary>
    public bool WasConfirmed { get; init; }

    /// <summary>
    /// Reason for rejection (for debugging).
    /// </summary>
    public string? RejectReason { get; init; }

    /// <summary>
    /// Audio quality metrics for this snippet.
    /// </summary>
    public AudioQualityMetrics? QualityMetrics { get; init; }

    /// <summary>
    /// Whether detection was skipped due to gating.
    /// </summary>
    public bool WasGated { get; init; }

    /// <summary>
    /// Whether detection was skipped due to music-likeness check.
    /// </summary>
    public bool FailedMusicLikeness { get; init; }
}

/// <summary>
/// Event args for detection results.
/// </summary>
public class DetectionEventArgs : EventArgs
{
    public DetectionResult Result { get; }
    public float[] AnalyzedSnippet { get; }

    public DetectionEventArgs(DetectionResult result, float[] snippet)
    {
        Result = result;
        AnalyzedSnippet = snippet;
    }
}

/// <summary>
/// Audio analyzer that maintains a ring buffer and periodically runs detection.
/// </summary>
public sealed class AudioAnalyzer : IDisposable
{
    private readonly AnalysisRingBuffer _ringBuffer;
    private readonly System.Timers.Timer _analysisTimer;
    private readonly float _snippetDurationSeconds;
    private readonly ClosedSetDetector _detector;
    private readonly AudioQualityAnalyzer _qualityAnalyzer;

    private bool _disposed;
    private int _sourceSampleRate = 44100;
    private bool _enableGating = true;
    private bool _enableMusicLikeness = true;
    private bool _enableMultiSnapshotConfirmation = true;
    private bool _verboseLogging = false;

    /// <summary>
    /// Fired when detection completes (every timer interval).
    /// </summary>
    public event EventHandler<DetectionEventArgs>? DetectionCompleted;

    /// <summary>
    /// Fired when a match triggers (after threshold and cooldown checks).
    /// </summary>
    public event EventHandler<DetectionEventArgs>? MatchTriggered;

    /// <summary>
    /// Create an audio analyzer with specified parameters.
    /// </summary>
    /// <param name="bufferDurationSeconds">Ring buffer duration (default: 10s).</param>
    /// <param name="snippetDurationSeconds">Snippet duration for analysis (default: 6s).</param>
    /// <param name="analysisIntervalMs">Timer interval in ms (default: 2000).</param>
    /// <param name="confidenceThreshold">Minimum confidence for match (default: 0.1).</param>
    /// <param name="minMatchingHashes">Minimum hash matches required (default: 10).</param>
    /// <param name="cooldownSeconds">Cooldown between triggers (default: 60s).</param>
    /// <param name="qualityConfig">Audio quality config for gating (optional).</param>
    public AudioAnalyzer(
        float bufferDurationSeconds = 10f,
        float snippetDurationSeconds = 6f,
        int analysisIntervalMs = 2000,
        float confidenceThreshold = 0.1f,
        int minMatchingHashes = 10,
        float cooldownSeconds = 60f,
        AudioQualityConfig? qualityConfig = null)
    {
        _ringBuffer = new AnalysisRingBuffer(bufferDurationSeconds);
        _snippetDurationSeconds = snippetDurationSeconds;
        _detector = new ClosedSetDetector(confidenceThreshold, minMatchingHashes, cooldownSeconds);
        _qualityAnalyzer = new AudioQualityAnalyzer(qualityConfig);

        _analysisTimer = new System.Timers.Timer(analysisIntervalMs);
        _analysisTimer.Elapsed += OnAnalysisTimerElapsed;
        _analysisTimer.AutoReset = true;
    }

    /// <summary>
    /// The underlying ring buffer.
    /// </summary>
    public AnalysisRingBuffer RingBuffer => _ringBuffer;

    /// <summary>
    /// The closed-set detector.
    /// </summary>
    public ClosedSetDetector Detector => _detector;

    /// <summary>
    /// The audio quality analyzer.
    /// </summary>
    public AudioQualityAnalyzer QualityAnalyzer => _qualityAnalyzer;

    /// <summary>
    /// Enable/disable RMS-based gating.
    /// </summary>
    public bool EnableGating
    {
        get => _enableGating;
        set => _enableGating = value;
    }

    /// <summary>
    /// Enable/disable music-likeness check.
    /// </summary>
    public bool EnableMusicLikeness
    {
        get => _enableMusicLikeness;
        set => _enableMusicLikeness = value;
    }

    /// <summary>
    /// Enable/disable multi-snapshot confirmation.
    /// </summary>
    public bool EnableMultiSnapshotConfirmation
    {
        get => _enableMultiSnapshotConfirmation;
        set => _enableMultiSnapshotConfirmation = value;
    }

    /// <summary>
    /// Enable verbose logging for debugging.
    /// </summary>
    public bool VerboseLogging
    {
        get => _verboseLogging;
        set => _verboseLogging = value;
    }

    /// <summary>
    /// Set the source sample rate for incoming audio.
    /// </summary>
    public void SetSourceSampleRate(int sampleRate)
    {
        _sourceSampleRate = sampleRate;
    }

    /// <summary>
    /// Load tracks from song mappings.
    /// </summary>
    public async Task LoadTracksAsync(
        IEnumerable<(string TriggerFile, string Id, string Name)> mappings,
        IProgress<string>? progress = null)
    {
        await _detector.LoadFromMappingsAsync(mappings, progress);
    }

    /// <summary>
    /// Add captured audio to the ring buffer.
    /// Handles conversion from source format to analysis format (mono 22050 Hz).
    /// </summary>
    /// <param name="buffer">Raw audio bytes.</param>
    /// <param name="bytesRecorded">Number of valid bytes.</param>
    /// <param name="format">Source audio format.</param>
    public void AddCapturedAudio(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        // Convert to mono floats first
        var monoFloats = ConvertToMonoFloats(buffer, bytesRecorded, format);

        // Write to ring buffer with resampling
        _ringBuffer.WriteResampled(monoFloats, format.SampleRate);
    }

    /// <summary>
    /// Get the latest snippet for analysis.
    /// </summary>
    /// <param name="durationSeconds">Duration to retrieve.</param>
    /// <returns>Float array of mono samples at 22050 Hz.</returns>
    public float[] GetLatestSnippet(float durationSeconds)
    {
        return _ringBuffer.GetLatestSnippet(durationSeconds);
    }

    /// <summary>
    /// Get the latest snippet as 16-bit PCM bytes.
    /// </summary>
    /// <param name="durationSeconds">Duration to retrieve.</param>
    /// <returns>Byte array of 16-bit PCM samples.</returns>
    public byte[] GetLatestSnippetPcm16(float durationSeconds)
    {
        return _ringBuffer.GetLatestSnippetPcm16(durationSeconds);
    }

    /// <summary>
    /// Start the periodic analysis timer.
    /// </summary>
    public void Start()
    {
        _analysisTimer.Start();
    }

    /// <summary>
    /// Stop the periodic analysis timer.
    /// </summary>
    public void Stop()
    {
        _analysisTimer.Stop();
    }

    /// <summary>
    /// Clear the ring buffer.
    /// </summary>
    public void Clear()
    {
        _ringBuffer.Clear();
    }

    /// <summary>
    /// Reset cooldown for a track or all tracks.
    /// </summary>
    public void ResetCooldown(string? trackId = null)
    {
        _detector.ResetCooldown(trackId);
    }

    private void OnAnalysisTimerElapsed(object? sender, ElapsedEventArgs e)
    {
        try
        {
            var snippet = _ringBuffer.GetLatestSnippet(_snippetDurationSeconds);

            if (snippet.Length == 0)
                return;

            // Analyze audio quality
            var qualityMetrics = _qualityAnalyzer.Analyze(snippet);

            // Check gating
            if (_enableGating && !qualityMetrics.PassesGate)
            {
                var gatedResult = new DetectionResult
                {
                    DetectedContent = "gated",
                    IsMatch = false,
                    WasGated = true,
                    QualityMetrics = qualityMetrics,
                    RejectReason = $"Below gate ({qualityMetrics.RmsDb:F1}dB < {_qualityAnalyzer.Config.MinRmsDb:F1}dB)",
                    Timestamp = DateTime.UtcNow
                };

                var gatedArgs = new DetectionEventArgs(gatedResult, snippet);
                DetectionCompleted?.Invoke(this, gatedArgs);
                return;
            }

            // Check music-likeness
            if (_enableMusicLikeness && !qualityMetrics.IsLikelyMusic)
            {
                var musicResult = new DetectionResult
                {
                    DetectedContent = "not_music",
                    IsMatch = false,
                    FailedMusicLikeness = true,
                    QualityMetrics = qualityMetrics,
                    RejectReason = $"Failed music-likeness ({qualityMetrics.MusicLikeness:P0} < {_qualityAnalyzer.Config.MinMusicLikeness:P0})",
                    Timestamp = DateTime.UtcNow
                };

                var musicArgs = new DetectionEventArgs(musicResult, snippet);
                DetectionCompleted?.Invoke(this, musicArgs);
                return;
            }

            // Run closed-set detection
            var matchResult = _detector.Match(snippet, _enableMultiSnapshotConfirmation);

            // Check if this was suppressed due to cooldown
            bool wasCooldownSuppressed = !matchResult.IsMatch &&
                matchResult.MatchedTrackId != null &&
                matchResult.Confidence >= 0.1f &&
                _detector.IsOnCooldown(matchResult.MatchedTrackId);

            var result = new DetectionResult
            {
                DetectedContent = matchResult.MatchedTrackId ?? "unknown",
                MappingId = matchResult.MatchedTrackId != null
                    ? _detector.GetMappingId(matchResult.MatchedTrackId)
                    : null,
                Confidence = matchResult.Confidence,
                MatchingHashes = matchResult.MatchingHashes,
                QueryHashes = matchResult.QueryHashes,
                IsMatch = matchResult.IsMatch,
                WasCooldownSuppressed = wasCooldownSuppressed,
                TopCandidates = matchResult.TopCandidates,
                WasConfirmed = matchResult.WasConfirmed,
                RejectReason = matchResult.RejectReason,
                QualityMetrics = qualityMetrics,
                Timestamp = matchResult.Timestamp
            };

            var eventArgs = new DetectionEventArgs(result, snippet);

            // Always fire DetectionCompleted for monitoring
            DetectionCompleted?.Invoke(this, eventArgs);

            // Fire MatchTriggered only on actual matches
            if (matchResult.IsMatch)
            {
                MatchTriggered?.Invoke(this, eventArgs);
            }
        }
        catch (Exception)
        {
            // Swallow exceptions in timer callback to prevent crashes
        }
    }

    /// <summary>
    /// Format detection result for logging.
    /// </summary>
    public static string FormatDetectionLog(DetectionResult result)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"[{result.Timestamp:HH:mm:ss}] ");

        if (result.WasGated)
        {
            sb.Append($"GATED: {result.QualityMetrics?.RmsDb:F1}dB");
            return sb.ToString();
        }

        if (result.FailedMusicLikeness)
        {
            sb.Append($"NOT MUSIC: {result.QualityMetrics}");
            return sb.ToString();
        }

        // Main detection info
        string status = result.IsMatch ? "MATCH" :
                       result.WasCooldownSuppressed ? "COOLDOWN" :
                       "no match";
        sb.Append($"{result.DetectedContent} ({status}, conf={result.Confidence:P0}, hashes={result.MatchingHashes}/{result.QueryHashes})");

        // Confirmation status
        if (!result.IsMatch && result.Confidence >= 0.05f && !result.WasConfirmed)
        {
            sb.Append(" [awaiting confirmation]");
        }

        // Reject reason
        if (!string.IsNullOrEmpty(result.RejectReason))
        {
            sb.Append($" - {result.RejectReason}");
        }

        // Top candidates
        if (result.TopCandidates.Count > 1)
        {
            sb.AppendLine();
            sb.Append("  Top candidates: ");
            sb.Append(string.Join(", ", result.TopCandidates.Select(c =>
                $"{c.TrackId}={c.Confidence:P0}")));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Convert raw audio bytes to mono float samples.
    /// </summary>
    private static float[] ConvertToMonoFloats(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        int bytesPerSample = format.BitsPerSample / 8;
        int channels = format.Channels;
        int totalSamples = bytesRecorded / bytesPerSample;
        int monoSamples = totalSamples / channels;

        var result = new float[monoSamples];

        if (format.BitsPerSample == 32 && format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            // 32-bit float
            for (int i = 0; i < monoSamples; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                {
                    int offset = (i * channels + c) * 4;
                    if (offset + 4 <= bytesRecorded)
                    {
                        sum += BitConverter.ToSingle(buffer, offset);
                    }
                }
                result[i] = sum / channels;
            }
        }
        else if (format.BitsPerSample == 16)
        {
            // 16-bit PCM
            for (int i = 0; i < monoSamples; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                {
                    int offset = (i * channels + c) * 2;
                    if (offset + 2 <= bytesRecorded)
                    {
                        short sample = BitConverter.ToInt16(buffer, offset);
                        sum += sample / 32768f;
                    }
                }
                result[i] = sum / channels;
            }
        }
        else if (format.BitsPerSample == 24)
        {
            // 24-bit PCM
            for (int i = 0; i < monoSamples; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                {
                    int offset = (i * channels + c) * 3;
                    if (offset + 3 <= bytesRecorded)
                    {
                        int sample = buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16);
                        // Sign extend
                        if ((sample & 0x800000) != 0)
                            sample |= unchecked((int)0xFF000000);
                        sum += sample / 8388608f;
                    }
                }
                result[i] = sum / channels;
            }
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _analysisTimer.Stop();
        _analysisTimer.Elapsed -= OnAnalysisTimerElapsed;
        _analysisTimer.Dispose();
    }
}
