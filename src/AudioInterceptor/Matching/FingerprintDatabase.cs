using NAudio.Wave;
using AudioInterceptor.Config;

namespace AudioInterceptor.Matching;

/// <summary>
/// Stores and manages fingerprints for all trigger songs.
/// </summary>
public class FingerprintDatabase
{
    private readonly Dictionary<string, AudioFingerprint> _fingerprints = new();
    private readonly FingerprintGenerator _generator;

    public FingerprintDatabase(FingerprintGenerator? generator = null)
    {
        _generator = generator ?? new FingerprintGenerator();
    }

    /// <summary>
    /// Number of fingerprints in the database.
    /// </summary>
    public int Count => _fingerprints.Count;

    /// <summary>
    /// Get all fingerprints.
    /// </summary>
    public IEnumerable<AudioFingerprint> Fingerprints => _fingerprints.Values;

    /// <summary>
    /// Load fingerprints from song mappings.
    /// </summary>
    public async Task LoadFromMappingsAsync(IEnumerable<SongMapping> mappings,
        IProgress<string>? progress = null)
    {
        foreach (var mapping in mappings.Where(m => m.Enabled))
        {
            if (!File.Exists(mapping.TriggerFile))
            {
                progress?.Report($"Warning: Trigger file not found: {mapping.TriggerFile}");
                continue;
            }

            try
            {
                progress?.Report($"Loading fingerprint for: {mapping.Name}");
                var fingerprint = await LoadFingerprintAsync(mapping.TriggerFile, mapping.Id);
                _fingerprints[mapping.Id] = fingerprint;
                progress?.Report($"  Loaded: {fingerprint.Duration.TotalSeconds:F1}s, " +
                    $"{fingerprint.SpectralFrames.Count} frames");
            }
            catch (Exception ex)
            {
                progress?.Report($"Error loading {mapping.TriggerFile}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Load a fingerprint from an audio file.
    /// </summary>
    public async Task<AudioFingerprint> LoadFingerprintAsync(string filePath, string? mappingId = null)
    {
        return await Task.Run(() =>
        {
            using var reader = new AudioFileReader(filePath);

            // Convert to mono float samples
            var samples = ReadAllSamplesAsMono(reader);

            return _generator.Generate(samples, reader.WaveFormat.SampleRate, filePath, mappingId);
        });
    }

    /// <summary>
    /// Get fingerprint by mapping ID.
    /// </summary>
    public AudioFingerprint? GetFingerprint(string mappingId)
    {
        return _fingerprints.TryGetValue(mappingId, out var fp) ? fp : null;
    }

    /// <summary>
    /// Clear all fingerprints.
    /// </summary>
    public void Clear()
    {
        _fingerprints.Clear();
    }

    private static float[] ReadAllSamplesAsMono(AudioFileReader reader)
    {
        var samples = new List<float>();
        var buffer = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
        int samplesRead;

        while ((samplesRead = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            // Convert to mono by averaging channels
            int channels = reader.WaveFormat.Channels;
            for (int i = 0; i < samplesRead; i += channels)
            {
                float sum = 0;
                for (int c = 0; c < channels && i + c < samplesRead; c++)
                {
                    sum += buffer[i + c];
                }
                samples.Add(sum / channels);
            }
        }

        return samples.ToArray();
    }
}
