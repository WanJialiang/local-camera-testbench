using System.Text.Json;

namespace VirtualCameraHost;

internal static class Program
{
    private const string CognexGenApi11Xsd = @"C:\Program Files\Cognex\Common\genicam\xml\GenApi\GenApiSchema_Version_1_1.xsd";

    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--validate-xml"))
        {
            var xml = GenICamXmlBuilder.BuildXml();
            if (!File.Exists(CognexGenApi11Xsd))
            {
                Console.Error.WriteLine($"XSD_NOT_FOUND: {CognexGenApi11Xsd}");
                return 2;
            }
            var errors = GenICamXmlBuilder.ValidateAgainstCognexSchema(xml, CognexGenApi11Xsd);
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

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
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
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopCts.Cancel(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { stopCts.Cancel(); } catch { } };

        try
        {
            using var manager = new CameraManager(log);
            foreach (var camCfg in hostCfg.Cameras)
            {
                manager.AddCamera(camCfg);
            }

            using var api = new AdminApiServer(hostCfg.AdminPort, manager, log, () => stopCts.Cancel());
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
