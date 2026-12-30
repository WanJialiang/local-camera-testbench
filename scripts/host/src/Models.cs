using System.Text.Json.Serialization;

namespace VirtualCameraHost;

public sealed class HostConfig
{
    public int AdminPort { get; set; } = 13956;
    public List<CameraConfig> Cameras { get; set; } = [];
}

public sealed class CameraConfig
{
    public string Id { get; set; } = "cam1";
    public string UserDefinedName { get; set; } = "SimCam01";
    public string VendorName { get; set; } = "VirtualCam";
    public string ModelName { get; set; } = "VGC-AreaScan-Sim";
    public string SerialNumber { get; set; } = "VGC00000001";
    public string Ip { get; set; } = "auto";
    public string? Mac { get; set; }
    public int Width { get; set; } = 640;
    public int Height { get; set; } = 480;
    public string PixelFormat { get; set; } = "Mono8";
    public double Fps { get; set; } = 10.0;
    public int ResendFrameCount { get; set; } = 1;
    public int FrameLogInterval { get; set; } = 1;
    public string TriggerMode { get; set; } = "Off";
    public string TriggerSource { get; set; } = "Software";
    public double ExposureUs { get; set; } = 10000.0;
    public int Gain { get; set; }
    public ImageSourceConfig Source { get; set; } = new();
}

public sealed class ImageSourceConfig
{
    public string Type { get; set; } = "pattern"; // pattern | file | files | folder
    public string? Path { get; set; }
    public List<string>? Paths { get; set; }
    public string? Folder { get; set; }
    public string Filter { get; set; } = "*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff";
    public string Order { get; set; } = "natural"; // natural | name
    public bool Loop { get; set; } = true;
    public string ResizeMode { get; set; } = "auto"; // auto | fit | stretch | crop
    public string? Next { get; set; }
}

public sealed class TriggerRequest
{
    public int Count { get; set; } = 1;
    public int IntervalMs { get; set; } = 200;
}

public sealed class ConfigUpdateRequest
{
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? PixelFormat { get; set; }
    public double? Fps { get; set; }
    public string? TriggerMode { get; set; }
    public string? TriggerSource { get; set; }
    public double? ExposureUs { get; set; }
    public int? Gain { get; set; }
}

public sealed class FaultRequest
{
    public string Fault { get; set; } = "clear"; // timeout | disconnect | drop-packet | delay | clear
    public int Count { get; set; } = 1;
    public int Ms { get; set; }
}

public sealed class FaultSnapshot
{
    public int TimeoutRemaining { get; set; }
    public bool Disconnected { get; set; }
    public int DropPacketCount { get; set; }
    public int DelayMs { get; set; }
    public int DelayRemaining { get; set; }
}

public sealed class CameraStatus
{
    public string Id { get; set; } = "";
    public string UserDefinedName { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string PixelFormat { get; set; } = "Mono8";
    public double Fps { get; set; }
    public string TriggerMode { get; set; } = "Off";
    public string TriggerSource { get; set; } = "Software";
    public string AcquisitionMode { get; set; } = "Continuous";
    public bool IsAcquiring { get; set; }
    public string AcquisitionState { get; set; } = "Idle";
    public long SessionId { get; set; }
    public bool Locked { get; set; }
    public double ExposureUs { get; set; }
    public int Gain { get; set; }
    public long FramesSent { get; set; }
    public long RepeatedSoftwareRequests { get; set; }
    public long RejectedSoftwareRequests { get; set; }
    public int ResendFrameCount { get; set; }
    public int FrameLogInterval { get; set; }
    public long FramesAcquired { get; set; }
    public uint AcquisitionFrameCount { get; set; } = 1;
    public uint PacketDelay { get; set; }
    public string SourceType { get; set; } = "pattern";
    public string? LastSource { get; set; }
    public string? ControllerIp { get; set; }
    public FaultSnapshot Faults { get; set; } = new();
}

public sealed class HostStatus
{
    public int Pid { get; set; }
    public string? RunId { get; set; }
    public string BuildVersion { get; set; } = "";
    public int AdminPort { get; set; }
    public string LogPath { get; set; } = "";
    public string InterfaceName { get; set; } = "";
    public string PrimaryIp { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public List<CameraStatus> Cameras { get; set; } = [];
}

public sealed class LogEntry
{
    public DateTimeOffset Time { get; set; }
    public string Level { get; set; } = "INFO";
    public string? Camera { get; set; }
    public string Category { get; set; } = "HOST";
    public string Message { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?>? Data { get; set; }
}

public static class ProtocolConstants
{
    public const uint PixelFormatMono8 = 0x01080001;      // 17301505
    public const uint PixelFormatRgb8Packed = 0x02180014; // 35127316

    public const uint AcqModeSingleFrame = 0;
    public const uint AcqModeMultiFrame = 1;
    public const uint AcqModeContinuous = 2;

    public const int MaxWidth = 4096;
    public const int MaxHeight = 4096;
    public const int MinWidth = 64;
    public const int MinHeight = 64;

    public static string NormalizePixelFormat(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Mono8";
        return value.Trim().ToLowerInvariant() switch
        {
            "mono8" or "mono" or "gray8" or "grey8" => "Mono8",
            "rgb8packed" or "rgb8" or "rgb" or "color" or "rgb24" => "RGB8Packed",
            _ => throw new ArgumentException($"Unsupported pixelFormat: {value}. Allowed: Mono8, RGB8Packed.")
        };
    }

    public static uint PixelFormatCode(string format) =>
        NormalizePixelFormat(format) == "RGB8Packed" ? PixelFormatRgb8Packed : PixelFormatMono8;

    public static string PixelFormatName(uint code) =>
        code == PixelFormatRgb8Packed ? "RGB8Packed" : "Mono8";

    public static int BytesPerPixel(string format) =>
        NormalizePixelFormat(format) == "RGB8Packed" ? 3 : 1;

    public static int AlignWidth(int width)
    {
        var clamped = Math.Clamp(width, MinWidth, MaxWidth);
        return Math.Max(MinWidth, (clamped / 4) * 4);
    }

    public static int AlignHeight(int height)
    {
        var clamped = Math.Clamp(height, MinHeight, MaxHeight);
        return Math.Max(MinHeight, (clamped / 2) * 2);
    }

    public static string NormalizeTriggerMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Off";
        return value.Trim().ToLowerInvariant() switch
        {
            "off" or "0" or "false" => "Off",
            "on" or "1" or "true" => "On",
            _ => throw new ArgumentException($"Unsupported triggerMode: {value}. Allowed: Off, On.")
        };
    }

    public static string NormalizeTriggerSource(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Software";
        return value.Trim().ToLowerInvariant() switch
        {
            "software" or "0" => "Software",
            "line0" or "hardware" or "1" => "Line0",
            _ => throw new ArgumentException($"Unsupported triggerSource: {value}. Allowed: Software, Line0.")
        };
    }

    public static string NormalizeResizeMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "auto";
        return value.Trim().ToLowerInvariant() switch
        {
            "auto" => "auto",
            "fit" or "pad" => "fit",
            "stretch" => "stretch",
            "crop" => "crop",
            _ => throw new ArgumentException($"Unsupported resizeMode: {value}. Allowed: auto, fit, stretch, crop.")
        };
    }

    public static void ValidateCameraConfig(CameraConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.Id))
            throw new ArgumentException("Camera id is required.");
        if (cfg.Width < MinWidth || cfg.Width > MaxWidth || cfg.Width % 4 != 0)
            throw new ArgumentException($"Width must be {MinWidth}..{MaxWidth} and a multiple of 4 (got {cfg.Width}).");
        if (cfg.Height < MinHeight || cfg.Height > MaxHeight || cfg.Height % 2 != 0)
            throw new ArgumentException($"Height must be {MinHeight}..{MaxHeight} and a multiple of 2 (got {cfg.Height}).");
        if (cfg.ResendFrameCount is < 1 or > 2)
            throw new ArgumentException("ResendFrameCount must be 1 or 2.");
        if (cfg.FrameLogInterval < 1)
            throw new ArgumentException("FrameLogInterval must be positive.");
        if (cfg.Fps < 0.2 || cfg.Fps > 120.0)
            throw new ArgumentException($"Fps must be 0.2..120 (got {cfg.Fps}).");
        cfg.PixelFormat = NormalizePixelFormat(cfg.PixelFormat);
        cfg.TriggerMode = NormalizeTriggerMode(cfg.TriggerMode);
        cfg.TriggerSource = NormalizeTriggerSource(cfg.TriggerSource);
        cfg.Source ??= new ImageSourceConfig();
        cfg.Source.ResizeMode = NormalizeResizeMode(cfg.Source.ResizeMode);
    }
}
