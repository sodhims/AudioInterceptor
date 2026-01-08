using NAudio.Wave;

namespace AudioInterceptor.Audio;

/// <summary>
/// Manages loading and streaming of replacement audio files.
/// </summary>
public class ReplacementPlayer : IDisposable
{
    private AudioFileReader? _reader;
    private WaveFormat? _targetFormat;
    private MediaFoundationResampler? _resampler;
    private bool _disposed;
    private readonly object _lock = new();

    /// <summary>
    /// Whether a replacement file is loaded.
    /// </summary>
    public bool IsLoaded => _reader != null;

    /// <summary>
    /// Whether playback has reached the end.
    /// </summary>
    public bool IsComplete { get; private set; }

    /// <summary>
    /// Currently loaded file path.
    /// </summary>
    public string? CurrentFile { get; private set; }

    /// <summary>
    /// Duration of the loaded file.
    /// </summary>
    public TimeSpan Duration => _reader?.TotalTime ?? TimeSpan.Zero;

    /// <summary>
    /// Current playback position.
    /// </summary>
    public TimeSpan Position => _reader?.CurrentTime ?? TimeSpan.Zero;

    /// <summary>
    /// Load a replacement audio file.
    /// </summary>
    /// <param name="filePath">Path to the audio file.</param>
    /// <param name="targetFormat">Target format to convert to.</param>
    public void Load(string filePath, WaveFormat targetFormat)
    {
        lock (_lock)
        {
            Unload();

            _reader = new AudioFileReader(filePath);
            _targetFormat = targetFormat;
            CurrentFile = filePath;
            IsComplete = false;

            // Create resampler if format conversion is needed
            if (!FormatMatches(_reader.WaveFormat, targetFormat))
            {
                _resampler = new MediaFoundationResampler(_reader, targetFormat);
            }
        }
    }

    /// <summary>
    /// Unload the current file.
    /// </summary>
    public void Unload()
    {
        lock (_lock)
        {
            _resampler?.Dispose();
            _resampler = null;

            _reader?.Dispose();
            _reader = null;

            CurrentFile = null;
            IsComplete = false;
        }
    }

    /// <summary>
    /// Reset playback to the beginning.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            if (_reader != null)
            {
                _reader.Position = 0;
                IsComplete = false;
            }
        }
    }

    /// <summary>
    /// Read samples from the replacement file.
    /// </summary>
    /// <param name="buffer">Buffer to fill.</param>
    /// <param name="offset">Offset in buffer.</param>
    /// <param name="count">Number of bytes to read.</param>
    /// <returns>Number of bytes read.</returns>
    public int Read(byte[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            if (_reader == null)
                return 0;

            int bytesRead;

            if (_resampler != null)
            {
                bytesRead = _resampler.Read(buffer, offset, count);
            }
            else
            {
                // Read directly and convert to bytes
                int samplesNeeded = count / sizeof(float);
                var floatBuffer = new float[samplesNeeded];
                int samplesRead = _reader.Read(floatBuffer, 0, samplesNeeded);

                bytesRead = samplesRead * sizeof(float);
                Buffer.BlockCopy(floatBuffer, 0, buffer, offset, bytesRead);
            }

            if (bytesRead == 0)
            {
                IsComplete = true;
            }

            return bytesRead;
        }
    }

    /// <summary>
    /// Read samples as float array (for mixing).
    /// </summary>
    public int ReadSamples(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            if (_reader == null)
                return 0;

            int samplesRead;

            if (_resampler != null)
            {
                // Read bytes and convert
                var byteBuffer = new byte[count * sizeof(float)];
                int bytesRead = _resampler.Read(byteBuffer, 0, byteBuffer.Length);
                samplesRead = bytesRead / sizeof(float);

                for (int i = 0; i < samplesRead; i++)
                {
                    buffer[offset + i] = BitConverter.ToSingle(byteBuffer, i * sizeof(float));
                }
            }
            else
            {
                samplesRead = _reader.Read(buffer, offset, count);
            }

            if (samplesRead == 0)
            {
                IsComplete = true;
            }

            return samplesRead;
        }
    }

    private static bool FormatMatches(WaveFormat a, WaveFormat b)
    {
        return a.SampleRate == b.SampleRate &&
               a.Channels == b.Channels &&
               a.BitsPerSample == b.BitsPerSample;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_lock)
        {
            Unload();
        }
    }
}
