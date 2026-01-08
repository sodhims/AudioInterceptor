# AudioInterceptor

A real-time audio interception and replacement system that detects trigger audio (songs, jingles, ads) and seamlessly replaces them with alternative audio.

## Features

- **Audio Fingerprinting**: Shazam-like spectral peak hashing for robust audio identification
- **Real-time Detection**: Continuous monitoring with configurable analysis intervals
- **Smooth Transitions**: Configurable fade-in/fade-out for seamless audio switching
- **Per-Trigger State Machines**: Individual cooldown and threshold settings for each trigger
- **Interrupt Policies**: Configure behavior when new triggers are detected during replacement
- **Device Auto-Selection**: Automatic device matching with interactive fallback

## Requirements

- Windows 10/11
- .NET 8.0 Runtime
- Virtual Audio Cable (VB-CABLE or similar) for audio routing
- NAudio library (included via NuGet)

## Setup

### Audio Routing

1. Install [VB-CABLE](https://vb-audio.com/Cable/) or similar virtual audio cable
2. Set your application's audio output to "CABLE Input"
3. Configure AudioInterceptor to capture from "CABLE Input" and output to your speakers

```
[Application] --> [VB-CABLE Input] --> [AudioInterceptor] --> [Speakers]
```

### Configuration

Create a `config.json` file in the application directory:

```json
{
  "devices": {
    "captureDeviceNameContains": "CABLE Input",
    "renderDeviceNameContains": "Speakers"
  },
  "triggers": [
    {
      "id": "annoying-ad-1",
      "name": "Annoying Ad Jingle",
      "triggerAudioPath": "triggers/ad_jingle.wav",
      "replacementAudioPath": "replacements/silence.wav",
      "threshold": 0.15,
      "cooldownSeconds": 120,
      "enabled": true
    },
    {
      "id": "song-swap-1",
      "name": "Song to Replace",
      "triggerAudioPath": "triggers/original_song.mp3",
      "replacementAudioPath": "replacements/better_version.mp3",
      "threshold": 0.1,
      "cooldownSeconds": 60,
      "enabled": true
    }
  ],
  "replacementMode": {
    "loop": false,
    "fadeInMs": 100,
    "fadeOutMs": 100,
    "crossFadeMs": 200
  },
  "analysis": {
    "snippetSeconds": 6,
    "pollSeconds": 2,
    "sampleRate": 22050,
    "bufferSeconds": 10,
    "minMatchingHashes": 10,
    "defaultThreshold": 0.1,
    "defaultCooldownSeconds": 60
  },
  "interruptPolicy": "Ignore",
  "latencyMs": 50,
  "verbose": false
}
```

## Configuration Reference

### Devices

| Field | Description | Default |
|-------|-------------|---------|
| `captureDeviceNameContains` | Substring to match capture device name | `"CABLE Input"` |
| `renderDeviceNameContains` | Substring to match output device name | `"default"` |

Use `"default"` to use the system default device.

### Triggers

Each trigger defines a detection-replacement pair:

| Field | Description | Default |
|-------|-------------|---------|
| `id` | Unique identifier | Auto-generated |
| `name` | Display name for logging | Empty |
| `triggerAudioPath` | Path to the audio file to detect | Required |
| `replacementAudioPath` | Path to the replacement audio | Required |
| `threshold` | Confidence threshold (0.0-1.0) | `0.1` |
| `cooldownSeconds` | Seconds before this trigger can fire again | `60` |
| `enabled` | Whether this trigger is active | `true` |

### Replacement Mode

| Field | Description | Default |
|-------|-------------|---------|
| `loop` | Loop replacement audio until trigger ends | `false` |
| `fadeInMs` | Fade-in duration when starting replacement | `100` |
| `fadeOutMs` | Fade-out duration when stopping replacement | `100` |
| `crossFadeMs` | Cross-fade duration when switching tracks | `200` |

### Analysis

| Field | Description | Default |
|-------|-------------|---------|
| `snippetSeconds` | Duration of audio to analyze each cycle | `6` |
| `pollSeconds` | Interval between analysis cycles | `2` |
| `sampleRate` | Analysis sample rate (Hz) | `22050` |
| `bufferSeconds` | Ring buffer duration | `10` |
| `minMatchingHashes` | Minimum hash matches for detection | `10` |
| `defaultThreshold` | Default confidence threshold | `0.1` |
| `defaultCooldownSeconds` | Default cooldown period | `60` |

### Interrupt Policy

Controls behavior when a new trigger is detected while replacement is playing:

| Value | Behavior |
|-------|----------|
| `Ignore` | Ignore new triggers until current replacement completes |
| `Switch` | Immediately switch to the new trigger's replacement |
| `Queue` | Queue the new trigger to play after current replacement |

## Trigger State Machine

Each trigger maintains its own state:

```
     +---------------------------------------------+
     |                                             |
     v                                             |
  [Idle] --detect--> [Detected] --start--> [Replacing]
     ^                                             |
     |                                             |
     +------------ [Cooldown] <--------------------+
                      |  ^
                      |  | cooldown expires
                      +--+
```

- **Idle**: Waiting for detection
- **Detected**: Trigger matched, preparing to replace
- **Replacing**: Replacement audio is playing
- **Cooldown**: Waiting before trigger can fire again

## Audio Fingerprinting

The system uses a Shazam-like algorithm:

1. **STFT**: Convert audio to spectrogram (2048-sample window, 512-sample hop)
2. **Peak Detection**: Find local maxima in log-magnitude spectrogram
3. **Hash Generation**: Create hashes from peak pairs in target zones
4. **Matching**: Vote-based matching with time offset verification

### Hash Format (32-bit)

```
| Bits 0-9   | Bits 10-19  | Bits 20-31 |
| freq1 (10) | freq2 (10)  | deltaT (12)|
```

## Installation

### Prerequisites

- Windows 10/11 (x64)
- [.NET 8.0 Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (or SDK for building)
- [VB-CABLE Virtual Audio](https://vb-audio.com/Cable/) or similar

### Build from Source

```bash
# Clone the repository
git clone https://github.com/sodhims/AudioInterceptor.git
cd AudioInterceptor

# Build
dotnet build src/AudioInterceptor

# Run
dotnet run --project src/AudioInterceptor
```

### Publish as Single Executable

```bash
# Publish self-contained single-file executable
dotnet publish src/AudioInterceptor -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish

# The executable will be at: publish/AudioInterceptor.exe
```

### Publish Options

| Option | Command |
|--------|---------|
| Framework-dependent (smaller, needs .NET installed) | `dotnet publish -c Release -r win-x64 -o publish` |
| Self-contained single file (~80MB) | `dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish` |
| Trimmed (smaller, may break reflection) | Add `-p:PublishTrimmed=true` |

## Usage

### Interactive Mode (TUI Menu)

```bash
AudioInterceptor
```

This opens an interactive menu where you can:
- Select audio devices
- View configured triggers
- Toggle dry-run mode
- Start/stop the pipeline

### Command Line Options

```bash
AudioInterceptor [OPTIONS]

OPTIONS:
    -h, --help          Show help message
    -l, --list-devices  List available audio devices
    -c, --config PATH   Path to config.json (default: ./config.json)
    -n, --dry-run       Detect triggers but don't replace audio
    -v, --verbose       Enable verbose logging
    -s, --start         Auto-start pipeline (skip menu)
    --version           Show version
```

### Examples

```bash
# Interactive menu
AudioInterceptor

# Auto-start with default config
AudioInterceptor --start

# Use custom config file
AudioInterceptor -c myconfig.json

# Test detection without replacement (dry run)
AudioInterceptor --dry-run --verbose

# List audio devices
AudioInterceptor --list-devices
```

### Runtime Controls

While the pipeline is running:

| Key | Action |
|-----|--------|
| `P` | Force pass-through mode |
| `T` | Show trigger status |
| `S` | Show statistics |
| `V` | Toggle verbose logging |
| `R` | Reset all cooldowns |
| `Q` | Stop and quit |

### Dry Run Mode

Use `--dry-run` or `-n` to test detection without actually replacing audio:

```bash
AudioInterceptor --dry-run --verbose
```

In dry run mode:
- Audio fingerprinting and detection work normally
- Matches are logged with `[DRY RUN] Would trigger replacement`
- No audio is replaced - pass-through continues

## Logging

Enable verbose logging in config for detailed output:

```
[14:32:15] Analyzer: track_001 (no match, conf=3%, hashes=5/1234)
[14:32:17] Analyzer: track_001 (MATCH, conf=15%, hashes=185/1234)
[14:32:17] TRIGGER: track_001 (confidence: 15%, hashes: 185)
Switched to replacement mode: replacement_001.wav
[14:32:19] Analyzer: track_001 (COOLDOWN, conf=18%, hashes=221/1234)
```

## Preparing Trigger Audio

For best results:

1. Use clean recordings of the audio you want to detect
2. Include the most distinctive portion (intro, chorus, jingle)
3. 10-30 seconds is usually sufficient
4. WAV or MP3 format supported
5. Avoid recordings with heavy background noise

## Troubleshooting

### No devices found

Run with `--list-devices` to see available audio devices:

```bash
dotnet run -- --list-devices
```

### Low detection accuracy

- Increase `snippetSeconds` for more context
- Lower `threshold` (but may increase false positives)
- Ensure trigger audio is clean and representative
- Check that `minMatchingHashes` isn't too high

## Threshold Tuning Guide

The detection system uses multiple thresholds to balance sensitivity and accuracy. Here's how to tune them:

### Audio Quality Thresholds

| Parameter | Default | Description | Tuning |
|-----------|---------|-------------|--------|
| `minRmsDb` | -40 dB | Minimum audio level to attempt detection | Lower for quieter audio, raise to ignore background noise |
| `maxSpectralFlatness` | 0.5 | Maximum "noisiness" (0=tonal, 1=noise) | Lower for stricter music filtering |
| `minHarmonicRatio` | 0.3 | Minimum harmonic content | Raise to require more periodic/musical signals |
| `minMusicLikeness` | 0.4 | Combined music-likeness score | Lower for more permissive, raise for stricter |
| `maxZeroCrossingRate` | 3000/s | Maximum zero crossings per second | Speech typically >3000, music typically <2000 |

### Detection Thresholds

| Parameter | Default | Description | Tuning |
|-----------|---------|-------------|--------|
| `threshold` | 0.1 (10%) | Minimum confidence for a match | Lower = more sensitive but more false positives |
| `minMatchingHashes` | 10 | Minimum hash collisions required | Raise for stricter matching |
| `cooldownSeconds` | 60 | Seconds before same track can trigger again | Lower for shorter tracks, raise for albums |

### Multi-Snapshot Confirmation

The system requires 2 of the last 3 detection polls to agree before triggering. This reduces false positives from momentary similarities.

- **confirmationWindowSize**: 3 (polls to consider)
- **requiredConfirmations**: 2 (agreeing polls needed)

### Tuning Workflow

1. **Start with verbose logging** to see detection scores:
   ```json
   { "verbose": true }
   ```

2. **Observe the log output**:
   ```
   [14:32:15] track_001 (no match, conf=3%, hashes=5/1234)
   [14:32:17] track_001 (MATCH, conf=15%, hashes=185/1234)
     Top candidates: track_001=15%, track_002=2%, track_003=1%
   ```

3. **Adjust based on observations**:
   - If gating too much audio: Lower `minRmsDb` (e.g., -50 dB)
   - If false positives: Raise `threshold` or enable music-likeness
   - If missing detections: Lower `threshold` or `minMatchingHashes`
   - If triggering too often: Increase `cooldownSeconds`

4. **Quality metrics in log**:
   ```
   RMS=-25.3dB, Flatness=0.23, Harmonic=0.67, Music=0.72
   ```
   - Low flatness + high harmonic = likely music
   - High flatness + low harmonic = likely noise/speech

### Audio glitches

- Increase `latencyMs` (try 100-200ms)
- Ensure no other applications are using exclusive mode
- Check CPU usage during analysis

## Architecture

```
+-------------------+     +------------------+     +----------------+
|   AudioCapture    |---->|   RingBuffer     |---->|   Analyzer     |
| (WASAPI Capture)  |     | (10s @ 22050Hz)  |     | (every 2s)     |
+-------------------+     +------------------+     +----------------+
         |                                                 |
         v                                                 v
+-------------------+     +------------------+     +----------------+
|   AudioRenderer   |<----|  FadeController  |<----|  TriggerMgr    |
| (WASAPI Render)   |     |  (smooth xfade)  |     | (state machine)|
+-------------------+     +------------------+     +----------------+
         ^                                                 |
         |                                                 v
+-------------------+                             +----------------+
| ReplacementPlayer |<----------------------------|  ClosedSet     |
|  (file playback)  |                             |  Detector      |
+-------------------+                             +----------------+
```

## License

MIT License
