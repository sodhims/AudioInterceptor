using NAudio.CoreAudioApi;
using NAudio.Wave;
using AudioInterceptor.Audio;
using AudioInterceptor.Analysis;
using AudioInterceptor.Config;
using AudioInterceptor.Matching;

namespace AudioInterceptor.Pipeline;

/// <summary>
/// Pipeline state enumeration.
/// </summary>
public enum PipelineState
{
    Stopped,
    Running,
    PassThrough,
    Replacing
}

/// <summary>
/// Event args for state changes.
/// </summary>
public class StateChangedEventArgs : EventArgs
{
    public PipelineState OldState { get; init; }
    public PipelineState NewState { get; init; }
    public string? MatchedMappingId { get; init; }
}

/// <summary>
/// Orchestrates the audio capture, matching, and rendering pipeline.
/// </summary>
public class AudioPipeline : IDisposable
{
    private readonly AppConfig _config;
    private readonly FingerprintDatabase _fingerprintDb;
    private readonly Dictionary<string, string> _replacementFiles = new();
    private readonly TriggerManager _triggerManager;
    private readonly DualFadeController _fadeController = new();

    private AudioCapture? _capture;
    private AudioRenderer? _renderer;
    private AudioMatcher? _matcher;
    private ReplacementPlayer? _replacementPlayer;
    private AudioAnalyzer? _analyzer;

    private MMDevice? _captureDevice;
    private MMDevice? _renderDevice;

    private PipelineState _state = PipelineState.Stopped;
    private readonly object _stateLock = new();
    private CancellationTokenSource? _matchingCts;
    private Task? _matchingTask;
    private DateTime _lastSilenceCheck = DateTime.UtcNow;
    private float _lastAudioLevel;
    private int _sampleRate = 44100;

    public event EventHandler<StateChangedEventArgs>? StateChanged;
    public event EventHandler<string>? LogMessage;
    public event EventHandler<DetectionEventArgs>? AnalysisDetection;
    public event EventHandler<TriggerStateChangedEventArgs>? TriggerStateChanged;

    public PipelineState State
    {
        get { lock (_stateLock) return _state; }
    }

    /// <summary>
    /// Access the audio analyzer for snippets.
    /// </summary>
    public AudioAnalyzer? Analyzer => _analyzer;

    /// <summary>
    /// Access the trigger manager for status.
    /// </summary>
    public TriggerManager TriggerManager => _triggerManager;

    /// <summary>
    /// Access the fade controller.
    /// </summary>
    public DualFadeController FadeController => _fadeController;

    public AudioPipeline(AppConfig config)
    {
        _config = config;
        _fingerprintDb = new FingerprintDatabase();
        _triggerManager = new TriggerManager(config.InterruptPolicy);
        _triggerManager.TriggerStateChanged += OnTriggerStateChanged;
        _triggerManager.LogMessage += (_, msg) => Log(msg);
    }

    /// <summary>
    /// Initialize the pipeline with devices and fingerprints.
    /// </summary>
    public async Task InitializeAsync(IProgress<string>? progress = null, bool allowInteractive = true)
    {
        progress?.Report("Finding audio devices...");

        // Select capture device with interactive fallback
        var captureResult = DeviceEnumerator.SelectCaptureDevice(
            _config.Devices.EffectiveCaptureDevice,
            allowInteractive,
            progress);

        if (!captureResult.Success || captureResult.Device == null)
        {
            throw new InvalidOperationException(
                captureResult.ErrorMessage ?? $"Capture device not found: {_config.Devices.EffectiveCaptureDevice}");
        }
        _captureDevice = captureResult.Device;

        // Select render device with interactive fallback
        var renderResult = DeviceEnumerator.SelectRenderDevice(
            _config.Devices.EffectiveRenderDevice,
            allowInteractive,
            progress);

        if (!renderResult.Success || renderResult.Device == null)
        {
            throw new InvalidOperationException(
                renderResult.ErrorMessage ?? $"Render device not found: {_config.Devices.EffectiveRenderDevice}");
        }
        _renderDevice = renderResult.Device;

        // Register triggers and build replacement file lookup
        progress?.Report("Registering triggers...");
        foreach (var trigger in _config.EffectiveTriggers.Where(t => t.Enabled))
        {
            _triggerManager.RegisterTrigger(trigger);

            if (File.Exists(trigger.ReplacementAudioPath))
            {
                _replacementFiles[trigger.Id] = trigger.ReplacementAudioPath;
                progress?.Report($"  Registered: {trigger.Name} -> {Path.GetFileName(trigger.ReplacementAudioPath)}");
            }
            else
            {
                progress?.Report($"  Warning: Replacement file not found: {trigger.ReplacementAudioPath}");
            }
        }

        // Load legacy fingerprints for backwards compatibility
        if (_config.SongMappings?.Any() == true)
        {
            progress?.Report("Loading legacy fingerprints...");
            await _fingerprintDb.LoadFromMappingsAsync(_config.SongMappings, progress);
        }

        // Initialize capture
        _capture = new AudioCapture();
        _capture.Initialize(_captureDevice, _config.LatencyMs);
        _capture.DataAvailable += OnCaptureDataAvailable;

        // Initialize renderer with capture format
        var captureFormat = _capture.WaveFormat
            ?? throw new InvalidOperationException("Could not determine capture format");

        _sampleRate = captureFormat.SampleRate;

        // Use a fresh device instance for renderer
        var renderDeviceCopy = DeviceEnumerator.FindRenderDevice(_config.Devices.EffectiveRenderDevice)
            ?? throw new InvalidOperationException("Could not reopen render device");

        _renderer = new AudioRenderer();
        _renderer.Initialize(renderDeviceCopy, captureFormat, _config.LatencyMs);

        // Initialize matcher for legacy detection
        if (_config.Detection != null)
        {
            _matcher = new AudioMatcher(
                _fingerprintDb,
                _config.Detection.MatchThreshold,
                _config.Detection.WindowSizeSeconds,
                _config.Detection.MinConsecutiveMatches);

            _matcher.SetSampleRate(captureFormat.SampleRate);
            _matcher.MatchDetected += OnMatchDetected;
            _matcher.MatchLost += OnMatchLost;
        }

        // Initialize replacement player
        _replacementPlayer = new ReplacementPlayer();

        // Initialize audio analyzer with closed-set detector
        var analysis = _config.Analysis;
        _analyzer = new AudioAnalyzer(
            bufferDurationSeconds: analysis.BufferSeconds,
            snippetDurationSeconds: analysis.SnippetSeconds,
            analysisIntervalMs: (int)(analysis.PollSeconds * 1000),
            confidenceThreshold: analysis.DefaultThreshold,
            minMatchingHashes: analysis.MinMatchingHashes,
            cooldownSeconds: analysis.DefaultCooldownSeconds);
        _analyzer.SetSourceSampleRate(captureFormat.SampleRate);
        _analyzer.DetectionCompleted += OnAnalyzerDetection;
        _analyzer.MatchTriggered += OnAnalyzerMatchTriggered;

        // Load tracks for closed-set detection
        progress?.Report("Loading tracks for closed-set detection...");
        var trackMappings = _config.EffectiveTriggers
            .Where(t => t.Enabled && File.Exists(t.TriggerAudioPath))
            .Select(t => (t.TriggerAudioPath, t.Id, t.Name));
        await _analyzer.LoadTracksAsync(trackMappings, progress);

        // Initialize fade controller
        _fadeController.Reset();

        progress?.Report($"Pipeline initialized with {_triggerManager.Count} triggers.");
    }

    /// <summary>
    /// Start the audio pipeline.
    /// </summary>
    public void Start()
    {
        if (_capture == null || _renderer == null)
            throw new InvalidOperationException("Pipeline not initialized.");

        lock (_stateLock)
        {
            if (_state != PipelineState.Stopped) return;

            _renderer.Start();
            _capture.Start();

            SetState(PipelineState.PassThrough);
        }

        // Start background matching task
        _matchingCts = new CancellationTokenSource();
        _matchingTask = Task.Run(() => MatchingLoop(_matchingCts.Token));

        // Start the audio analyzer timer
        _analyzer?.Start();

        Log("Pipeline started - pass-through mode");
    }

    /// <summary>
    /// Stop the audio pipeline.
    /// </summary>
    public void Stop()
    {
        _matchingCts?.Cancel();
        _analyzer?.Stop();

        lock (_stateLock)
        {
            _capture?.Stop();
            _renderer?.Stop();
            SetState(PipelineState.Stopped);
        }

        try
        {
            _matchingTask?.Wait(1000);
        }
        catch { }

        Log("Pipeline stopped");
    }

    private void OnCaptureDataAvailable(object? sender, AudioCapturedEventArgs e)
    {
        var currentState = State;
        var format = e.Format;

        if (currentState == PipelineState.PassThrough)
        {
            // Apply pass-through fade and forward to speakers
            var buffer = new byte[e.BytesRecorded];
            Array.Copy(e.Buffer, buffer, e.BytesRecorded);

            if (_fadeController.PassThrough.CurrentVolume < 1.0f || _fadeController.PassThrough.IsFading)
            {
                ApplyFade(buffer, e.BytesRecorded, format, _fadeController.PassThrough);
            }

            _renderer?.AddSamples(buffer, 0, e.BytesRecorded);
        }
        else if (currentState == PipelineState.Replacing)
        {
            // Read from replacement file instead
            PlayReplacementAudio(e.BytesRecorded, format);
        }

        // Always feed to matcher for detection
        if (_matcher != null)
        {
            FeedToMatcher(e.Buffer, e.BytesRecorded, e.Format);
        }

        // Feed to analyzer ring buffer for fingerprinting
        _analyzer?.AddCapturedAudio(e.Buffer, e.BytesRecorded, e.Format);

        // Track audio level for silence detection
        _lastAudioLevel = CalculateAudioLevel(e.Buffer, e.BytesRecorded, e.Format);
    }

    private void ApplyFade(byte[] buffer, int count, WaveFormat format, FadeController fade)
    {
        if (format.BitsPerSample == 32 && format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            fade.ApplyFadeFloat32(buffer, 0, count, format.Channels);
        }
        else if (format.BitsPerSample == 16)
        {
            fade.ApplyFadePcm16(buffer, 0, count, format.Channels);
        }
    }

    private void FeedToMatcher(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        // Convert bytes to mono float samples
        var samples = ConvertToMonoFloats(buffer, bytesRecorded, format);
        _matcher?.AddSamples(samples);
    }

    private void PlayReplacementAudio(int bytesNeeded, WaveFormat format)
    {
        if (_replacementPlayer == null || _renderer == null)
            return;

        var buffer = new byte[bytesNeeded];
        int bytesRead = _replacementPlayer.Read(buffer, 0, bytesNeeded);

        if (bytesRead > 0)
        {
            // Apply replacement fade
            if (_fadeController.Replacement.IsFading || _fadeController.Replacement.CurrentVolume < 1.0f)
            {
                ApplyFade(buffer, bytesRead, format, _fadeController.Replacement);
            }

            _renderer.AddSamples(buffer, 0, bytesRead);
        }

        // If replacement is complete, consider going back to pass-through
        if (_replacementPlayer.IsComplete && !_config.ReplacementMode.Loop)
        {
            Log("Replacement audio complete");
            SwitchToPassThrough();
        }
        else if (_replacementPlayer.IsComplete && _config.ReplacementMode.Loop)
        {
            // Loop: reset to start
            _replacementPlayer.Reset();
        }
    }

    private void OnMatchDetected(object? sender, MatchResult result)
    {
        if (!result.IsMatch || result.MatchedMappingId == null)
            return;

        Log($"[Legacy] Match detected: {result.MatchedMappingId} (confidence: {result.Confidence:P0})");

        // Use trigger manager for state tracking
        var triggerId = _triggerManager.ReportDetection(result.MatchedMappingId, result.Confidence, 0);
        if (triggerId != null && _replacementFiles.TryGetValue(triggerId, out var replacementFile))
        {
            SwitchToReplacement(triggerId, replacementFile);
        }
    }

    private void OnMatchLost(object? sender, EventArgs e)
    {
        if (State == PipelineState.PassThrough)
            return;

        Log("Match lost - checking for silence");
    }

    private void OnTriggerStateChanged(object? sender, TriggerStateChangedEventArgs e)
    {
        Log($"Trigger '{e.TriggerId}': {e.OldState} -> {e.NewState}");
        TriggerStateChanged?.Invoke(this, e);
    }

    private void OnAnalyzerDetection(object? sender, DetectionEventArgs e)
    {
        if (_config.Verbose && e.Result.Confidence > 0.01f)
        {
            var status = e.Result.IsMatch ? "MATCH" :
                         e.Result.WasCooldownSuppressed ? "COOLDOWN" : "no match";
            Log($"[{e.Result.Timestamp:HH:mm:ss}] Analyzer: {e.Result.DetectedContent} " +
                $"({status}, conf={e.Result.Confidence:P0}, hashes={e.Result.MatchingHashes}/{e.Result.QueryHashes})");
        }

        // Forward the event for external consumers
        AnalysisDetection?.Invoke(this, e);
    }

    private void OnAnalyzerMatchTriggered(object? sender, DetectionEventArgs e)
    {
        if (e.Result.MappingId == null)
            return;

        // Use trigger manager to handle state and interrupt policy
        var triggerId = _triggerManager.ReportDetection(
            e.Result.MappingId,
            e.Result.Confidence,
            e.Result.MatchingHashes);

        if (triggerId == null)
        {
            // Ignored due to policy or cooldown
            return;
        }

        Log($"[{e.Result.Timestamp:HH:mm:ss}] TRIGGER: {e.Result.DetectedContent} " +
            $"(confidence: {e.Result.Confidence:P0}, hashes: {e.Result.MatchingHashes})");

        // Switch to replacement mode if we have a replacement file
        if (_replacementFiles.TryGetValue(triggerId, out var replacementFile))
        {
            SwitchToReplacement(triggerId, replacementFile);
        }
        else
        {
            Log($"Warning: No replacement file for trigger {triggerId}");
        }
    }

    private void SwitchToReplacement(string triggerId, string replacementFile)
    {
        lock (_stateLock)
        {
            var wasReplacing = _state == PipelineState.Replacing;

            // If already replacing, handle based on policy
            if (wasReplacing && _config.InterruptPolicy == InterruptPolicy.Ignore)
                return;

            // Start fades
            if (wasReplacing)
            {
                // Cross-fade between replacements
                _fadeController.Replacement.StartFadeOut(
                    _config.ReplacementMode.CrossFadeMs / 2, _sampleRate);
            }
            else
            {
                // Fade out pass-through, fade in replacement
                _fadeController.CrossFadeToReplacement(
                    _config.ReplacementMode.FadeInMs,
                    _config.ReplacementMode.FadeOutMs,
                    _sampleRate);
            }

            // Clear the renderer buffer to prevent mixing
            _renderer?.ClearBuffer();

            // Load and start replacement
            if (_capture?.WaveFormat != null)
            {
                _replacementPlayer?.Load(replacementFile, _capture.WaveFormat);
            }

            // Update trigger manager state
            _triggerManager.StartReplacing(triggerId);

            SetState(PipelineState.Replacing, triggerId);
        }

        Log($"Switched to replacement mode: {Path.GetFileName(replacementFile)}");
    }

    private void SwitchToPassThrough()
    {
        lock (_stateLock)
        {
            if (_state == PipelineState.PassThrough)
                return;

            // Start fades
            _fadeController.CrossFadeToPassThrough(
                _config.ReplacementMode.FadeInMs,
                _config.ReplacementMode.FadeOutMs,
                _sampleRate);

            _replacementPlayer?.Unload();
            _matcher?.ClearBuffer();
            _renderer?.ClearBuffer();

            // Update trigger manager and check for queued triggers
            var nextTriggerId = _triggerManager.StopReplacing();

            SetState(PipelineState.PassThrough);

            // Handle queued trigger if any
            if (nextTriggerId != null && _replacementFiles.TryGetValue(nextTriggerId, out var nextFile))
            {
                Log($"Playing queued trigger: {nextTriggerId}");
                SwitchToReplacement(nextTriggerId, nextFile);
                return;
            }
        }

        Log("Switched to pass-through mode");
    }

    private async Task MatchingLoop(CancellationToken ct)
    {
        var silenceTimeout = _config.Detection?.SilenceTimeoutSeconds ?? 2.0f;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(500, ct); // Match every 500ms

                if (_matcher != null)
                {
                    var result = _matcher.RunMatch();

                    if (_config.Verbose && result.Confidence > 0.3f)
                    {
                        Log($"Match check: {result.Confidence:P0}");
                    }
                }

                // Check for silence to return to pass-through
                if (State == PipelineState.Replacing)
                {
                    if (_lastAudioLevel < 0.01f)
                    {
                        var silenceDuration = DateTime.UtcNow - _lastSilenceCheck;
                        if (silenceDuration.TotalSeconds >= silenceTimeout)
                        {
                            Log("Silence detected - returning to pass-through");
                            SwitchToPassThrough();
                        }
                    }
                    else
                    {
                        _lastSilenceCheck = DateTime.UtcNow;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"Matching error: {ex.Message}");
            }
        }
    }

    private void SetState(PipelineState newState, string? mappingId = null)
    {
        var oldState = _state;
        _state = newState;

        StateChanged?.Invoke(this, new StateChangedEventArgs
        {
            OldState = oldState,
            NewState = newState,
            MatchedMappingId = mappingId
        });
    }

    private void Log(string message)
    {
        LogMessage?.Invoke(this, message);
    }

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

        return result;
    }

    private static float CalculateAudioLevel(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        var samples = ConvertToMonoFloats(buffer, bytesRecorded, format);
        if (samples.Length == 0) return 0;

        float sum = 0;
        foreach (var s in samples)
        {
            sum += Math.Abs(s);
        }
        return sum / samples.Length;
    }

    /// <summary>
    /// Get the latest audio snippet for external analysis.
    /// </summary>
    /// <param name="durationSeconds">Duration to retrieve.</param>
    /// <returns>Float array of mono samples at 22050 Hz.</returns>
    public float[] GetLatestSnippet(float durationSeconds)
    {
        return _analyzer?.GetLatestSnippet(durationSeconds) ?? Array.Empty<float>();
    }

    /// <summary>
    /// Get the latest audio snippet as 16-bit PCM bytes.
    /// </summary>
    /// <param name="durationSeconds">Duration to retrieve.</param>
    /// <returns>Byte array of 16-bit PCM samples.</returns>
    public byte[] GetLatestSnippetPcm16(float durationSeconds)
    {
        return _analyzer?.GetLatestSnippetPcm16(durationSeconds) ?? Array.Empty<byte>();
    }

    /// <summary>
    /// Get status of all triggers.
    /// </summary>
    public IEnumerable<(string Id, string Name, TriggerState State, TimeSpan RemainingCooldown)> GetTriggerStatus()
    {
        return _triggerManager.GetStatus();
    }

    /// <summary>
    /// Reset cooldown for a trigger or all triggers.
    /// </summary>
    public void ResetCooldown(string? triggerId = null)
    {
        _triggerManager.CancelCooldown(triggerId);
        _analyzer?.ResetCooldown(triggerId);
    }

    public void Dispose()
    {
        Stop();

        _analyzer?.Dispose();
        _replacementPlayer?.Dispose();
        _capture?.Dispose();
        _renderer?.Dispose();
        _captureDevice?.Dispose();
        _renderDevice?.Dispose();
        _matchingCts?.Dispose();
    }
}
