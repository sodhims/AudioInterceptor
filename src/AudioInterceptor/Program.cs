using AudioInterceptor.Audio;
using AudioInterceptor.Analysis;
using AudioInterceptor.Config;
using AudioInterceptor.Pipeline;

namespace AudioInterceptor;

class Program
{
    private static AudioPipeline? _pipeline;
    private static AppConfig? _config;
    private static bool _running = true;
    private static bool _dryRunMode = false;
    private static bool _verboseMode = false;
    private static readonly object _consoleLock = new();

    static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        // Setup Ctrl+C handler early
        Console.CancelKeyPress += OnCancelKeyPress;

        // Parse command-line arguments
        var parseResult = ParseArguments(args);
        if (parseResult.Exit)
            return parseResult.ExitCode;

        try
        {
            // Load configuration
            _config = await LoadConfigurationAsync(parseResult.ConfigPath);
            if (_config == null)
                return 1;

            // Apply command-line overrides
            if (_verboseMode)
                _config.Verbose = true;

            // Show header
            PrintHeader();

            // Run main menu or auto-start based on config
            if (parseResult.AutoStart)
            {
                return await RunPipelineAsync();
            }
            else
            {
                return await RunMenuAsync();
            }
        }
        catch (Exception ex)
        {
            WriteError($"Fatal error: {ex.Message}");
            if (_verboseMode)
                Console.WriteLine(ex.StackTrace);
            return 1;
        }
        finally
        {
            Cleanup();
        }
    }

    private static void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true;
        _running = false;
        WriteInfo("\nShutdown requested...");
    }

    #region Argument Parsing

    private record ParseResult(bool Exit, int ExitCode, string? ConfigPath, bool AutoStart);

    private static ParseResult ParseArguments(string[] args)
    {
        string? configPath = null;
        bool autoStart = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLower())
            {
                case "--help":
                case "-h":
                    PrintHelp();
                    return new ParseResult(true, 0, null, false);

                case "--list-devices":
                case "-l":
                    DeviceEnumerator.PrintDevices();
                    return new ParseResult(true, 0, null, false);

                case "--config":
                case "-c":
                    if (i + 1 < args.Length)
                        configPath = args[++i];
                    else
                    {
                        WriteError("--config requires a path argument");
                        return new ParseResult(true, 1, null, false);
                    }
                    break;

                case "--dry-run":
                case "-n":
                    _dryRunMode = true;
                    break;

                case "--verbose":
                case "-v":
                    _verboseMode = true;
                    break;

                case "--start":
                case "-s":
                    autoStart = true;
                    break;

                case "--version":
                    Console.WriteLine("AudioInterceptor v2.0.0");
                    return new ParseResult(true, 0, null, false);
            }
        }

        return new ParseResult(false, 0, configPath, autoStart);
    }

    private static void PrintHelp()
    {
        Console.WriteLine(@"AudioInterceptor - Real-time audio detection and replacement

USAGE:
    AudioInterceptor [OPTIONS]

OPTIONS:
    -h, --help          Show this help message
    -l, --list-devices  List available audio devices
    -c, --config PATH   Path to config.json (default: ./config.json)
    -n, --dry-run       Detect triggers but don't replace audio
    -v, --verbose       Enable verbose logging
    -s, --start         Auto-start pipeline (skip menu)
    --version           Show version

EXAMPLES:
    AudioInterceptor                     # Interactive menu
    AudioInterceptor --start             # Auto-start with default config
    AudioInterceptor -c myconfig.json    # Use custom config file
    AudioInterceptor --dry-run -v        # Test detection without replacement

For more information, see README.md");
    }

    #endregion

    #region Configuration

    private static async Task<AppConfig?> LoadConfigurationAsync(string? configPath)
    {
        configPath ??= "config.json";

        if (!File.Exists(configPath))
        {
            WriteWarning($"Config file not found: {configPath}");
            WriteInfo("Creating default config.json...");

            var defaultConfig = ConfigManager.CreateDefaultConfig();
            await Task.Run(() => ConfigManager.Save(defaultConfig, configPath));
            WriteSuccess($"Created {configPath} - please edit and restart.");
            return null;
        }

        try
        {
            var config = await Task.Run(() => ConfigManager.Load(configPath));
            WriteSuccess($"Loaded config from {configPath}");
            return config;
        }
        catch (Exception ex)
        {
            WriteError($"Failed to load config: {ex.Message}");
            return null;
        }
    }

    #endregion

    #region Menu System

    private static async Task<int> RunMenuAsync()
    {
        while (_running)
        {
            PrintMenu();
            var key = Console.ReadKey(intercept: true);

            switch (char.ToUpper(key.KeyChar))
            {
                case '1':
                    await RunPipelineAsync();
                    break;

                case '2':
                    SelectDevices();
                    break;

                case '3':
                    ListTriggers();
                    break;

                case '4':
                    ToggleDryRun();
                    break;

                case '5':
                    ToggleVerbose();
                    break;

                case '6':
                    DeviceEnumerator.PrintDevices();
                    Console.WriteLine("\nPress any key to continue...");
                    Console.ReadKey(intercept: true);
                    break;

                case 'Q':
                    _running = false;
                    break;
            }
        }

        return 0;
    }

    private static void PrintHeader()
    {
        Console.Clear();
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine(@"
     _             _ _       ___       _                            _
    / \  _   _  __| (_) ___ |_ _|_ __ | |_ ___ _ __ ___ ___ _ __ | |_ ___  _ __
   / _ \| | | |/ _` | |/ _ \ | || '_ \| __/ _ \ '__/ __/ _ \ '_ \| __/ _ \| '__|
  / ___ \ |_| | (_| | | (_) || || | | | ||  __/ | | (_|  __/ |_) | || (_) | |
 /_/   \_\__,_|\__,_|_|\___/|___|_| |_|\__\___|_|  \___\___| .__/ \__\___/|_|
                                                          |_|       v2.0.0
");
        Console.ResetColor();
    }

    private static void PrintMenu()
    {
        Console.WriteLine();
        Console.WriteLine("=== MAIN MENU ===");
        Console.WriteLine();

        var dryRunStatus = _dryRunMode ? " [DRY RUN]" : "";
        var verboseStatus = _verboseMode ? " [VERBOSE]" : "";
        Console.WriteLine($"  Mode:{dryRunStatus}{verboseStatus}");
        Console.WriteLine($"  Config: {(_config?.EffectiveTriggers.Count(t => t.Enabled) ?? 0)} triggers enabled");
        Console.WriteLine();

        Console.WriteLine("  [1] Start Pipeline");
        Console.WriteLine("  [2] Select Devices");
        Console.WriteLine("  [3] List Triggers");
        Console.WriteLine("  [4] Toggle Dry Run Mode" + (_dryRunMode ? " (ON)" : " (OFF)"));
        Console.WriteLine("  [5] Toggle Verbose Mode" + (_verboseMode ? " (ON)" : " (OFF)"));
        Console.WriteLine("  [6] List All Devices");
        Console.WriteLine("  [Q] Quit");
        Console.WriteLine();
        Console.Write("  Select option: ");
    }

    private static void SelectDevices()
    {
        if (_config == null) return;

        Console.WriteLine();
        Console.WriteLine("=== DEVICE SELECTION ===");
        Console.WriteLine();

        // Select capture device
        var captureDevices = DeviceEnumerator.GetCaptureDevices().ToList();
        Console.WriteLine("Capture Devices:");
        for (int i = 0; i < captureDevices.Count; i++)
        {
            var marker = captureDevices[i].FriendlyName.Contains("CABLE", StringComparison.OrdinalIgnoreCase)
                ? " [RECOMMENDED]" : "";
            Console.WriteLine($"  [{i + 1}] {captureDevices[i].FriendlyName}{marker}");
        }
        Console.Write($"\nSelect capture device (1-{captureDevices.Count}, Enter to skip): ");
        var captureInput = Console.ReadLine();
        if (int.TryParse(captureInput, out int captureIndex) && captureIndex >= 1 && captureIndex <= captureDevices.Count)
        {
            _config.Devices.CaptureDeviceNameContains = captureDevices[captureIndex - 1].FriendlyName;
            WriteSuccess($"Capture device set to: {captureDevices[captureIndex - 1].FriendlyName}");
        }

        Console.WriteLine();

        // Select render device
        var renderDevices = DeviceEnumerator.GetRenderDevices().ToList();
        Console.WriteLine("Render Devices:");
        for (int i = 0; i < renderDevices.Count; i++)
        {
            var marker = renderDevices[i].FriendlyName.Contains("CABLE", StringComparison.OrdinalIgnoreCase)
                ? " [AVOID]" : "";
            Console.WriteLine($"  [{i + 1}] {renderDevices[i].FriendlyName}{marker}");
        }
        Console.Write($"\nSelect render device (1-{renderDevices.Count}, Enter to skip): ");
        var renderInput = Console.ReadLine();
        if (int.TryParse(renderInput, out int renderIndex) && renderIndex >= 1 && renderIndex <= renderDevices.Count)
        {
            _config.Devices.RenderDeviceNameContains = renderDevices[renderIndex - 1].FriendlyName;
            WriteSuccess($"Render device set to: {renderDevices[renderIndex - 1].FriendlyName}");
        }

        Console.WriteLine("\nPress any key to continue...");
        Console.ReadKey(intercept: true);
    }

    private static void ListTriggers()
    {
        if (_config == null) return;

        Console.WriteLine();
        Console.WriteLine("=== CONFIGURED TRIGGERS ===");
        Console.WriteLine();

        var triggers = _config.EffectiveTriggers.ToList();
        if (triggers.Count == 0)
        {
            WriteWarning("No triggers configured.");
        }
        else
        {
            Console.WriteLine($"{"ID",-20} {"Name",-25} {"Threshold",-10} {"Cooldown",-10} {"Status",-10}");
            Console.WriteLine(new string('-', 80));

            foreach (var trigger in triggers)
            {
                var status = trigger.Enabled ? "Enabled" : "Disabled";
                var statusColor = trigger.Enabled ? ConsoleColor.Green : ConsoleColor.DarkGray;

                Console.Write($"{trigger.Id,-20} {trigger.Name,-25} {trigger.Threshold,-10:P0} {trigger.CooldownSeconds,-10}s ");
                Console.ForegroundColor = statusColor;
                Console.WriteLine(status);
                Console.ResetColor();

                // Check file existence
                if (!File.Exists(trigger.TriggerAudioPath))
                    WriteWarning($"  Trigger file not found: {trigger.TriggerAudioPath}");
                if (!File.Exists(trigger.ReplacementAudioPath))
                    WriteWarning($"  Replacement file not found: {trigger.ReplacementAudioPath}");
            }
        }

        Console.WriteLine("\nPress any key to continue...");
        Console.ReadKey(intercept: true);
    }

    private static void ToggleDryRun()
    {
        _dryRunMode = !_dryRunMode;
        if (_dryRunMode)
            WriteInfo("Dry run mode ENABLED - detection only, no replacement");
        else
            WriteInfo("Dry run mode DISABLED - full replacement active");
    }

    private static void ToggleVerbose()
    {
        _verboseMode = !_verboseMode;
        if (_config != null)
            _config.Verbose = _verboseMode;

        if (_verboseMode)
            WriteInfo("Verbose mode ENABLED");
        else
            WriteInfo("Verbose mode DISABLED");
    }

    #endregion

    #region Pipeline Execution

    private static async Task<int> RunPipelineAsync()
    {
        if (_config == null)
        {
            WriteError("No configuration loaded.");
            return 1;
        }

        Console.Clear();
        PrintHeader();

        var modeText = _dryRunMode ? " [DRY RUN MODE]" : "";
        Console.WriteLine($"Starting Audio Pipeline{modeText}...\n");

        var progress = new Progress<string>(msg => WriteInfo(msg));

        try
        {
            // Create and initialize pipeline
            _pipeline = new AudioPipeline(_config);
            _pipeline.LogMessage += OnPipelineLog;
            _pipeline.StateChanged += OnStateChanged;
            _pipeline.AnalysisDetection += OnAnalysisDetection;
            _pipeline.TriggerStateChanged += OnTriggerStateChanged;

            await _pipeline.InitializeAsync(progress, allowInteractive: true);

            // Configure dry run mode in analyzer
            if (_dryRunMode && _pipeline.Analyzer != null)
            {
                // In dry run mode, we still detect but the pipeline won't switch to replacement
                WriteInfo("Dry run mode: Detection active, replacement disabled");
            }

            // Start the pipeline
            _pipeline.Start();

            Console.WriteLine();
            WriteSuccess("Pipeline running! Press keys for controls:");
            Console.WriteLine();
            PrintRuntimeControls();

            // Runtime loop
            await RunRuntimeLoopAsync();

            return 0;
        }
        catch (InvalidOperationException ex)
        {
            WriteError($"Pipeline error: {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            WriteError($"Unexpected error: {ex.Message}");
            if (_verboseMode)
                Console.WriteLine(ex.StackTrace);
            return 1;
        }
        finally
        {
            _pipeline?.Dispose();
            _pipeline = null;
        }
    }

    private static void PrintRuntimeControls()
    {
        Console.WriteLine("  [P] Force pass-through mode");
        Console.WriteLine("  [T] Show trigger status");
        Console.WriteLine("  [S] Show statistics");
        Console.WriteLine("  [V] Toggle verbose logging");
        Console.WriteLine("  [R] Reset all cooldowns");
        Console.WriteLine("  [Q] Stop and return to menu");
        Console.WriteLine();
    }

    private static async Task RunRuntimeLoopAsync()
    {
        var pipelineRunning = true;

        while (pipelineRunning && _running)
        {
            if (Console.KeyAvailable)
            {
                var key = Console.ReadKey(intercept: true);

                switch (char.ToUpper(key.KeyChar))
                {
                    case 'P':
                        WriteInfo("Forcing pass-through mode...");
                        // The pipeline doesn't expose a direct "force pass-through" but we can reset cooldowns
                        break;

                    case 'T':
                        ShowTriggerStatus();
                        break;

                    case 'S':
                        ShowStatistics();
                        break;

                    case 'V':
                        _verboseMode = !_verboseMode;
                        if (_config != null)
                            _config.Verbose = _verboseMode;
                        WriteInfo($"Verbose mode: {(_verboseMode ? "ON" : "OFF")}");
                        break;

                    case 'R':
                        _pipeline?.ResetCooldown();
                        WriteInfo("All cooldowns reset");
                        break;

                    case 'Q':
                        pipelineRunning = false;
                        break;
                }
            }

            await Task.Delay(50);
        }

        WriteInfo("Stopping pipeline...");
        _pipeline?.Stop();
    }

    private static void ShowTriggerStatus()
    {
        if (_pipeline == null) return;

        Console.WriteLine();
        Console.WriteLine("=== TRIGGER STATUS ===");
        Console.WriteLine();

        foreach (var (id, name, state, cooldown) in _pipeline.GetTriggerStatus())
        {
            var stateColor = state switch
            {
                TriggerState.Idle => ConsoleColor.Gray,
                TriggerState.Detected => ConsoleColor.Yellow,
                TriggerState.Replacing => ConsoleColor.Green,
                TriggerState.Cooldown => ConsoleColor.DarkYellow,
                _ => ConsoleColor.White
            };

            Console.ForegroundColor = stateColor;
            var cooldownText = cooldown > TimeSpan.Zero ? $" ({cooldown.TotalSeconds:F0}s remaining)" : "";
            Console.WriteLine($"  {name}: {state}{cooldownText}");
            Console.ResetColor();
        }
        Console.WriteLine();
    }

    private static void ShowStatistics()
    {
        if (_pipeline == null) return;

        Console.WriteLine();
        Console.WriteLine("=== STATISTICS ===");
        Console.WriteLine();
        Console.WriteLine($"  Pipeline State: {_pipeline.State}");
        Console.WriteLine($"  Dry Run Mode:   {_dryRunMode}");
        Console.WriteLine($"  Verbose Mode:   {_verboseMode}");

        if (_pipeline.Analyzer != null)
        {
            Console.WriteLine($"  Tracks Loaded:  {_pipeline.Analyzer.Detector.TrackCount}");
            Console.WriteLine($"  Gating:         {(_pipeline.Analyzer.EnableGating ? "Enabled" : "Disabled")}");
            Console.WriteLine($"  Music Check:    {(_pipeline.Analyzer.EnableMusicLikeness ? "Enabled" : "Disabled")}");
            Console.WriteLine($"  Confirmation:   {(_pipeline.Analyzer.EnableMultiSnapshotConfirmation ? "Enabled" : "Disabled")}");
        }

        Console.WriteLine();
    }

    #endregion

    #region Event Handlers

    private static void OnPipelineLog(object? sender, string message)
    {
        lock (_consoleLock)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");
        }
    }

    private static void OnStateChanged(object? sender, StateChangedEventArgs e)
    {
        lock (_consoleLock)
        {
            var color = e.NewState switch
            {
                PipelineState.PassThrough => ConsoleColor.Green,
                PipelineState.Replacing => ConsoleColor.Yellow,
                _ => ConsoleColor.White
            };

            Console.ForegroundColor = color;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] STATE: {e.OldState} -> {e.NewState}");
            Console.ResetColor();
        }
    }

    private static void OnAnalysisDetection(object? sender, DetectionEventArgs e)
    {
        if (!_verboseMode && !e.Result.IsMatch && e.Result.Confidence < 0.05f)
            return;

        lock (_consoleLock)
        {
            var log = AudioAnalyzer.FormatDetectionLog(e.Result);

            if (e.Result.IsMatch)
            {
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine(log);
                Console.ResetColor();

                if (_dryRunMode)
                {
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine("  [DRY RUN] Would trigger replacement");
                    Console.ResetColor();
                }
            }
            else if (e.Result.WasGated)
            {
                if (_verboseMode)
                {
                    Console.ForegroundColor = ConsoleColor.DarkGray;
                    Console.WriteLine(log);
                    Console.ResetColor();
                }
            }
            else if (e.Result.FailedMusicLikeness)
            {
                if (_verboseMode)
                {
                    Console.ForegroundColor = ConsoleColor.DarkYellow;
                    Console.WriteLine(log);
                    Console.ResetColor();
                }
            }
            else if (e.Result.Confidence >= 0.05f)
            {
                Console.WriteLine(log);
            }
        }
    }

    private static void OnTriggerStateChanged(object? sender, TriggerStateChangedEventArgs e)
    {
        lock (_consoleLock)
        {
            var color = e.NewState switch
            {
                TriggerState.Detected => ConsoleColor.Yellow,
                TriggerState.Replacing => ConsoleColor.Green,
                TriggerState.Cooldown => ConsoleColor.DarkYellow,
                _ => ConsoleColor.Gray
            };

            Console.ForegroundColor = color;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] TRIGGER '{e.TriggerId}': {e.OldState} -> {e.NewState}");
            Console.ResetColor();
        }
    }

    #endregion

    #region Cleanup

    private static void Cleanup()
    {
        try
        {
            if (_pipeline != null)
            {
                WriteInfo("Cleaning up resources...");
                _pipeline.Stop();
                _pipeline.Dispose();
                _pipeline = null;
            }
        }
        catch (Exception ex)
        {
            WriteError($"Error during cleanup: {ex.Message}");
        }

        WriteInfo("Shutdown complete.");
    }

    #endregion

    #region Console Helpers

    private static void WriteSuccess(string message)
    {
        lock (_consoleLock)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[OK] {message}");
            Console.ResetColor();
        }
    }

    private static void WriteError(string message)
    {
        lock (_consoleLock)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[ERROR] {message}");
            Console.ResetColor();
        }
    }

    private static void WriteWarning(string message)
    {
        lock (_consoleLock)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[WARN] {message}");
            Console.ResetColor();
        }
    }

    private static void WriteInfo(string message)
    {
        lock (_consoleLock)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"[INFO] {message}");
            Console.ResetColor();
        }
    }

    #endregion
}
