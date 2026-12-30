using System.Text.Json;
using System.Reflection;
using System.Runtime.InteropServices;

namespace VirtualCameraHost;

internal static class Program
{
    private const string CognexGenApi11Xsd = @"C:\Program Files\Cognex\Common\genicam\xml\GenApi\GenApiSchema_Version_1_1.xsd";

    public static string BuildVersion => typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--version") { Console.WriteLine(BuildVersion); return 0; }
        if (args.Contains("--validate-xml"))
        {
            if (args[0] != "--validate-xml" || args.Length > 2 || args.Length == 2 && args[1].StartsWith("--")) return 3;
            var xsd = args.Length == 2 ? args[1] : CognexGenApi11Xsd;
            var xml = GenICamXmlBuilder.BuildXml();
            if (!File.Exists(xsd))
            {
                Console.Error.WriteLine($"XSD_NOT_FOUND: {xsd}");
                return 2;
            }
            var errors = GenICamXmlBuilder.ValidateAgainstCognexSchema(xml, xsd);
            if (errors.Count == 0)
            {
                Console.WriteLine("XML_SCHEMA_VALID");
                return 0;
            }
            foreach (var err in errors) Console.Error.WriteLine(err);
            return 1;
        }

        string? configPath = null;
        string? logPath = null;
        int? adminPortOverride = null;
        string? runId = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--run-id" when i + 1 < args.Length:
                    runId = args[++i];
                    break;
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
                case "--log" when i + 1 < args.Length:
                    logPath = args[++i];
                    break;
                case "--admin-port" when i + 1 < args.Length:
                    adminPortOverride = int.Parse(args[++i]);
                    break;
            }
        }

        HostConfig hostCfg;
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            var raw = await File.ReadAllTextAsync(configPath);
            hostCfg = JsonSerializer.Deserialize<HostConfig>(raw, JsonLogger.JsonOptions) ?? new HostConfig();
        }
        else
        {
            hostCfg = new HostConfig();
        }

        if (adminPortOverride.HasValue) hostCfg.AdminPort = adminPortOverride.Value;
        if (hostCfg.Cameras.Count == 0)
        {
            hostCfg.Cameras.Add(new CameraConfig());
        }

        using var log = new JsonLogger(logPath);
        using var stopCts = new CancellationTokenSource();
        using var terminate = OperatingSystem.IsLinux()
            ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                stopCts.Cancel();
            }) : null;
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopCts.Cancel(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { stopCts.Cancel(); } catch { } };

        try
        {
            // 文件锁随进程退出由内核释放，覆盖不同管理端口及 CLI 直接启动。
            using var instanceLock = OperatingSystem.IsLinux()
                ? new FileStream("/run/local-camera-testbench.lock", FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None) : null;
            using var manager = new CameraManager(log, runId);
            foreach (var camCfg in hostCfg.Cameras)
            {
                manager.AddCamera(camCfg);
            }

            using var api = new AdminApiServer(hostCfg.AdminPort, manager, log, () => stopCts.Cancel(), runId);
            api.Start();

            Console.WriteLine($"READY admin=http://127.0.0.1:{hostCfg.AdminPort}/ cameras={hostCfg.Cameras.Count}");
            Console.Out.Flush();

            try { await Task.Delay(Timeout.Infinite, stopCts.Token); } catch (OperationCanceledException) { }
            log.Info("HOST", "Shutting down cleanly");
            return 0;
        }
        catch (Exception ex)
        {
            log.Error("HOST", $"Fatal error: {ex}");
            Console.Error.WriteLine($"FATAL: {ex.Message}");
            return 1;
        }
    }
}
