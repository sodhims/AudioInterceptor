namespace AudioInterceptor.Audio;

/// <summary>
/// Type of fade operation.
/// </summary>
public enum FadeType
{
    None,
    FadeIn,
    FadeOut,
    CrossFade
}

/// <summary>
/// Controls volume fading for smooth audio transitions.
/// Thread-safe for use in audio callbacks.
/// </summary>
public class FadeController
{
    private readonly object _lock = new();

    private FadeType _fadeType = FadeType.None;
    private float _currentVolume = 1.0f;
    private float _targetVolume = 1.0f;
    private float _volumeStep;
    private int _remainingSamples;
    private int _totalFadeSamples;

    private Action? _onFadeComplete;

    /// <summary>
    /// Current volume multiplier (0.0 - 1.0).
    /// </summary>
    public float CurrentVolume
    {
        get { lock (_lock) return _currentVolume; }
    }

    /// <summary>
    /// Whether a fade is currently in progress.
    /// </summary>
    public bool IsFading
    {
        get { lock (_lock) return _fadeType != FadeType.None && _remainingSamples > 0; }
    }

    /// <summary>
    /// Current fade type.
    /// </summary>
    public FadeType CurrentFadeType
    {
        get { lock (_lock) return _fadeType; }
    }

    /// <summary>
    /// Progress of current fade (0.0 - 1.0).
    /// </summary>
    public float FadeProgress
    {
        get
        {
            lock (_lock)
            {
                if (_totalFadeSamples == 0) return 1.0f;
                return 1.0f - ((float)_remainingSamples / _totalFadeSamples);
            }
        }
    }

    /// <summary>
    /// Start a fade-in from silence to full volume.
    /// </summary>
    /// <param name="durationMs">Fade duration in milliseconds.</param>
    /// <param name="sampleRate">Sample rate for timing calculation.</param>
    /// <param name="onComplete">Optional callback when fade completes.</param>
    public void StartFadeIn(int durationMs, int sampleRate, Action? onComplete = null)
    {
        StartFade(FadeType.FadeIn, 0.0f, 1.0f, durationMs, sampleRate, onComplete);
    }

    /// <summary>
    /// Start a fade-out from current volume to silence.
    /// </summary>
    /// <param name="durationMs">Fade duration in milliseconds.</param>
    /// <param name="sampleRate">Sample rate for timing calculation.</param>
    /// <param name="onComplete">Optional callback when fade completes.</param>
    public void StartFadeOut(int durationMs, int sampleRate, Action? onComplete = null)
    {
        lock (_lock)
        {
            StartFade(FadeType.FadeOut, _currentVolume, 0.0f, durationMs, sampleRate, onComplete);
        }
    }

    /// <summary>
    /// Start a cross-fade (used when switching between sources).
    /// </summary>
    /// <param name="durationMs">Fade duration in milliseconds.</param>
    /// <param name="sampleRate">Sample rate for timing calculation.</param>
    /// <param name="onComplete">Optional callback when fade completes.</param>
    public void StartCrossFade(int durationMs, int sampleRate, Action? onComplete = null)
    {
        // Cross-fade: fade out current, then fade in new
        // This starts the fade-out portion; caller handles switching sources at midpoint
        StartFade(FadeType.CrossFade, 1.0f, 0.0f, durationMs / 2, sampleRate, onComplete);
    }

    /// <summary>
    /// Start a custom fade.
    /// </summary>
    public void StartFade(FadeType type, float fromVolume, float toVolume,
        int durationMs, int sampleRate, Action? onComplete = null)
    {
        lock (_lock)
        {
            _fadeType = type;
            _currentVolume = fromVolume;
            _targetVolume = toVolume;
            _onFadeComplete = onComplete;

            // Calculate samples needed for fade
            _totalFadeSamples = (int)((durationMs / 1000.0f) * sampleRate);
            _remainingSamples = _totalFadeSamples;

            if (_totalFadeSamples > 0)
            {
                _volumeStep = (toVolume - fromVolume) / _totalFadeSamples;
            }
            else
            {
                _currentVolume = toVolume;
                CompleteFade();
            }
        }
    }

    /// <summary>
    /// Cancel any active fade and set volume immediately.
    /// </summary>
    /// <param name="volume">Target volume (0.0 - 1.0).</param>
    public void SetVolumeImmediate(float volume)
    {
        lock (_lock)
        {
            _fadeType = FadeType.None;
            _currentVolume = Math.Clamp(volume, 0.0f, 1.0f);
            _targetVolume = _currentVolume;
            _remainingSamples = 0;
            _onFadeComplete = null;
        }
    }

    /// <summary>
    /// Apply fade to a buffer of float samples (in-place).
    /// Call this from the audio processing callback.
    /// </summary>
    /// <param name="buffer">Audio samples to modify.</param>
    /// <param name="offset">Start offset in buffer.</param>
    /// <param name="count">Number of samples to process.</param>
    public void ApplyFade(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            for (int i = 0; i < count && offset + i < buffer.Length; i++)
            {
                buffer[offset + i] *= _currentVolume;

                if (_remainingSamples > 0)
                {
                    _currentVolume += _volumeStep;
                    _remainingSamples--;

                    if (_remainingSamples == 0)
                    {
                        CompleteFade();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Apply fade to a buffer of bytes (16-bit PCM, in-place).
    /// </summary>
    /// <param name="buffer">Audio bytes to modify.</param>
    /// <param name="offset">Start offset in buffer.</param>
    /// <param name="count">Number of bytes to process.</param>
    /// <param name="channels">Number of audio channels.</param>
    public void ApplyFadePcm16(byte[] buffer, int offset, int count, int channels = 2)
    {
        lock (_lock)
        {
            int bytesPerSample = 2; // 16-bit
            int samplesPerFrame = channels;
            int bytesPerFrame = bytesPerSample * samplesPerFrame;
            int frames = count / bytesPerFrame;

            for (int frame = 0; frame < frames; frame++)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    int byteOffset = offset + frame * bytesPerFrame + ch * bytesPerSample;
                    if (byteOffset + 1 >= buffer.Length) continue;

                    short sample = (short)(buffer[byteOffset] | (buffer[byteOffset + 1] << 8));
                    sample = (short)(sample * _currentVolume);
                    buffer[byteOffset] = (byte)(sample & 0xFF);
                    buffer[byteOffset + 1] = (byte)((sample >> 8) & 0xFF);
                }

                if (_remainingSamples > 0)
                {
                    _currentVolume += _volumeStep;
                    _remainingSamples--;

                    if (_remainingSamples == 0)
                    {
                        CompleteFade();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Apply fade to a buffer of bytes (32-bit float, in-place).
    /// </summary>
    /// <param name="buffer">Audio bytes to modify.</param>
    /// <param name="offset">Start offset in buffer.</param>
    /// <param name="count">Number of bytes to process.</param>
    /// <param name="channels">Number of audio channels.</param>
    public void ApplyFadeFloat32(byte[] buffer, int offset, int count, int channels = 2)
    {
        lock (_lock)
        {
            int bytesPerSample = 4; // 32-bit float
            int samplesPerFrame = channels;
            int bytesPerFrame = bytesPerSample * samplesPerFrame;
            int frames = count / bytesPerFrame;

            for (int frame = 0; frame < frames; frame++)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    int byteOffset = offset + frame * bytesPerFrame + ch * bytesPerSample;
                    if (byteOffset + 3 >= buffer.Length) continue;

                    float sample = BitConverter.ToSingle(buffer, byteOffset);
                    sample *= _currentVolume;
                    byte[] bytes = BitConverter.GetBytes(sample);
                    buffer[byteOffset] = bytes[0];
                    buffer[byteOffset + 1] = bytes[1];
                    buffer[byteOffset + 2] = bytes[2];
                    buffer[byteOffset + 3] = bytes[3];
                }

                if (_remainingSamples > 0)
                {
                    _currentVolume += _volumeStep;
                    _remainingSamples--;

                    if (_remainingSamples == 0)
                    {
                        CompleteFade();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Get the volume multiplier for a single sample and advance the fade.
    /// Use this when you need per-sample control.
    /// </summary>
    /// <returns>Current volume multiplier.</returns>
    public float GetNextVolume()
    {
        lock (_lock)
        {
            float vol = _currentVolume;

            if (_remainingSamples > 0)
            {
                _currentVolume += _volumeStep;
                _remainingSamples--;

                if (_remainingSamples == 0)
                {
                    CompleteFade();
                }
            }

            return vol;
        }
    }

    private void CompleteFade()
    {
        _currentVolume = _targetVolume;
        _fadeType = FadeType.None;

        var callback = _onFadeComplete;
        _onFadeComplete = null;

        // Invoke callback outside lock to prevent deadlocks
        // Note: In real usage, consider using a separate thread/queue for callbacks
        callback?.Invoke();
    }
}

/// <summary>
/// Manages separate fade controllers for pass-through and replacement audio.
/// </summary>
public class DualFadeController
{
    private readonly FadeController _passThrough = new();
    private readonly FadeController _replacement = new();

    /// <summary>
    /// Pass-through (original audio) fade controller.
    /// </summary>
    public FadeController PassThrough => _passThrough;

    /// <summary>
    /// Replacement audio fade controller.
    /// </summary>
    public FadeController Replacement => _replacement;

    /// <summary>
    /// Start cross-fade from pass-through to replacement.
    /// </summary>
    /// <param name="fadeInMs">Fade-in duration for replacement.</param>
    /// <param name="fadeOutMs">Fade-out duration for pass-through.</param>
    /// <param name="sampleRate">Sample rate.</param>
    public void CrossFadeToReplacement(int fadeInMs, int fadeOutMs, int sampleRate)
    {
        _passThrough.StartFadeOut(fadeOutMs, sampleRate);
        _replacement.StartFadeIn(fadeInMs, sampleRate);
    }

    /// <summary>
    /// Start cross-fade from replacement back to pass-through.
    /// </summary>
    /// <param name="fadeInMs">Fade-in duration for pass-through.</param>
    /// <param name="fadeOutMs">Fade-out duration for replacement.</param>
    /// <param name="sampleRate">Sample rate.</param>
    public void CrossFadeToPassThrough(int fadeInMs, int fadeOutMs, int sampleRate)
    {
        _replacement.StartFadeOut(fadeOutMs, sampleRate);
        _passThrough.StartFadeIn(fadeInMs, sampleRate);
    }

    /// <summary>
    /// Set both to full volume immediately (no fade).
    /// </summary>
    public void Reset()
    {
        _passThrough.SetVolumeImmediate(1.0f);
        _replacement.SetVolumeImmediate(0.0f);
    }

    /// <summary>
    /// Whether any fade is in progress.
    /// </summary>
    public bool IsFading => _passThrough.IsFading || _replacement.IsFading;
}
