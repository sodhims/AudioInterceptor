using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioInterceptor.Audio;

/// <summary>
/// Renders audio to speakers via WASAPI.
/// Uses a buffered approach to handle incoming audio chunks.
/// </summary>
public class AudioRenderer : IDisposable
{
    private WasapiOut? _wasapiOut;
    private BufferedWaveProvider? _bufferedProvider;
    private MMDevice? _device;
    private bool _isPlaying;
    private bool _disposed;
    private readonly object _lock = new();

    public bool IsPlaying => _isPlaying;
    public WaveFormat? WaveFormat => _bufferedProvider?.WaveFormat;

    /// <summary>
    /// Initialize renderer for the specified device and format.
    /// </summary>
    /// <param name="device">The render device (speakers).</param>
    /// <param name="waveFormat">The audio format to use.</param>
    /// <param name="latencyMs">Playback latency in milliseconds.</param>
    public void Initialize(MMDevice device, WaveFormat waveFormat, int latencyMs = 50)
    {
        lock (_lock)
        {
            _device = device;

            // Create buffered provider with the capture format
            _bufferedProvider = new BufferedWaveProvider(waveFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(2),
                DiscardOnBufferOverflow = true
            };

            // Use shared mode for better compatibility
            _wasapiOut = new WasapiOut(device, AudioClientShareMode.Shared, true, latencyMs);
            _wasapiOut.Init(_bufferedProvider);
        }
    }

    /// <summary>
    /// Start audio playback.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_wasapiOut == null)
                throw new InvalidOperationException("Renderer not initialized.");

            if (_isPlaying) return;

            _wasapiOut.Play();
            _isPlaying = true;
        }
    }

    /// <summary>
    /// Stop audio playback.
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_wasapiOut == null || !_isPlaying) return;

            _wasapiOut.Stop();
            _isPlaying = false;
        }
    }

    /// <summary>
    /// Add audio samples to the playback buffer.
    /// </summary>
    public void AddSamples(byte[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            _bufferedProvider?.AddSamples(buffer, offset, count);
        }
    }

    /// <summary>
    /// Clear the playback buffer.
    /// </summary>
    public void ClearBuffer()
    {
        lock (_lock)
        {
            _bufferedProvider?.ClearBuffer();
        }
    }

    /// <summary>
    /// Get the current buffered duration.
    /// </summary>
    public TimeSpan BufferedDuration
    {
        get
        {
            lock (_lock)
            {
                return _bufferedProvider?.BufferedDuration ?? TimeSpan.Zero;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_lock)
        {
            Stop();
            _wasapiOut?.Dispose();
            _device?.Dispose();
        }
    }
}
