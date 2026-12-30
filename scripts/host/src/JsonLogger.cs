using System.Text.Json;
using System.Text.Json.Serialization;

namespace VirtualCameraHost;

public sealed class JsonLogger : IDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly StreamWriter? _writer;
    private readonly Queue<LogEntry> _ring = new();
    private const int MaxRingSize = 2000;
    private long _writeFailures;
    public long WriteFailures => Interlocked.Read(ref _writeFailures);

    public string LogPath { get; }

    public JsonLogger(string? logPath)
    {
        LogPath = logPath ?? "";
        if (!string.IsNullOrWhiteSpace(logPath))
        {
            var full = Path.GetFullPath(logPath);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var stream = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream) { AutoFlush = true };
        }
    }

    public void Info(string category, string message, string? cameraId = null, Dictionary<string, object?>? data = null) =>
        Write("INFO", category, message, cameraId, data);

    public void Warn(string category, string message, string? cameraId = null, Dictionary<string, object?>? data = null) =>
        Write("WARN", category, message, cameraId, data);

    public void Error(string category, string message, string? cameraId = null, Dictionary<string, object?>? data = null) =>
        Write("ERROR", category, message, cameraId, data);

    public void Write(string level, string category, string message, string? cameraId = null, Dictionary<string, object?>? data = null)
    {
        var entry = new LogEntry
        {
            Time = DateTimeOffset.Now,
            Level = level,
            Camera = cameraId,
            Category = category,
            Message = message,
            Data = data
        };

        var line = _writer == null ? null : JsonSerializer.Serialize(entry, JsonOptions);
        lock (_sync)
        {
            _ring.Enqueue(entry);
            while (_ring.Count > MaxRingSize)
            {
                _ring.Dequeue();
            }
            try
            {
                _writer?.WriteLine(line);
            }
            catch (IOException ex)
            {
                // 日志挂载波动可诊断，避免递归写日志或影响发送。
                if (Interlocked.Increment(ref _writeFailures) == 1)
                    Console.Error.WriteLine($"Log output failed: {ex.Message}");
            }
        }
    }

    public List<LogEntry> Tail(int lines, string? cameraId = null)
    {
        var count = Math.Clamp(lines, 1, 1000);
        lock (_sync)
        {
            IEnumerable<LogEntry> items = _ring;
            if (!string.IsNullOrWhiteSpace(cameraId))
            {
                items = items.Where(e => string.Equals(e.Camera, cameraId, StringComparison.OrdinalIgnoreCase));
            }
            return items.TakeLast(count).ToList();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _writer?.Dispose();
        }
    }
}
