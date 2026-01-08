using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudioInterceptor.Config;

/// <summary>
/// Represents a trigger mapping with its own threshold and cooldown.
/// </summary>
public class TriggerConfig
{
    /// <summary>
    /// Unique identifier for this trigger.
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Display name for this trigger.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Path to the trigger audio file (used to generate fingerprint).
    /// </summary>
    [JsonPropertyName("triggerAudioPath")]
    public string TriggerAudioPath { get; set; } = string.Empty;

    /// <summary>
    /// Path to the replacement audio file to play when trigger is detected.
    /// </summary>
    [JsonPropertyName("replacementAudioPath")]
    public string ReplacementAudioPath { get; set; } = string.Empty;

    /// <summary>
    /// Confidence threshold for this specific trigger (0.0 - 1.0).
    /// </summary>
    [JsonPropertyName("threshold")]
    public float Threshold { get; set; } = 0.1f;

    /// <summary>
    /// Cooldown in seconds after triggering before this trigger can fire again.
    /// </summary>
    [JsonPropertyName("cooldownSeconds")]
    public float CooldownSeconds { get; set; } = 60f;

    /// <summary>
    /// Whether this trigger is enabled.
    /// </summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Legacy song mapping for backwards compatibility.
/// </summary>
public class SongMapping
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("triggerFile")]
    public string TriggerFile { get; set; } = string.Empty;

    [JsonPropertyName("replacementFile")]
    public string ReplacementFile { get; set; } = string.Empty;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Convert to new TriggerConfig format.
    /// </summary>
    public TriggerConfig ToTriggerConfig() => new()
    {
        Id = Id,
        Name = Name,
        TriggerAudioPath = TriggerFile,
        ReplacementAudioPath = ReplacementFile,
        Enabled = Enabled
    };
}

/// <summary>
/// Audio device configuration with substring matching.
/// </summary>
public class DeviceConfig
{
    /// <summary>
    /// Substring to match in capture device name (e.g., "CABLE Input").
    /// Use "default" for system default.
    /// </summary>
    [JsonPropertyName("captureDeviceNameContains")]
    public string CaptureDeviceNameContains { get; set; } = "CABLE Input";

    /// <summary>
    /// Substring to match in render device name (e.g., "Speakers").
    /// Use "default" for system default.
    /// </summary>
    [JsonPropertyName("renderDeviceNameContains")]
    public string RenderDeviceNameContains { get; set; } = "default";

    // Legacy properties for backwards compatibility
    [JsonPropertyName("captureDevice")]
    public string? CaptureDevice { get; set; }

    [JsonPropertyName("renderDevice")]
    public string? RenderDevice { get; set; }

    /// <summary>
    /// Get effective capture device string (new or legacy).
    /// </summary>
    [JsonIgnore]
    public string EffectiveCaptureDevice =>
        !string.IsNullOrEmpty(CaptureDeviceNameContains) ? CaptureDeviceNameContains :
        !string.IsNullOrEmpty(CaptureDevice) ? CaptureDevice : "default";

    /// <summary>
    /// Get effective render device string (new or legacy).
    /// </summary>
    [JsonIgnore]
    public string EffectiveRenderDevice =>
        !string.IsNullOrEmpty(RenderDeviceNameContains) ? RenderDeviceNameContains :
        !string.IsNullOrEmpty(RenderDevice) ? RenderDevice : "default";
}

/// <summary>
/// Replacement playback settings.
/// </summary>
public class ReplacementModeConfig
{
    /// <summary>
    /// Whether to loop the replacement audio.
    /// </summary>
    [JsonPropertyName("loop")]
    public bool Loop { get; set; } = false;

    /// <summary>
    /// Fade-in duration in milliseconds when starting replacement.
    /// </summary>
    [JsonPropertyName("fadeInMs")]
    public int FadeInMs { get; set; } = 100;

    /// <summary>
    /// Fade-out duration in milliseconds when stopping replacement.
    /// </summary>
    [JsonPropertyName("fadeOutMs")]
    public int FadeOutMs { get; set; } = 100;

    /// <summary>
    /// Cross-fade duration when switching between tracks.
    /// </summary>
    [JsonPropertyName("crossFadeMs")]
    public int CrossFadeMs { get; set; } = 200;
}

/// <summary>
/// Analysis and detection settings.
/// </summary>
public class AnalysisConfig
{
    /// <summary>
    /// Duration of audio snippet to analyze (seconds).
    /// </summary>
    [JsonPropertyName("snippetSeconds")]
    public float SnippetSeconds { get; set; } = 6f;

    /// <summary>
    /// Interval between analysis runs (seconds).
    /// </summary>
    [JsonPropertyName("pollSeconds")]
    public float PollSeconds { get; set; } = 2f;

    /// <summary>
    /// Analysis sample rate (Hz). Lower = faster processing.
    /// </summary>
    [JsonPropertyName("sampleRate")]
    public int SampleRate { get; set; } = 22050;

    /// <summary>
    /// Ring buffer duration (seconds).
    /// </summary>
    [JsonPropertyName("bufferSeconds")]
    public float BufferSeconds { get; set; } = 10f;

    /// <summary>
    /// Minimum number of matching hashes for a valid detection.
    /// </summary>
    [JsonPropertyName("minMatchingHashes")]
    public int MinMatchingHashes { get; set; } = 10;

    /// <summary>
    /// Default confidence threshold if not specified per-trigger.
    /// </summary>
    [JsonPropertyName("defaultThreshold")]
    public float DefaultThreshold { get; set; } = 0.1f;

    /// <summary>
    /// Default cooldown if not specified per-trigger.
    /// </summary>
    [JsonPropertyName("defaultCooldownSeconds")]
    public float DefaultCooldownSeconds { get; set; } = 60f;
}

/// <summary>
/// Behavior when a different trigger is detected during replacement.
/// </summary>
public enum InterruptPolicy
{
    /// <summary>
    /// Ignore new triggers while replacing.
    /// </summary>
    Ignore,

    /// <summary>
    /// Switch to the new trigger's replacement immediately.
    /// </summary>
    Switch,

    /// <summary>
    /// Queue the new trigger to play after current replacement.
    /// </summary>
    Queue
}

/// <summary>
/// Legacy detection config for backwards compatibility.
/// </summary>
public class DetectionConfig
{
    [JsonPropertyName("matchThreshold")]
    public float MatchThreshold { get; set; } = 0.65f;

    [JsonPropertyName("windowSizeSeconds")]
    public float WindowSizeSeconds { get; set; } = 3.0f;

    [JsonPropertyName("minConsecutiveMatches")]
    public int MinConsecutiveMatches { get; set; } = 2;

    [JsonPropertyName("silenceTimeoutSeconds")]
    public float SilenceTimeoutSeconds { get; set; } = 2.0f;
}

/// <summary>
/// Main application configuration.
/// </summary>
public class AppConfig
{
    [JsonPropertyName("devices")]
    public DeviceConfig Devices { get; set; } = new();

    [JsonPropertyName("triggers")]
    public List<TriggerConfig> Triggers { get; set; } = new();

    [JsonPropertyName("replacementMode")]
    public ReplacementModeConfig ReplacementMode { get; set; } = new();

    [JsonPropertyName("analysis")]
    public AnalysisConfig Analysis { get; set; } = new();

    /// <summary>
    /// Policy for handling new triggers during replacement.
    /// </summary>
    [JsonPropertyName("interruptPolicy")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public InterruptPolicy InterruptPolicy { get; set; } = InterruptPolicy.Ignore;

    /// <summary>
    /// Latency in milliseconds for audio pipeline.
    /// </summary>
    [JsonPropertyName("latencyMs")]
    public int LatencyMs { get; set; } = 50;

    /// <summary>
    /// Enable verbose logging.
    /// </summary>
    [JsonPropertyName("verbose")]
    public bool Verbose { get; set; } = false;

    // Legacy properties for backwards compatibility
    [JsonPropertyName("detection")]
    public DetectionConfig? Detection { get; set; }

    [JsonPropertyName("songMappings")]
    public List<SongMapping>? SongMappings { get; set; }

    /// <summary>
    /// Get all effective triggers (new format + converted legacy).
    /// </summary>
    [JsonIgnore]
    public IEnumerable<TriggerConfig> EffectiveTriggers
    {
        get
        {
            foreach (var trigger in Triggers)
            {
                yield return trigger;
            }

            // Convert legacy song mappings
            if (SongMappings != null)
            {
                foreach (var mapping in SongMappings)
                {
                    yield return mapping.ToTriggerConfig();
                }
            }
        }
    }
}

/// <summary>
/// Manages loading and saving of application configuration.
/// </summary>
public static class ConfigManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static AppConfig Load(string path = "config.json")
    {
        if (!File.Exists(path))
        {
            var defaultConfig = CreateDefaultConfig();
            Save(defaultConfig, path);
            return defaultConfig;
        }

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? CreateDefaultConfig();
    }

    public static void Save(AppConfig config, string path = "config.json")
    {
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(path, json);
    }

    public static AppConfig CreateDefaultConfig()
    {
        return new AppConfig
        {
            Devices = new DeviceConfig
            {
                CaptureDeviceNameContains = "CABLE Input",
                RenderDeviceNameContains = "default"
            },
            Triggers = new List<TriggerConfig>
            {
                new()
                {
                    Id = "example-trigger",
                    Name = "Example Trigger",
                    TriggerAudioPath = "triggers/song_a.wav",
                    ReplacementAudioPath = "replacements/song_b.wav",
                    Threshold = 0.1f,
                    CooldownSeconds = 60f,
                    Enabled = false
                }
            },
            ReplacementMode = new ReplacementModeConfig
            {
                Loop = false,
                FadeInMs = 100,
                FadeOutMs = 100,
                CrossFadeMs = 200
            },
            Analysis = new AnalysisConfig
            {
                SnippetSeconds = 6f,
                PollSeconds = 2f,
                SampleRate = 22050,
                BufferSeconds = 10f,
                MinMatchingHashes = 10,
                DefaultThreshold = 0.1f,
                DefaultCooldownSeconds = 60f
            },
            InterruptPolicy = InterruptPolicy.Ignore,
            LatencyMs = 50,
            Verbose = false
        };
    }

    /// <summary>
    /// Create example config JSON string for documentation.
    /// </summary>
    public static string GetExampleConfigJson()
    {
        var example = CreateDefaultConfig();
        example.Triggers = new List<TriggerConfig>
        {
            new()
            {
                Id = "annoying-ad-1",
                Name = "Annoying Ad Jingle",
                TriggerAudioPath = "triggers/ad_jingle.wav",
                ReplacementAudioPath = "replacements/silence.wav",
                Threshold = 0.15f,
                CooldownSeconds = 120f,
                Enabled = true
            },
            new()
            {
                Id = "song-swap-1",
                Name = "Song to Replace",
                TriggerAudioPath = "triggers/original_song.mp3",
                ReplacementAudioPath = "replacements/better_version.mp3",
                Threshold = 0.1f,
                CooldownSeconds = 60f,
                Enabled = true
            }
        };
        return JsonSerializer.Serialize(example, JsonOptions);
    }
}
