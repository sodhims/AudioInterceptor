using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioInterceptor.Audio;

/// <summary>
/// Event args for captured audio data.
/// </summary>
public class AudioCapturedEventArgs : EventArgs
{
    public byte[] Buffer { get; }
    public int BytesRecorded { get; }
    public WaveFormat Format { get; }

    public AudioCapturedEventArgs(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        Buffer = buffer;
        BytesRecorded = bytesRecorded;
        Format = format;
    }
}

/// <summary>
/// Captures audio from a WASAPI device (VB-CABLE Input).
/// </summary>
public class AudioCapture : IDisposable
{
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private bool _isCapturing;
    private bool _disposed;

    public event EventHandler<AudioCapturedEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? CaptureStopped;

    public WaveFormat? WaveFormat => _capture?.WaveFormat;
    public bool IsCapturing => _isCapturing;

    /// <summary>
    /// Initialize capture from the specified device.
    /// </summary>
    /// <param name="device">The capture device (VB-CABLE Input).</param>
    /// <param name="latencyMs">Buffer latency in milliseconds.</param>
    public void Initialize(MMDevice device, int latencyMs = 50)
    {
        _device = device;

        // Use WasapiCapture for capture devices
        _capture = new WasapiCapture(device, false, latencyMs);

        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
    }

    /// <summary>
    /// Start capturing audio.
    /// </summary>
    public void Start()
    {
        if (_capture == null)
            throw new InvalidOperationException("Capture not initialized. Call Initialize first.");

        if (_isCapturing) return;

        _capture.StartRecording();
        _isCapturing = true;
    }

    /// <summary>
    /// Stop capturing audio.
    /// </summary>
    public void Stop()
    {
        if (_capture == null || !_isCapturing) return;

        _capture.StopRecording();
        _isCapturing = false;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded > 0 && _capture?.WaveFormat != null)
        {
            // Create a copy of the buffer
            var buffer = new byte[e.BytesRecorded];
            Array.Copy(e.Buffer, buffer, e.BytesRecorded);

            DataAvailable?.Invoke(this, new AudioCapturedEventArgs(
                buffer,
                e.BytesRecorded,
                _capture.WaveFormat
            ));
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        _isCapturing = false;
        CaptureStopped?.Invoke(this, e);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();

        if (_capture != null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            _capture.Dispose();
        }

        _device?.Dispose();
    }
}
