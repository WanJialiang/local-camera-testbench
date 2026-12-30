using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace VirtualCameraHost;

public sealed class CameraManager : IDisposable
{
    private const int GvcpPort = 3956;
    private readonly JsonLogger _log;
    private readonly object _sync = new();
    // 增删与关闭串行，查询不等待 Linux 命令或资源释放。
    private readonly object _lifecycle = new();
    private bool _disposed;
    private readonly Dictionary<string, GvcpCameraInstance> _cameras = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _addedAliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private int _macNonce;

    private readonly UdpClient? _bcastUdp;
    private readonly Task? _bcastTask;
    private readonly Task _heartbeatTask;

    public string InterfaceName { get; }
    public IPAddress PrimaryIp { get; }
    public IPAddress SubnetMask { get; }
    public int PrefixLength { get; }
    public byte[] BaseMac { get; }

    private bool _networkOutcomeUnknown;
    private readonly int? _previousMtu;
    private readonly string? _runId;

    public CameraManager(JsonLogger log, string? runId = null)
    {
        _log = log;
        _runId = runId;
        var (ifName, ip, mask, mac) = DetectPrimaryInterface();
        InterfaceName = ifName;
        PrimaryIp = ip;
        SubnetMask = mask;
        PrefixLength = MaskToPrefixLength(mask);
        BaseMac = mac;

        if (OperatingSystem.IsLinux())
        {
            if (InterfaceName != "eth0" || Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") != "vcam-alpine")
                throw new InvalidOperationException("Expected vcam-alpine eth0 for Linux network changes.");
            var mtu = int.Parse(File.ReadAllText("/sys/class/net/eth0/mtu"));
            if (mtu < 1500)
            {
                _log.Info("MTU", "Preparing interface change", data: new()
                {
                    ["runId"] = runId, ["interface"] = InterfaceName,
                    ["original"] = mtu, ["requested"] = 1500
                });
                if (!TryRunIp("link set eth0 mtu 1500")) throw new InvalidOperationException("Cannot configure eth0 MTU.");
                _previousMtu = mtu;
            }
        }

        // 共享的 0.0.0.0:3956 广播发现监听，向所有虚拟相机实例分发 DISCOVERY_CMD
        try
        {
            _bcastUdp = new UdpClient();
            _bcastUdp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _bcastUdp.Client.EnableBroadcast = true;
            _bcastUdp.Client.Bind(new IPEndPoint(IPAddress.Any, GvcpPort));
            _bcastTask = Task.Run(() => BroadcastReceiveLoopAsync(_cts.Token), _cts.Token);
        }
        catch (SocketException ex)
        {
            _log.Warn("NET", $"Shared broadcast listener unavailable: {ex.Message}");
        }

        _heartbeatTask = Task.Run(() => CheckHeartbeatsAsync(_cts.Token));
        _log.Info("NET", $"Primary interface={InterfaceName} ip={PrimaryIp}/{PrefixLength} mac={BitConverter.ToString(BaseMac).Replace('-', ':')}");
    }

    public CameraStatus AddCamera(CameraConfig cfg)
    {
        ProtocolConstants.ValidateCameraConfig(cfg);
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            IPAddress ip;
            bool isAlias;
            byte[] mac;
            lock (_sync)
            {
                if (_cameras.ContainsKey(cfg.Id))
                    throw new InvalidOperationException($"Camera '{cfg.Id}' already exists.");
                if (_cameras.Values.Any(c => string.Equals(c.SerialNumber, cfg.SerialNumber, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"Serial number '{cfg.SerialNumber}' already in use.");
                (ip, isAlias) = AllocateIpLocked(cfg.Ip);
                if (_cameras.Values.Any(c => c.Ip.Equals(ip)) || _addedAliases.Contains(ip.ToString()))
                    throw new InvalidOperationException($"IP '{ip}' already allocated.");
                mac = ResolveMacLocked(cfg.Mac);
            }

            bool ownedAlias = false;
            try
            {
                if (isAlias && OperatingSystem.IsLinux())
                {
                    // add 不覆盖系统已有地址；只有成功创建的别名才由本实例回收。
                    RecordAlias(ip.ToString(), "adding");
                    if (!TryRunIp($"addr add {ip}/{PrefixLength} dev {InterfaceName}"))
                        throw new InvalidOperationException($"Failed to add IP alias {ip}/{PrefixLength}.");
                    ownedAlias = true;
                    _addedAliases.Add(ip.ToString());
                    RecordAlias(ip.ToString(), "created");
                }
                var instance = new GvcpCameraInstance(cfg, ip, SubnetMask, mac, ownedAlias, GvcpPort, _log);
                lock (_sync) _cameras.Add(cfg.Id, instance);
                return instance.GetStatus();
            }
            catch
            {
                if (ownedAlias) ReleaseAlias(ip.ToString());
                throw;
            }
        }
    }

    public bool RemoveCamera(string id)
    {
        lock (_lifecycle)
        {
            GvcpCameraInstance? removed;
            lock (_sync)
            {
                if (!_cameras.Remove(id, out removed)) return false;
            }
            removed.Dispose();
            if (removed.IsAlias)
            {
                var ip = removed.Ip.ToString();
                if (!ReleaseAlias(ip))
                    throw new InvalidOperationException($"Failed to remove owned alias {ip}.");
            }
            _log.Info("CAM", $"Removed camera '{id}'", id);
            return true;
        }
    }

    public GvcpCameraInstance GetCamera(string id)
    {
        lock (_sync)
        {
            if (!_cameras.TryGetValue(id, out var cam))
                throw new KeyNotFoundException($"Camera '{id}' not found.");
            return cam;
        }
    }

    public List<CameraStatus> ListStatuses()
    {
        List<GvcpCameraInstance> snapshot;
        lock (_sync) snapshot = _cameras.Values.ToList();
        return snapshot.Select(c => c.GetStatus()).ToList();
    }

    private (IPAddress Ip, bool IsAlias) AllocateIpLocked(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested) && !string.Equals(requested, "auto", StringComparison.OrdinalIgnoreCase))
        {
            if (!IPAddress.TryParse(requested.Trim(), out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork) throw new ArgumentException("Camera IP must be IPv4.");
            if (parsed.Equals(PrimaryIp)) return (parsed, false);
            var address = IpToUInt32(parsed);
            var subnet = IpToUInt32(SubnetMask);
            var network = IpToUInt32(PrimaryIp) & subnet;
            if ((address & subnet) != network || address == network || address == network + 1 ||
                address == (network | ~subnet) || NetworkInterface.GetAllNetworkInterfaces()
                    .Any(adapter => adapter.GetIPProperties().UnicastAddresses.Any(entry => entry.Address.Equals(parsed))))
                throw new ArgumentException("Camera IP must be an unused host in the camera subnet.");
            return (parsed, true);
        }

        // 第一台相机复用 eth0 主 IP，后续相机自动挂载同网段空闲别名 IP
        if (!_cameras.Values.Any(c => c.Ip.Equals(PrimaryIp)))
        {
            return (PrimaryIp, false);
        }

        var used = _cameras.Values.Select(c => IpToUInt32(c.Ip)).ToHashSet();
        foreach (var alias in _addedAliases) used.Add(IpToUInt32(IPAddress.Parse(alias)));
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                if (address.Address.AddressFamily == AddressFamily.InterNetwork) used.Add(IpToUInt32(address.Address));
        var mask = IpToUInt32(SubnetMask);
        var net = IpToUInt32(PrimaryIp) & mask;
        var bcast = net | ~mask;

        for (uint host = bcast - net > 201 ? 201u : 2u; host < bcast - net; host++)
        {
            var candidate = net + host;
            if (!used.Contains(candidate) && candidate != IpToUInt32(PrimaryIp) && candidate != net + 1)
            {
                return (UInt32ToIp(candidate), true);
            }
        }
        throw new InvalidOperationException("No free IP address available in subnet for virtual camera.");
    }

    private byte[] ResolveMacLocked(string? requested)
    {
        var usedMacs = _cameras.Values.Select(c => c.MacString).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var parts = requested.Split([':', '-'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 6 && parts.All(p => p.Length == 2 && byte.TryParse(p, System.Globalization.NumberStyles.HexNumber, null, out _)))
            {
                var parsed = parts.Select(p => Convert.ToByte(p, 16)).ToArray();
                if ((parsed[0] & 1) != 0 || parsed.All(b => b == 0)) throw new ArgumentException("MAC must be nonzero unicast.");
                var parsedStr = BitConverter.ToString(parsed).Replace('-', ':');
                if (usedMacs.Contains(parsedStr))
                    throw new InvalidOperationException($"MAC '{parsedStr}' already in use by another camera.");
                return parsed;
            }
            throw new ArgumentException("Invalid MAC address.");
        }

        // 第一台相机复用 eth0 主 MAC，后续使用单调递增序号生成不冲突的本地管理单播 MAC
        var baseMacStr = BitConverter.ToString(BaseMac).Replace('-', ':');
        if (!usedMacs.Contains(baseMacStr))
        {
            return (byte[])BaseMac.Clone();
        }

        for (int attempt = 0; attempt < 65535; attempt++)
        {
            _macNonce++;
            var mac = (byte[])BaseMac.Clone();
            mac[0] = (byte)((mac[0] | 0x02) & 0xFE);
            mac[4] = (byte)((mac[4] + ((_macNonce >> 8) & 0xFF)) & 0xFF);
            mac[5] = (byte)((mac[5] + (_macNonce & 0xFF)) & 0xFF);
            var macStr = BitConverter.ToString(mac).Replace('-', ':');
            if (!usedMacs.Contains(macStr))
            {
                return mac;
            }
        }
        throw new InvalidOperationException("No free MAC address available for virtual camera.");
    }

    private async Task CheckHeartbeatsAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                List<GvcpCameraInstance> snapshot;
                lock (_sync) snapshot = _cameras.Values.ToList();
                foreach (var camera in snapshot) camera.CheckHeartbeatTimeout();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task BroadcastReceiveLoopAsync(CancellationToken ct)
    {
        if (_bcastUdp is null) return;
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult rx;
            try
            {
                rx = await _bcastUdp.ReceiveAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { continue; }

            if (rx.Buffer.Length < 8 || rx.Buffer[0] != 0x42) continue;
            var cmd = BinaryPrimitives.ReadUInt16BigEndian(rx.Buffer.AsSpan(2, 2));
            if (cmd != 0x0002) continue; // Only broadcast DISCOVERY_CMD

            List<GvcpCameraInstance> snapshot;
            lock (_sync) snapshot = _cameras.Values.ToList();
            foreach (var cam in snapshot)
            {
                cam.DispatchBroadcastPacket(rx.Buffer, rx.RemoteEndPoint);
            }
        }
    }

    private static (string Name, IPAddress Ip, IPAddress Mask, byte[] Mac) DetectPrimaryInterface()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(ni => ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .OrderByDescending(ni => ni.Name == "eth0" ? 10 : ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 5 : 1)
            .ToList();

        foreach (var ni in candidates)
        {
            var ua = ni.GetIPProperties().UnicastAddresses
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (ua is null) continue;
            var mac = ni.GetPhysicalAddress()?.GetAddressBytes();
            var validMac = (mac is { Length: 6 } && mac.Any(b => b != 0))
                ? mac
                : [0x02, 0x56, 0x43, 0x41, 0x4D, 0x01];
            return (ni.Name, ua.Address, ua.IPv4Mask ?? IPAddress.Parse("255.255.255.0"), validMac);
        }

        return ("lo", IPAddress.Loopback, IPAddress.Parse("255.0.0.0"), [0x02, 0x56, 0x43, 0x41, 0x4D, 0x01]);
    }

    // 沿用逐行落盘的运行日志，异常退出后的记录仅供核对，禁止据此自动删除地址。
    private void RecordAlias(string ip, string state)
    {
        _log.Info("ALIAS", $"{ip}/{PrefixLength} {state}", data: new()
        {
            ["runId"] = _runId, ["pid"] = Environment.ProcessId,
            ["interface"] = InterfaceName, ["prefix"] = PrefixLength,
            ["ip"] = ip, ["state"] = state
        });
    }

    private bool ReleaseAlias(string ip)
    {
        if (!_addedAliases.Contains(ip)) return false;
        var present = NetworkInterface.GetAllNetworkInterfaces().Any(adapter =>
            adapter.Name == InterfaceName && adapter.GetIPProperties().UnicastAddresses.Any(entry =>
                entry.Address.ToString() == ip && entry.PrefixLength == PrefixLength));
        bool removed = present && TryRunIp($"addr del {ip}/{PrefixLength} dev {InterfaceName}");
        RecordAlias(ip, removed ? "released" : "pending");
        if (removed) _addedAliases.Remove(ip);
        return removed;
    }

    private bool TryRunIp(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ip", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            if (p is null) return false;
            if (!p.WaitForExit(3000))
            {
                _networkOutcomeUnknown = true;
                _log.Warn("NET", $"ip {args} timed out, verify interface state");
                if (!p.HasExited) p.Kill();
                p.WaitForExit();
                return false;
            }
            if (p.ExitCode != 0)
            {
                _log.Warn("NET", $"`ip {args}` exited {p.ExitCode}: {p.StandardError.ReadToEnd().Trim()}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _networkOutcomeUnknown = true;
            _log.Warn("NET", $"`ip {args}` failed: {ex.Message}");
            return false;
        }
    }

    private static int MaskToPrefixLength(IPAddress mask)
    {
        var val = IpToUInt32(mask);
        var count = 0;
        for (int i = 31; i >= 0; i--)
        {
            if (((val >> i) & 1u) == 1u) count++;
            else break;
        }
        return count;
    }

    private static uint IpToUInt32(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());

    private static IPAddress UInt32ToIp(uint val)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, val);
        return new IPAddress(bytes);
    }

    public void Dispose()
    {
        lock (_lifecycle)
        {
            if (_disposed) return;
            _disposed = true;
            _cts.Cancel();
            _heartbeatTask.GetAwaiter().GetResult();
            _bcastUdp?.Dispose();
            try { _bcastTask?.Wait(300); } catch { }

            List<GvcpCameraInstance> cams;
            List<string> aliases;
            lock (_sync)
            {
                cams = _cameras.Values.ToList();
                _cameras.Clear();
                aliases = _addedAliases.ToList();
            }
            foreach (var cam in cams)
            {
                try { cam.Dispose(); }
                catch (Exception ex) { _log.Error("CAM", $"Dispose failed for {cam.Id}: {ex.Message}"); }
            }
            if (OperatingSystem.IsLinux())
            {
                foreach (var ip in aliases)
                {
                    try { ReleaseAlias(ip); }
                    catch (Exception ex) { _log.Error("NET", $"Alias {ip} pending: {ex.Message}"); }
                }
                bool mtuPending = false;
                if (_previousMtu.HasValue)
                {
                    var current = File.ReadAllText("/sys/class/net/eth0/mtu").Trim();
                    mtuPending = current != _previousMtu.ToString() &&
                        (current != "1500" || !TryRunIp($"link set eth0 mtu {_previousMtu}"));
                }
                // 退出前写入核对结果；缺少此记录时 CLI 将归属视为待核验。
                _log.Info("CLEANUP", "Network cleanup result", data: new()
                {
                    ["runId"] = _runId, ["pendingAliases"] = _addedAliases.ToArray(),
                    ["mtuPending"] = mtuPending, ["originalMtu"] = _previousMtu,
                    ["logFailures"] = _log.WriteFailures, ["unknown"] = _networkOutcomeUnknown
                });
            }
            _cts.Dispose();
        }
    }
}
