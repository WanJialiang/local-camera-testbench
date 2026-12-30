using System.Text.RegularExpressions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace VirtualCameraHost;

public sealed class FrameData
{
    public required byte[] Bytes { get; init; }
    public required string SourceLabel { get; init; }
    public int OriginalWidth { get; init; }
    public int OriginalHeight { get; init; }
    public bool WasResized { get; init; }
    public bool IsPattern { get; init; }
}

public sealed class ImageSourceProvider
{
    private readonly string _cameraId;
    private readonly JsonLogger _log;
    private readonly object _sync = new();
    private readonly Queue<string> _nextQueue = new();
    private readonly LinkedList<string> _cacheOrder = new();
    private readonly Dictionary<string, (byte[] Bytes, int OrigW, int OrigH)> _cache = new();
    private const int MaxCacheEntries = 16;
    private const long MaxCacheBytes = 128L * 1024 * 1024;
    private long _cacheBytes;

    private string _type = "pattern";
    private string? _singlePath;
    private List<string> _fileList = [];
    private int _listIndex;
    private bool _loop = true;
    private string _resizeMode = "auto";
    private string? _lastSource;

    public ImageSourceProvider(string cameraId, JsonLogger log)
    {
        _cameraId = cameraId;
        _log = log;
    }

    public string SourceType
    {
        get { lock (_sync) return _type; }
    }

    public string? LastSource
    {
        get { lock (_sync) return _lastSource; }
    }

    /// <summary>
    /// 切换图像源并返回可选的自动对齐尺寸（仅当 resizeMode=auto 且未锁定时生效）。
    /// </summary>
    public (int? AutoWidth, int? AutoHeight) Configure(ImageSourceConfig cfg, bool allowAutoResize)
        => CommitSource(PrepareSource(cfg), allowAutoResize);

    public sealed record PreparedSource(string Type, string ResizeMode, string? NextPath,
        string? SinglePath, List<string> Files, bool Loop, int? Width, int? Height);

    public PreparedSource PrepareSource(ImageSourceConfig cfg)
    {
        var type = (cfg.Type ?? "pattern").Trim().ToLowerInvariant();
        var resizeMode = ProtocolConstants.NormalizeResizeMode(cfg.ResizeMode);

        var nextPath = string.IsNullOrWhiteSpace(cfg.Next) ? null : cfg.Next.Trim();
        if (nextPath != null && !File.Exists(nextPath))
            throw new FileNotFoundException($"Next image file not found: {nextPath}", nextPath);

        List<string> resolvedFiles = [];
        string? singlePath = null;

        switch (type)
        {
            case "pattern":
                break;

            case "file":
                if (string.IsNullOrWhiteSpace(cfg.Path))
                    throw new ArgumentException("Source type 'file' requires 'path'.");
                singlePath = cfg.Path.Trim();
                if (!File.Exists(singlePath))
                    throw new FileNotFoundException($"Image file not found: {singlePath}", singlePath);
                break;

            case "files":
                if (cfg.Paths is null || cfg.Paths.Count == 0)
                    throw new ArgumentException("Source type 'files' requires non-empty 'paths'.");
                foreach (var p in cfg.Paths)
                {
                    var trimmed = p.Trim();
                    if (!File.Exists(trimmed))
                        throw new FileNotFoundException($"Image file not found: {trimmed}", trimmed);
                    resolvedFiles.Add(trimmed);
                }
                break;

            case "folder":
                if (string.IsNullOrWhiteSpace(cfg.Folder))
                    throw new ArgumentException("Source type 'folder' requires 'folder'.");
                var folder = cfg.Folder.Trim();
                if (!Directory.Exists(folder))
                    throw new DirectoryNotFoundException($"Image folder not found: {folder}");
                resolvedFiles = ScanFolder(folder, cfg.Filter, cfg.Order);
                if (resolvedFiles.Count == 0)
                    throw new InvalidOperationException($"No matching images found in folder: {folder} (filter={cfg.Filter})");
                break;

            case "next":
                if (nextPath == null) throw new ArgumentException("Next image path required.");
                break;

            default:
                throw new ArgumentException($"Unsupported source type: {cfg.Type}. Allowed: pattern, file, files, folder, next.");
        }

        // 在提交图像源前检查首张和插队图片。其余文件在实际读取时逐一核对。
        if (nextPath != null) Probe(nextPath);
        int? autoW = null;
        int? autoH = null;
        var probePath = singlePath ?? resolvedFiles.FirstOrDefault();
        if (probePath != null)
        {
            var size = Probe(probePath);
            if (resizeMode == "auto")
            {
                autoW = ProtocolConstants.AlignWidth(size.Width);
                autoH = ProtocolConstants.AlignHeight(size.Height);
            }
        }

        return new PreparedSource(type, resizeMode, nextPath, singlePath, resolvedFiles, cfg.Loop, autoW, autoH);
    }

    public (int? AutoWidth, int? AutoHeight) CommitSource(PreparedSource prepared, bool allowAutoResize)
    {
        lock (_sync)
        {
            if (prepared.NextPath != null) _nextQueue.Enqueue(prepared.NextPath);
            if (prepared.Type == "next") return (null, null);
            _type = prepared.Type;
            _singlePath = prepared.SinglePath;
            _fileList = prepared.Files;
            _listIndex = 0;
            _loop = prepared.Loop;
            _resizeMode = prepared.ResizeMode;
        }
        _log.Info("SOURCE", $"Configured source type={prepared.Type}, loop={prepared.Loop}, resizeMode={prepared.ResizeMode}", _cameraId);
        return allowAutoResize ? (prepared.Width, prepared.Height) : (null, null);
    }

    public FrameData GetNextFrame(int width, int height, string pixelFormat, ushort blockId, long frameNo, bool isLocked, byte[]? patternBuffer = null)
    {
        string? fileToLoad = null;
        string mode;
        string resizeMode;

        lock (_sync)
        {
            resizeMode = _resizeMode;
            if (_nextQueue.Count > 0)
            {
                fileToLoad = _nextQueue.Dequeue();
                mode = "next";
            }
            else if (_type == "file" && !string.IsNullOrEmpty(_singlePath))
            {
                fileToLoad = _singlePath;
                mode = "file";
            }
            else if ((_type == "files" || _type == "folder") && _fileList.Count > 0)
            {
                var idx = _listIndex;
                if (idx >= _fileList.Count)
                {
                    idx = _loop ? 0 : _fileList.Count - 1;
                    _listIndex = _loop ? 1 : _fileList.Count - 1;
                }
                else
                {
                    _listIndex = idx + 1;
                }
                fileToLoad = _fileList[idx];
                mode = _type;
            }
            else
            {
                mode = "pattern";
            }
        }

        if (fileToLoad is not null)
        {
            var data = LoadAndConvert(fileToLoad, width, height, pixelFormat, resizeMode, isLocked);
            lock (_sync) { _lastSource = fileToLoad; }
            return data;
        }

        var pattern = GeneratePattern(width, height, pixelFormat, blockId, frameNo, patternBuffer);
        lock (_sync) { _lastSource = $"pattern#{blockId}"; }
        return new FrameData
        {
            Bytes = pattern,
            SourceLabel = $"pattern#{blockId}",
            OriginalWidth = width,
            OriginalHeight = height,
            WasResized = false,
            IsPattern = true
        };
    }

    private static (int Width, int Height) Probe(string path)
    {
        using var stream = File.OpenRead(path);
        return InspectImage(stream, path);
    }

    private static (int Width, int Height) InspectImage(Stream input, string path)
    {
        if (input.Length is <= 0 or > 512L * 1024 * 1024)
            throw new ArgumentException($"Image must be nonempty and at most 512 MiB: {path}");
        try
        {
            var info = Image.Identify(input);
            if (info == null || info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > 8192L * 8192)
                throw new ArgumentException($"Unsupported image or input exceeds 64 Mi pixels: {path}");
            return (info.Width, info.Height);
        }
        catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException)
        {
            throw new ArgumentException($"Invalid image: {path}", ex);
        }
    }

    private FrameData LoadAndConvert(string path, int targetW, int targetH, string pixelFormat, string resizeMode, bool isLocked)
    {
        var mtime = File.GetLastWriteTimeUtc(path).Ticks;
        var effectiveResize = resizeMode == "auto" ? "fit" : resizeMode;
        var cacheKey = $"{path}|{mtime}|{targetW}x{targetH}|{pixelFormat}|{effectiveResize}";

        lock (_sync)
        {
            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                TouchCacheLocked(cacheKey);
                var resized = cached.OrigW != targetW || cached.OrigH != targetH;
                return new FrameData
                {
                    Bytes = cached.Bytes,
                    SourceLabel = path,
                    OriginalWidth = cached.OrigW,
                    OriginalHeight = cached.OrigH,
                    WasResized = resized
                };
            }
        }

        // 原图先解码再缩放，限制输入像素并复用同一个文件句柄，避免检查后换图。
        using var input = File.OpenRead(path);
        InspectImage(input, path);
        input.Position = 0;
        using var img = Image.Load<Rgb24>(input);
        var origW = img.Width;
        var origH = img.Height;
        var needsResize = origW != targetW || origH != targetH;

        if (needsResize)
        {
            if (isLocked && resizeMode == "auto")
            {
                _log.Warn("SOURCE", $"Image {Path.GetFileName(path)} ({origW}x{origH}) differs from locked FIFO ({targetW}x{targetH}); applying fit padding.", _cameraId);
            }

            var isResizeMode = effectiveResize switch
            {
                "stretch" => ResizeMode.Stretch,
                "crop" => ResizeMode.Crop,
                _ => ResizeMode.Pad
            };

            img.Mutate(ctx => ctx.Resize(new ResizeOptions
            {
                Size = new Size(targetW, targetH),
                Mode = isResizeMode,
                PadColor = Color.Black
            }));
        }

        var bpp = ProtocolConstants.BytesPerPixel(pixelFormat);
        var output = new byte[targetW * targetH * bpp];
        var isColor = bpp == 3;

        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var dstOffset = y * targetW * bpp;
                if (isColor)
                {
                    for (int x = 0; x < row.Length; x++)
                    {
                        var p = row[x];
                        output[dstOffset + x * 3] = p.R;
                        output[dstOffset + x * 3 + 1] = p.G;
                        output[dstOffset + x * 3 + 2] = p.B;
                    }
                }
                else
                {
                    for (int x = 0; x < row.Length; x++)
                    {
                        var p = row[x];
                        output[dstOffset + x] = (byte)Math.Clamp((int)Math.Round(0.299 * p.R + 0.587 * p.G + 0.114 * p.B), 0, 255);
                    }
                }
            }
        });

        if (output.LongLength <= MaxCacheBytes)
        {
            lock (_sync)
            {
                if (_cache.TryGetValue(cacheKey, out var previous)) _cacheBytes -= previous.Bytes.LongLength;
                _cache[cacheKey] = (output, origW, origH);
                _cacheBytes += output.LongLength;
                TouchCacheLocked(cacheKey);
                while (_cacheOrder.Count > MaxCacheEntries || _cacheBytes > MaxCacheBytes)
                {
                    var evict = _cacheOrder.Last!.Value;
                    _cacheOrder.RemoveLast();
                    _cacheBytes -= _cache[evict].Bytes.LongLength;
                    _cache.Remove(evict);
                }
            }
        }

        return new FrameData
        {
            Bytes = output,
            SourceLabel = path,
            OriginalWidth = origW,
            OriginalHeight = origH,
            WasResized = needsResize
        };
    }

    private void TouchCacheLocked(string key)
    {
        _cacheOrder.Remove(key);
        _cacheOrder.AddFirst(key);
    }

    private static byte[] GeneratePattern(int w, int h, string pixelFormat, ushort blockId, long frameNo, byte[]? reusable)
    {
        var bpp = ProtocolConstants.BytesPerPixel(pixelFormat);
        var size = w * h * bpp;
        var buf = reusable?.Length == size ? reusable : new byte[size];
        var stripeX = (int)((frameNo * 32) % w);
        var gradOffset = (int)((frameNo * 7) & 0xFF);
        var cx = w / 2;
        var cy = h / 2;

        if (bpp == 1)
        {
            for (int y = 0; y < h; y++)
            {
                var rowStart = y * w;
                var isCrossY = y == cy;
                for (int x = 0; x < w; x++)
                {
                    var isStripe = x >= stripeX && x < stripeX + 16;
                    var isCross = isCrossY || x == cx;
                    buf[rowStart + x] = isStripe || isCross ? (byte)255 : (byte)((x + gradOffset) & 0xFF);
                }
            }
            if (w >= 2 && h >= 1)
            {
                buf[0] = (byte)(blockId & 0xFF);
                buf[1] = (byte)((blockId >> 8) & 0xFF);
            }
        }
        else
        {
            for (int y = 0; y < h; y++)
            {
                var rowStart = y * w * 3;
                var isCrossY = y == cy;
                for (int x = 0; x < w; x++)
                {
                    var i = rowStart + x * 3;
                    var isStripe = x >= stripeX && x < stripeX + 16;
                    var isCross = isCrossY || x == cx;
                    if (isStripe || isCross)
                    {
                        buf[i] = 255;
                        buf[i + 1] = 255;
                        buf[i + 2] = 255;
                    }
                    else
                    {
                        buf[i] = (byte)((x + gradOffset) & 0xFF);
                        buf[i + 1] = (byte)((y + gradOffset * 2) & 0xFF);
                        buf[i + 2] = (byte)((255 - (x & 0xFF)));
                    }
                }
            }
            if (w >= 1 && h >= 1)
            {
                buf[0] = (byte)(blockId & 0xFF);
                buf[1] = (byte)((frameNo * 17) & 0xFF);
                buf[2] = 200;
            }
        }

        return buf;
    }

    private static List<string> ScanFolder(string folder, string filter, string order)
    {
        var patterns = (filter ?? "*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff")
            .Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var extensions = new HashSet<string>(
            patterns.Select(p => p.StartsWith("*.") ? p[1..].ToLowerInvariant() : p.ToLowerInvariant()),
            StringComparer.OrdinalIgnoreCase);

        var files = Directory.EnumerateFiles(folder)
            .Where(f => extensions.Contains(Path.GetExtension(f).ToLowerInvariant()));

        return string.Equals(order, "natural", StringComparison.OrdinalIgnoreCase)
            ? files.OrderBy(f => NaturalSortKey(Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase).ToList()
            : files.OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string NaturalSortKey(string input) =>
        Regex.Replace(input, @"\d+", m => m.Value.PadLeft(12, '0'));
}
