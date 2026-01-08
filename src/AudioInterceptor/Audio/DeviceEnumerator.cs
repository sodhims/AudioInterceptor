using NAudio.CoreAudioApi;

namespace AudioInterceptor.Audio;

/// <summary>
/// Represents an audio device with its metadata.
/// </summary>
public record AudioDeviceInfo(
    string Id,
    string FriendlyName,
    DataFlow DataFlow,
    DeviceState State
);

/// <summary>
/// Result of device selection attempt.
/// </summary>
public class DeviceSelectionResult
{
    public bool Success { get; init; }
    public MMDevice? Device { get; init; }
    public string? SelectedName { get; init; }
    public string? ErrorMessage { get; init; }
    public bool WasInteractive { get; init; }
}

/// <summary>
/// Enumerates and selects audio devices using WASAPI.
/// </summary>
public static class DeviceEnumerator
{
    /// <summary>
    /// Get all active audio capture devices.
    /// </summary>
    public static IEnumerable<AudioDeviceInfo> GetCaptureDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);

        foreach (var device in devices)
        {
            yield return new AudioDeviceInfo(
                device.ID,
                device.FriendlyName,
                DataFlow.Capture,
                device.State
            );
            device.Dispose();
        }
    }

    /// <summary>
    /// Get all active audio render devices.
    /// </summary>
    public static IEnumerable<AudioDeviceInfo> GetRenderDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

        foreach (var device in devices)
        {
            yield return new AudioDeviceInfo(
                device.ID,
                device.FriendlyName,
                DataFlow.Render,
                device.State
            );
            device.Dispose();
        }
    }

    /// <summary>
    /// Find a capture device by name substring or "default".
    /// </summary>
    public static MMDevice? FindCaptureDevice(string nameOrId)
    {
        using var enumerator = new MMDeviceEnumerator();

        if (string.Equals(nameOrId, "default", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            }
            catch
            {
                return null;
            }
        }

        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);

        // Try exact ID match first
        var exactMatch = devices.FirstOrDefault(d => d.ID == nameOrId);
        if (exactMatch != null) return exactMatch;

        // Try name substring match
        return devices.FirstOrDefault(d =>
            d.FriendlyName.Contains(nameOrId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Find a render device by name substring or "default".
    /// </summary>
    public static MMDevice? FindRenderDevice(string nameOrId)
    {
        using var enumerator = new MMDeviceEnumerator();

        if (string.Equals(nameOrId, "default", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            catch
            {
                return null;
            }
        }

        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

        // Try exact ID match first
        var exactMatch = devices.FirstOrDefault(d => d.ID == nameOrId);
        if (exactMatch != null) return exactMatch;

        // Try name substring match
        return devices.FirstOrDefault(d =>
            d.FriendlyName.Contains(nameOrId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Select a capture device with automatic matching and interactive fallback.
    /// </summary>
    /// <param name="nameContains">Substring to match in device name.</param>
    /// <param name="allowInteractive">Whether to prompt user if no match found.</param>
    /// <param name="progress">Optional progress reporter.</param>
    public static DeviceSelectionResult SelectCaptureDevice(
        string nameContains,
        bool allowInteractive = true,
        IProgress<string>? progress = null)
    {
        return SelectDevice(nameContains, DataFlow.Capture, allowInteractive, progress);
    }

    /// <summary>
    /// Select a render device with automatic matching and interactive fallback.
    /// </summary>
    /// <param name="nameContains">Substring to match in device name.</param>
    /// <param name="allowInteractive">Whether to prompt user if no match found.</param>
    /// <param name="progress">Optional progress reporter.</param>
    public static DeviceSelectionResult SelectRenderDevice(
        string nameContains,
        bool allowInteractive = true,
        IProgress<string>? progress = null)
    {
        return SelectDevice(nameContains, DataFlow.Render, allowInteractive, progress);
    }

    private static DeviceSelectionResult SelectDevice(
        string nameContains,
        DataFlow dataFlow,
        bool allowInteractive,
        IProgress<string>? progress)
    {
        var deviceType = dataFlow == DataFlow.Capture ? "capture" : "render";

        // Try automatic selection first
        var device = dataFlow == DataFlow.Capture
            ? FindCaptureDevice(nameContains)
            : FindRenderDevice(nameContains);

        if (device != null)
        {
            progress?.Report($"Auto-selected {deviceType} device: {device.FriendlyName}");
            return new DeviceSelectionResult
            {
                Success = true,
                Device = device,
                SelectedName = device.FriendlyName,
                WasInteractive = false
            };
        }

        // No match found
        progress?.Report($"No {deviceType} device found matching '{nameContains}'");

        if (!allowInteractive || !Environment.UserInteractive)
        {
            return new DeviceSelectionResult
            {
                Success = false,
                ErrorMessage = $"No {deviceType} device found matching '{nameContains}'"
            };
        }

        // Interactive selection
        return InteractiveSelectDevice(dataFlow, progress);
    }

    /// <summary>
    /// Interactively prompt user to select a device.
    /// </summary>
    private static DeviceSelectionResult InteractiveSelectDevice(
        DataFlow dataFlow,
        IProgress<string>? progress)
    {
        var deviceType = dataFlow == DataFlow.Capture ? "capture" : "render";
        var devices = (dataFlow == DataFlow.Capture
            ? GetCaptureDevices()
            : GetRenderDevices()).ToList();

        if (devices.Count == 0)
        {
            return new DeviceSelectionResult
            {
                Success = false,
                ErrorMessage = $"No {deviceType} devices available"
            };
        }

        Console.WriteLine($"\nAvailable {deviceType} devices:");
        for (int i = 0; i < devices.Count; i++)
        {
            Console.WriteLine($"  [{i + 1}] {devices[i].FriendlyName}");
        }

        Console.Write($"\nSelect {deviceType} device (1-{devices.Count}): ");
        var input = Console.ReadLine();

        if (int.TryParse(input, out int selection) && selection >= 1 && selection <= devices.Count)
        {
            var selected = devices[selection - 1];
            var device = dataFlow == DataFlow.Capture
                ? FindCaptureDevice(selected.Id)
                : FindRenderDevice(selected.Id);

            if (device != null)
            {
                progress?.Report($"Selected {deviceType} device: {device.FriendlyName}");
                return new DeviceSelectionResult
                {
                    Success = true,
                    Device = device,
                    SelectedName = device.FriendlyName,
                    WasInteractive = true
                };
            }
        }

        return new DeviceSelectionResult
        {
            Success = false,
            ErrorMessage = "Invalid selection"
        };
    }

    /// <summary>
    /// Get all devices as a formatted list for display.
    /// </summary>
    public static IEnumerable<string> GetDeviceList()
    {
        yield return "=== CAPTURE DEVICES ===";
        foreach (var device in GetCaptureDevices())
        {
            yield return $"  [{device.State}] {device.FriendlyName}";
        }

        yield return "";
        yield return "=== RENDER DEVICES ===";
        foreach (var device in GetRenderDevices())
        {
            yield return $"  [{device.State}] {device.FriendlyName}";
        }
    }

    /// <summary>
    /// Print all available devices to console.
    /// </summary>
    public static void PrintDevices()
    {
        foreach (var line in GetDeviceList())
        {
            Console.WriteLine(line);
        }
        Console.WriteLine();
    }
}
