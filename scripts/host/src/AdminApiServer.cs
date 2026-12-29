using System.Net;
using System.Text;
using System.Text.Json;

namespace VirtualCameraHost;

public sealed class AdminApiServer : IDisposable
{
    private readonly int _port;
    private readonly CameraManager _manager;
    private readonly JsonLogger _log;
    private readonly Action _requestStop;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private readonly HttpListener _listener = new();
    private readonly string? _runId;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    public AdminApiServer(int port, CameraManager manager, JsonLogger log, Action requestStop, string? runId = null)
    {
        _port = port;
        _manager = manager;
        _log = log;
        _requestStop = requestStop;
        _runId = runId;
    }

    public void Start()
    {
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        _listener.Start();
        _loopTask = Task.Run(() => ListenAsync(_cts.Token), _cts.Token);
        _log.Info("ADMIN", $"Admin HTTP API listening on http://127.0.0.1:{_port}/");
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }

            _ = Task.Run(() => HandleRequestAsync(ctx));
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        try
        {
            var path = req.Url?.AbsolutePath.TrimEnd('/') ?? "/";
            if (path.Length == 0) path = "/";
            var method = req.HttpMethod.ToUpperInvariant();
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (method == "GET" && path == "/status")
            {
                await WriteJsonAsync(resp, 200, BuildStatus());
                return;
            }

            if (method == "GET" && path == "/log")
            {
                var lines = int.TryParse(req.QueryString["lines"], out var l) ? l : 30;
                var cam = req.QueryString["camera"];
                await WriteJsonAsync(resp, 200, new { logPath = _log.LogPath, entries = _log.Tail(lines, cam) });
                return;
            }

            if (method == "POST" && path == "/stop")
            {
                await WriteJsonAsync(resp, 200, new { ok = true, pid = Environment.ProcessId, stopping = true });
                _ = Task.Run(async () => { await Task.Delay(120); _requestStop(); });
                return;
            }

            if (method == "GET" && path == "/cameras")
            {
                await WriteJsonAsync(resp, 200, new { cameras = _manager.ListStatuses() });
                return;
            }

            if (method == "POST" && path == "/cameras")
            {
                var cfg = await ReadJsonAsync<CameraConfig>(req) ?? throw new ArgumentException("Invalid CameraConfig JSON.");
                var status = _manager.AddCamera(cfg);
                await WriteJsonAsync(resp, 201, status);
                return;
            }

            if (parts.Length == 2 && parts[0] == "cameras" && method == "DELETE")
            {
                var ok = _manager.RemoveCamera(Uri.UnescapeDataString(parts[1]));
                await WriteJsonAsync(resp, ok ? 200 : 404, new { ok, id = parts[1] });
                return;
            }

            if (parts.Length == 3 && parts[0] == "cameras" && method == "POST")
            {
                var camId = Uri.UnescapeDataString(parts[1]);
                var action = parts[2].ToLowerInvariant();
                var cam = _manager.GetCamera(camId);

                switch (action)
                {
                    case "load":
                        var src = await ReadJsonAsync<ImageSourceConfig>(req) ?? throw new ArgumentException("Invalid ImageSourceConfig JSON.");
                        cam.ApplySource(src);
                        await WriteJsonAsync(resp, 200, cam.GetStatus());
                        return;

                    case "trigger":
                        var trig = await ReadJsonAsync<TriggerRequest>(req) ?? new TriggerRequest();
                        var fired = await cam.TriggerAsync(trig.Count, trig.IntervalMs, _cts.Token);
                        await WriteJsonAsync(resp, 200, new { ok = true, camera = camId, fired, status = cam.GetStatus() });
                        return;

                    case "config":
                        var cfgUpd = await ReadJsonAsync<ConfigUpdateRequest>(req) ?? throw new ArgumentException("Invalid ConfigUpdateRequest JSON.");
                        cam.UpdateConfig(cfgUpd);
                        await WriteJsonAsync(resp, 200, cam.GetStatus());
                        return;

                    case "fault":
                        var fault = await ReadJsonAsync<FaultRequest>(req) ?? throw new ArgumentException("Invalid FaultRequest JSON.");
                        cam.ApplyFault(fault);
                        await WriteJsonAsync(resp, 200, cam.GetStatus());
                        return;
                }
            }

            await WriteJsonAsync(resp, 404, new { ok = false, error = $"Route not found: {method} {path}" });
        }
        catch (KeyNotFoundException ex)
        {
            await WriteJsonAsync(resp, 404, new { ok = false, error = ex.Message });
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or DirectoryNotFoundException or InvalidOperationException or JsonException)
        {
            await WriteJsonAsync(resp, 400, new { ok = false, error = ex.Message });
        }
        catch (Exception ex)
        {
            _log.Error("ADMIN", $"Unhandled error: {ex.Message}");
            await WriteJsonAsync(resp, 500, new { ok = false, error = ex.Message });
        }
    }

    private HostStatus BuildStatus() => new()
    {
        Pid = Environment.ProcessId,
        RunId = _runId,
        BuildVersion = Program.BuildVersion,
        AdminPort = _port,
        LogPath = _log.LogPath,
        InterfaceName = _manager.InterfaceName,
        PrimaryIp = _manager.PrimaryIp.ToString(),
        StartedAt = _startedAt,
        Cameras = _manager.ListStatuses()
    };

    private static async Task<T?> ReadJsonAsync<T>(HttpListenerRequest req)
    {
        using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(body)) return default;
        return JsonSerializer.Deserialize<T>(body, JsonLogger.JsonOptions);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, object payload)
    {
        try
        {
            var json = JsonSerializer.Serialize(payload, JsonLogger.JsonOptions);
            var bytes = Encoding.UTF8.GetBytes(json);
            resp.StatusCode = statusCode;
            resp.ContentType = "application/json; charset=utf-8";
            resp.ContentLength64 = bytes.Length;
            await resp.OutputStream.WriteAsync(bytes);
            resp.OutputStream.Close();
        }
        catch { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
        try { _loopTask?.Wait(300); } catch { }
        _cts.Dispose();
    }
}
