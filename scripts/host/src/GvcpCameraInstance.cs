using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace VirtualCameraHost;

public sealed class GvcpCameraInstance : IDisposable
{
    private const ushort GvcpKey = 0x42;
    private const ushort CmdDiscovery = 0x0002;
    private const ushort AckDiscovery = 0x0003;
    private const ushort CmdPacketResend = 0x0040;
    private const ushort CmdReadReg = 0x0080;
    private const ushort AckReadReg = 0x0081;
    private const ushort CmdWriteReg = 0x0082;
    private const ushort AckWriteReg = 0x0083;
    private const ushort CmdReadMem = 0x0084;
    private const ushort AckReadMem = 0x0085;
    private const ushort CmdWriteMem = 0x0086;
    private const ushort AckWriteMem = 0x0087;

    private readonly CameraConfig _cfg;
    private readonly IPAddress _ip;
    private readonly IPAddress _mask;
    private readonly byte[] _macBytes;
    private readonly int _gvcpPort;
    private readonly JsonLogger _log;
    private readonly byte[] _xmlBytes;
    private readonly byte[] _firstUrlBytes;
    private readonly byte[] _userDefinedName = new byte[16];
    private readonly Dictionary<uint, uint> _regs = new();
    private readonly object _handleLock = new();
    private readonly Dictionary<string, long> _recentDiscovery = new();
    private readonly ImageSourceProvider _source;
    private readonly FaultController _faults;
    private readonly GvspStreamer _streamer;
    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _cts = new();
    private Task? _rxTask;
    private bool _disposed;

    private uint _ccp;
    private IPEndPoint? _controllerEndpoint;
    private long _lastControllerTick;
    private (long Session, ushort Id, long Tick)? _lastSoftwareRequest;
    private long _repeatedSoftwareRequests;
    private long _rejectedSoftwareRequests;
    private bool _packetDelayExplicit;

    public string Id => _cfg.Id;
    public string SerialNumber => _cfg.SerialNumber;
    public IPAddress Ip => _ip;
    public string MacString => FormatMac(_macBytes);
    public bool IsAlias { get; }

    public GvcpCameraInstance(CameraConfig cfg, IPAddress ip, IPAddress mask, byte[] macBytes, bool isAlias, int gvcpPort, JsonLogger log)
    {
        ProtocolConstants.ValidateCameraConfig(cfg);
        _cfg = cfg;
        _ip = ip;
        _mask = mask;
        _macBytes = (byte[])macBytes.Clone();
        IsAlias = isAlias;
        _gvcpPort = gvcpPort;
        _log = log;

        _xmlBytes = GenICamXmlBuilder.BuildAlignedXmlBytes(cfg.ModelName, cfg.VendorName);
        var url = $"Local:VirtualCam-v11.xml;{GenICamXmlBuilder.XmlBaseAddress:x8};{_xmlBytes.Length:x}";
        _firstUrlBytes = new byte[512];
        var urlAscii = Encoding.ASCII.GetBytes(url);
        Buffer.BlockCopy(urlAscii, 0, _firstUrlBytes, 0, Math.Min(urlAscii.Length, 511));
        WriteAscii(_userDefinedName, cfg.UserDefinedName);

        _source = new ImageSourceProvider(cfg.Id, log);
        _faults = new FaultController();

        _regs[0x00010000] = (uint)cfg.Width;
        _regs[0x00010004] = (uint)cfg.Height;
        _regs[0x00010008] = 0;
        _regs[0x0001000C] = 0;
        _regs[0x00010010] = ProtocolConstants.PixelFormatCode(cfg.PixelFormat);
        _regs[0x00010018] = ProtocolConstants.AcqModeContinuous;
        _regs[0x00010070] = 1;
        _regs[0x00010024] = cfg.TriggerMode == "On" ? 1u : 0u;
        _regs[0x00010028] = cfg.TriggerSource == "Line0" ? 1u : 0u;
        _regs[0x00010030] = (uint)Math.Clamp(Math.Round(cfg.ExposureUs), 10, 1_000_000);
        _regs[0x00010034] = (uint)Math.Clamp(cfg.Gain, 0, 100);
        _regs[0x00010038] = (uint)Math.Round(cfg.Fps * 100);
        _regs[0x0001003C] = 0;
        _regs[0x00010040] = 0;
        _regs[0x00010044] = 0;
        _regs[0x00010048] = 0;
        _regs[0x0001004C] = 1;
        _regs[0x00010050] = 0;
        _regs[0x00010064] = 0;
        _regs[0x0001006C] = (uint)ProtocolConstants.BytesPerPixel(cfg.PixelFormat);

        _regs[0x0934] = 0xC0000004u; // UN | SN | PacketResend，未实现禁用心跳功能
        _regs[0x0938] = 3000;
        _regs[0x0950] = 0;
        _regs[0x0954] = 0;
        _regs[0x0958] = 1000;
        _regs[0x0D00] = 0;
        _regs[0x0D04] = 1500;
        _regs[0x0D08] = 15000;
        _regs[0x0D18] = 0;
        _regs[0x0D24] = 0;

        _udp = new UdpClient();
        try
        {
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.EnableBroadcast = true;
            _udp.Client.Bind(new IPEndPoint(_ip, _gvcpPort));

            _streamer = new GvspStreamer(cfg.Id, _ip, _source, _faults, log)
            {
                Width = cfg.Width,
                Height = cfg.Height,
                PixelFormat = cfg.PixelFormat,
                FrameRate = cfg.Fps,
                ResendFrameCount = cfg.ResendFrameCount,
                FrameLogInterval = cfg.FrameLogInterval,
                TriggerMode = _regs[0x00010024],
                TriggerSource = _regs[0x00010028],
                AcquisitionMode = _regs[0x00010018],
                PacketDelay = _regs[0x0D08]
            };

            // 初始化图像源（若指定了 file/folder 且 auto 模式则自动对齐宽高）
            if (!string.Equals(cfg.Source.Type, "pattern", StringComparison.OrdinalIgnoreCase))
            {
                ApplySource(cfg.Source);
            }

            _rxTask = Task.Run(() => ReceiveLoopAsync(_cts.Token), _cts.Token);
        }
        catch
        {
            _streamer?.Dispose();
            _udp.Dispose();
            _cts.Dispose();
            throw;
        }
        _log.Info("CAM", $"Started camera '{cfg.Id}' ({cfg.UserDefinedName}, SN={cfg.SerialNumber}) at {_ip}:{_gvcpPort} mac={FormatMac(_macBytes)} {cfg.Width}x{cfg.Height} {cfg.PixelFormat}", cfg.Id);
    }

    public void DispatchBroadcastPacket(byte[] data, IPEndPoint remote)
    {
        lock (_handleLock)
        {
            HandlePacket(data, remote);
        }
    }

    public void ApplySource(ImageSourceConfig src)
    {
        var prepared = _source.PrepareSource(src);
        lock (_handleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var canResize = CanChangePayload();
            var (autoW, autoH) = _source.CommitSource(prepared, canResize);
            if (autoW.HasValue && autoH.HasValue)
            {
                _regs[0x00010000] = (uint)autoW.Value;
                _regs[0x00010004] = (uint)autoH.Value;
                _streamer.Width = autoW.Value;
                _streamer.Height = autoH.Value;
            }
        }
    }

    private bool CanChangePayload() => _regs.GetValueOrDefault(0x0001003Cu) == 0 && !_streamer.IsAcquiring;

    public void UpdateConfig(ConfigUpdateRequest req)
    {
        // 先验证所有字段，避免后续字段失败造成部分配置生效。
        var format = req.PixelFormat is null ? null : ProtocolConstants.NormalizePixelFormat(req.PixelFormat);
        var triggerMode = req.TriggerMode is null ? null : ProtocolConstants.NormalizeTriggerMode(req.TriggerMode);
        var triggerSource = req.TriggerSource is null ? null : ProtocolConstants.NormalizeTriggerSource(req.TriggerSource);
        if (req.Fps.HasValue && !double.IsFinite(req.Fps.Value) ||
            req.ExposureUs.HasValue && !double.IsFinite(req.ExposureUs.Value))
            throw new ArgumentException("Numeric parameters must be finite.");
        lock (_handleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_streamer.IsAcquiring && ((triggerMode != null && (triggerMode == "On" ? 1u : 0u) != _streamer.TriggerMode) ||
                (triggerSource != null && (triggerSource == "Line0" ? 1u : 0u) != _streamer.TriggerSource)))
                throw new InvalidOperationException("Trigger mode is locked during acquisition.");
            if (!CanChangePayload() &&
                ((req.Width.HasValue && ProtocolConstants.AlignWidth(req.Width.Value) != _streamer.Width) ||
                 (req.Height.HasValue && ProtocolConstants.AlignHeight(req.Height.Value) != _streamer.Height) ||
                 (format != null && format != _streamer.PixelFormat)))
                throw new InvalidOperationException("Payload is locked.");
            if (req.Width.HasValue)
            {
                var w = ProtocolConstants.AlignWidth(req.Width.Value);
                _regs[0x00010000] = (uint)w;
                _streamer.Width = w;
            }
            if (req.Height.HasValue)
            {
                var h = ProtocolConstants.AlignHeight(req.Height.Value);
                _regs[0x00010004] = (uint)h;
                _streamer.Height = h;
            }
            if (!string.IsNullOrWhiteSpace(req.PixelFormat))
            {
                var fmt = format!;
                _regs[0x00010010] = ProtocolConstants.PixelFormatCode(fmt);
                _regs[0x0001006C] = (uint)ProtocolConstants.BytesPerPixel(fmt);
                _streamer.PixelFormat = fmt;
                UpdateDefaultPacketDelay();
            }
            if (req.Fps.HasValue)
            {
                var fps = Math.Clamp(req.Fps.Value, 0.2, 120.0);
                _regs[0x00010038] = (uint)Math.Round(fps * 100);
                _streamer.FrameRate = fps;
            }
            if (!string.IsNullOrWhiteSpace(req.TriggerMode))
            {
                var tm = triggerMode!;
                _regs[0x00010024] = tm == "On" ? 1u : 0u;
                _streamer.TriggerMode = _regs[0x00010024];
            }
            if (!string.IsNullOrWhiteSpace(req.TriggerSource))
            {
                var ts = triggerSource!;
                _regs[0x00010028] = ts == "Line0" ? 1u : 0u;
                _streamer.TriggerSource = _regs[0x00010028];
            }
            if (req.ExposureUs.HasValue)
            {
                _regs[0x00010030] = (uint)Math.Clamp(Math.Round(req.ExposureUs.Value), 10, 1_000_000);
            }
            if (req.Gain.HasValue)
            {
                _regs[0x00010034] = (uint)Math.Clamp(req.Gain.Value, 0, 100);
            }
        }
        _log.Info("CAM", $"Updated config: {_streamer.Width}x{_streamer.Height} {_streamer.PixelFormat} fps={_streamer.FrameRate:F2} trig={(_streamer.TriggerMode == 1 ? "On" : "Off")}/{(_streamer.TriggerSource == 1 ? "Line0" : "Software")}", _cfg.Id);
    }

    public async Task<int> TriggerAsync(int count, int intervalMs, CancellationToken ct = default)
        => (await TriggerBatchAsync(count, intervalMs, ct)).Fired;

    internal async Task<(int Fired, string Reason)> TriggerBatchAsync(int count, int intervalMs, CancellationToken ct)
    {
        if (count is < 1 or > 1000 || intervalMs < 0) throw new ArgumentException("Invalid trigger count or interval.");
        var (sessionId, ending) = _streamer.CaptureSession();
        var fired = 0;
        try
        {
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (ending.IsCompleted) return (fired, "acquisition_stopped");
                var rejected = _streamer.TryTrigger(1, sessionId, out var result);
                if (rejected != null) return (fired, rejected);
                if (await result.WaitAsync(ct)) fired++;
                if (i + 1 == count || intervalMs == 0) continue;

                // 等待下次脉冲，采集结束或宿主退出均应及时唤醒。
                try
                {
                    await ending.WaitAsync(TimeSpan.FromMilliseconds(intervalMs), ct);
                    return (fired, "acquisition_stopped");
                }
                catch (TimeoutException) { /* 已到下一次脉冲时间 */ }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (fired, "host_stopping"); }
        return (fired, fired == count ? "completed" : "frame_failed");
    }

    public void ApplyFault(FaultRequest req)
    {
        bool disconnected;
        lock (_handleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _faults.Apply(req);
            disconnected = _faults.IsDisconnected();
            if (disconnected)
            {
                ReleaseControlLocked("disconnect");
            }
        }
        _log.Warn("FAULT", $"Applied fault={req.Fault} count={req.Count} ms={req.Ms}", _cfg.Id);
    }

    public CameraStatus GetStatus()
    {
        lock (_handleLock)
        {
            return new CameraStatus
            {
                Id = _cfg.Id,
                UserDefinedName = ReadAscii(_userDefinedName),
                SerialNumber = _cfg.SerialNumber,
                ModelName = _cfg.ModelName,
                Ip = _ip.ToString(),
                Mac = FormatMac(_macBytes),
                Width = _streamer.Width,
                Height = _streamer.Height,
                PixelFormat = _streamer.PixelFormat,
                Fps = _streamer.FrameRate,
                TriggerMode = _streamer.TriggerMode == 1 ? "On" : "Off",
                TriggerSource = _streamer.TriggerSource == 1 ? "Line0" : "Software",
                AcquisitionMode = _streamer.AcquisitionMode switch
                {
                    ProtocolConstants.AcqModeSingleFrame => "SingleFrame",
                    ProtocolConstants.AcqModeMultiFrame => "MultiFrame",
                    _ => "Continuous"
                },
                IsAcquiring = _streamer.IsAcquiring,
                AcquisitionState = _streamer.AcquisitionState,
                SessionId = _streamer.SessionId,
                Locked = _regs.GetValueOrDefault(0x0001003Cu) != 0,
                ExposureUs = _regs.GetValueOrDefault(0x00010030u),
                Gain = (int)_regs.GetValueOrDefault(0x00010034u),
                FramesSent = _streamer.FramesSent,
                RepeatedSoftwareRequests = _repeatedSoftwareRequests,
                RejectedSoftwareRequests = _rejectedSoftwareRequests,
                ResendFrameCount = _streamer.ResendFrameCount,
                FrameLogInterval = _streamer.FrameLogInterval,
                FramesAcquired = _streamer.FramesAcquired,
                AcquisitionFrameCount = _streamer.AcquisitionFrameCount,
                PacketDelay = _streamer.PacketDelay,
                SourceType = _source.SourceType,
                LastSource = _source.LastSource,
                ControllerIp = _controllerEndpoint?.Address.ToString(),
                Faults = _faults.GetSnapshot()
            };
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult rx;
            try
            {
                rx = await _udp.ReceiveAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex)
            {
                _log.Warn("GVCP", $"SocketException: {ex.Message}", _cfg.Id);
                continue;
            }

            lock (_handleLock)
            {
                HandlePacket(rx.Buffer, rx.RemoteEndPoint);
            }
        }
    }

    private void HandlePacket(byte[] data, IPEndPoint remote)
    {
        if (_disposed || data.Length < 8 || data[0] != GvcpKey) return;
        if (_faults.IsDisconnected()) return;

        var cmd = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2, 2));
        var len = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4, 2));
        var reqId = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6, 2));

        if (len != data.Length - 8 || len > 536) return;
        CheckHeartbeatTimeoutLocked();
        if (cmd != CmdDiscovery && IsController(remote))
            _lastControllerTick = Stopwatch.GetTimestamp();

        switch (cmd)
        {
            case CmdDiscovery:
                var key = $"{remote}:{reqId}";
                var now = Stopwatch.GetTimestamp();
                if (_recentDiscovery.TryGetValue(key, out var last) &&
                    Stopwatch.GetElapsedTime(last, now).TotalMilliseconds < 50)
                {
                    break;
                }
                _recentDiscovery[key] = now;
                if (_recentDiscovery.Count > 64) _recentDiscovery.Clear();
                SendAck(remote, AckDiscovery, reqId, BuildDiscoveryPayload());
                break;

            case CmdReadReg:
                HandleReadReg(remote, reqId, data.AsSpan(8, Math.Min(len, data.Length - 8)));
                break;

            case CmdWriteReg:
                HandleWriteReg(remote, reqId, data.AsSpan(8, Math.Min(len, data.Length - 8)));
                break;

            case CmdReadMem:
                HandleReadMem(remote, reqId, data.AsSpan(8, Math.Min(len, data.Length - 8)));
                break;

            case CmdWriteMem:
                HandleWriteMem(remote, reqId, data.AsSpan(8, Math.Min(len, data.Length - 8)));
                break;

            case CmdPacketResend:
                if (len >= 12 && data.Length >= 20)
                {
                    var blockId = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(10, 2));
                    var firstPkt = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12, 4)) & 0x00FFFFFFu;
                    var lastPkt = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4)) & 0x00FFFFFFu;
                    // VisionPro 实测使用第三个 UDP 端口请求重传。仅控制者主机或当前流接收主机可请求，
                    // 发送端始终向已配置的流目标发送，且不授予额外寄存器写权限。
                    if (_ccp != 0 && (remote.Address.Equals(_controllerEndpoint?.Address) ||
                        remote.Address.Equals(_streamer.DestIp)))
                    {
                        _log.Info("GVCP", $"Resend request remote={remote} block={blockId} range={firstPkt}..{lastPkt}", Id);
                        _streamer.QueueResend(blockId, firstPkt, lastPkt);
                    }
                    else
                        _log.Warn("GVCP", $"Resend denied remote={remote}, controller={_controllerEndpoint}, stream={_streamer.DestIp}:{_streamer.DestPort}", Id);
                }
                break;
        }
    }

    private void HandleReadReg(IPEndPoint remote, ushort reqId, ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0 || payload.Length % 4 != 0)
        {
            SendAck(remote, AckReadReg, reqId, [], 0x8002);
            return;
        }
        if (_ccp == 1 && !IsController(remote))
        {
            for (var i = 0; i < payload.Length; i += 4)
                if (BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i, 4)) != 0x0A00)
                {
                    SendAck(remote, AckReadReg, reqId, [], 0x8006);
                    return;
                }
        }
        var count = payload.Length / 4;
        var outBuf = new byte[count * 4];
        for (int i = 0; i < count; i++)
        {
            var addr = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 4, 4));
            if (addr % 4 != 0 || addr > 0x00010070)
            {
                SendAck(remote, AckReadReg, reqId, [], 0x8003);
                return;
            }
            BinaryPrimitives.WriteUInt32BigEndian(outBuf.AsSpan(i * 4, 4), ReadRegister(addr));
        }
        SendAck(remote, AckReadReg, reqId, outBuf);
    }

    private void HandleWriteReg(IPEndPoint remote, ushort reqId, ReadOnlySpan<byte> payload)
    {
        var count = payload.Length / 8;
        if (payload.Length == 0 || payload.Length % 8 != 0)
        {
            SendAck(remote, AckWriteReg, reqId, [], 0x8002);
            return;
        }
        // 预检整批命令及控制权，防止非法请求造成部分写入。
        var hasControl = IsController(remote);
        var state = _streamer.AcquisitionState;
        var active = state is "Armed" or "FreeRunning" or "Stopping";
        var stopping = state == "Stopping";
        var locked = _regs.GetValueOrDefault(0x0001003Cu) != 0;
        // 只在批量写时保留前序值，避免用旧寄存器误判同值重写。
        Dictionary<uint, uint>? projected = count > 1 ? new() : null;
        for (int i = 0; i < count; i++)
        {
            var address = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 8, 4));
            var value = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 8 + 4, 4));
            if (address == 0x0A00)
            {
                if ((_ccp != 0 && !IsController(remote)) || value > 2)
                {
                    SendAck(remote, AckWriteReg, reqId, [], 0x8006);
                    return;
                }
                hasControl = value != 0;
                if (!hasControl)
                {
                    locked = false;
                    stopping |= active;
                }
                continue;
            }
            if (!hasControl)
            {
                SendAck(remote, AckWriteReg, reqId, [], 0x8006);
                return;
            }
            if (address == 0x0001001C && value == 1 && stopping)
            {
                SendAck(remote, AckWriteReg, reqId, [], 0x8007);
                return;
            }
            if (!_regs.ContainsKey(address) && address is not (0x0001001C or 0x00010020 or 0x0001002C))
            {
                SendAck(remote, AckWriteReg, reqId, [], 0x8003);
                return;
            }
            if (address == 0x00010000 && (value < ProtocolConstants.MinWidth || value > ProtocolConstants.MaxWidth || value % 4 != 0) ||
                address == 0x00010004 && (value < ProtocolConstants.MinHeight || value > ProtocolConstants.MaxHeight || value % 2 != 0) ||
                address == 0x00010038 && value is < 20 or > 12000 ||
                address % 4 != 0 || address == 0x00010010 && value is not (ProtocolConstants.PixelFormatMono8 or ProtocolConstants.PixelFormatRgb8Packed) ||
                address == 0x00010018 && value > 2 || address is 0x00010024 or 0x00010028 && value > 1 ||
                address == 0x00010070 && value is < 1 or > 65535 || address == 0x0D08 && value > 1000000)
            {
                SendAck(remote, AckWriteReg, reqId, [], 0x8002);
                return;
            }
            bool payloadChange = address is 0x00010000 or 0x00010004 or 0x00010010;
            bool sessionChange = address is 0x00010018 or 0x00010024 or 0x00010028 or 0x00010070 or 0x0D00 or 0x0D18;
            if (((locked || active) && payloadChange || active && sessionChange) &&
                value != (projected != null && projected.TryGetValue(address, out var prior) ? prior : ReadRegister(address)) &&
                !(address == 0x0D00 && value == 0 && stopping))
            {
                SendAck(remote, AckWriteReg, reqId, [], 0x8006);
                return;
            }
            if (projected != null) projected[address] = value;
            if (address == 0x0001003C) locked = value != 0;
            if (address == 0x0001001C && value == 1) active = true;
            if (address == 0x00010020 && value == 1 && active) stopping = true;
        }
        // 只诊断同一控制会话内连续重复的单条软触发，客户端可能合法复用编号。
        if (count == 1 && BinaryPrimitives.ReadUInt64BigEndian(payload) == 0x0001002C00000001UL)
        {
            var sessionId = _streamer.SessionId;
            if (sessionId != 0 && _lastSoftwareRequest is { } previous && previous.Session == sessionId &&
                previous.Id == reqId && Stopwatch.GetElapsedTime(previous.Tick).TotalMilliseconds < 500)
            {
                _repeatedSoftwareRequests++;
                _log.Info("GVCP", $"Repeated software trigger id={reqId} session={sessionId}", Id);
            }
            _lastSoftwareRequest = (sessionId, reqId, Stopwatch.GetTimestamp());
        }
        for (int i = 0; i < count; i++)
        {
            var addr = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 8, 4));
            var val = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(i * 8 + 4, 4));
            WriteRegister(addr, val, remote);
        }
        var outBuf = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(2, 2), (ushort)count);
        SendAck(remote, AckWriteReg, reqId, outBuf);
    }

    private void HandleReadMem(IPEndPoint remote, ushort reqId, ReadOnlySpan<byte> payload)
    {
        if (_ccp == 1 && !IsController(remote))
        {
            SendAck(remote, AckReadMem, reqId, [], 0x8006);
            return;
        }
        if (payload.Length != 8)
        {
            SendAck(remote, AckReadMem, reqId, [], 0x8002);
            return;
        }
        var addr = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(0, 4));
        var count = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(6, 2));
        // MVS 和 VisionPro 实测 XML 读取请求为 536 字节数据，保留这一兼容上限。
        if (count == 0 || count > 536 || count % 4 != 0 || addr % 4 != 0 || addr > uint.MaxValue - count ||
            (addr > 0x00010070 && (addr < GenICamXmlBuilder.XmlBaseAddress || addr >= GenICamXmlBuilder.XmlBaseAddress + _xmlBytes.Length)))
        {
            SendAck(remote, AckReadMem, reqId, [], 0x8002);
            return;
        }
        var outBuf = new byte[4 + count];
        BinaryPrimitives.WriteUInt32BigEndian(outBuf.AsSpan(0, 4), addr);
        ReadMemory(addr, outBuf.AsSpan(4, count));
        SendAck(remote, AckReadMem, reqId, outBuf);
    }

    private void HandleWriteMem(IPEndPoint remote, ushort reqId, ReadOnlySpan<byte> payload)
    {
        if (!IsController(remote))
        {
            SendAck(remote, AckWriteMem, reqId, [], 0x8006);
            return;
        }
        if (payload.Length < 8 || payload.Length > 516 || payload.Length % 4 != 0)
        {
            SendAck(remote, AckWriteMem, reqId, [], 0x8002);
            return;
        }
        var addr = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(0, 4));
        var bytes = payload.Slice(4);
        if (addr >= 0x00E8 && addr < 0x00F8 && addr % 4 == 0 && bytes.Length <= 0x00F8 - addr)
        {
            var offset = (int)(addr - 0x00E8);
            var copy = Math.Min(bytes.Length, _userDefinedName.Length - offset);
            bytes.Slice(0, copy).CopyTo(_userDefinedName.AsSpan(offset, copy));
        }
        else { SendAck(remote, AckWriteMem, reqId, [], 0x8003); return; }
        var outBuf = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(2, 2), (ushort)bytes.Length);
        SendAck(remote, AckWriteMem, reqId, outBuf);
    }

    private uint ReadRegister(uint addr)
    {
        return addr switch
        {
            0x0000 => 0x00010002,
            0x0004 => 0x80000001,
            0x0008 => BinaryPrimitives.ReadUInt16BigEndian(_macBytes.AsSpan(0, 2)),
            0x000C => BinaryPrimitives.ReadUInt32BigEndian(_macBytes.AsSpan(2, 4)),
            0x0010 => 0x00000007,
            0x0014 => 0x00000005,
            0x0024 => IpToUInt32(_ip),
            0x0034 => IpToUInt32(_mask),
            0x0044 => 0,
            0x0600 => 1,
            0x0900 => 0,
            0x0904 => 1,
            0x0934 => _regs.GetValueOrDefault(0x0934u, 0xC0000004u),
            0x0938 => _regs.GetValueOrDefault(0x0938u, 3000u),
            0x093C => 0,
            0x0940 => 1000000000,
            0x0A00 => _ccp,
            0x0D1C => (uint)_streamer.SourcePort,
            0x0D20 => 0,
            0x0001006C => (uint)ProtocolConstants.BytesPerPixel(_streamer.PixelFormat),
            _ => _regs.GetValueOrDefault(addr)
        };
    }

    private void WriteRegister(uint addr, uint val, IPEndPoint sender)
    {
        switch (addr)
        {
            case 0x0A00:
                if (val == 0) ReleaseControlLocked("CCP release");
                else
                {
                    _ccp = val;
                    _controllerEndpoint = sender;
                    _lastControllerTick = Stopwatch.GetTimestamp();
                    _log.Info("GVCP", $"CCP={val} controller={sender}", Id);
                }
                break;

            case 0x0938:
                _regs[addr] = Math.Clamp(val, 500, 60000);
                break;

            case 0x0D00:
                if ((val & 0xFFFF) == 0 && _streamer.AcquisitionState == "Stopping")
                    _streamer.StopAcquisition(abort: true);
                _regs[addr] = val & 0xFFFF;
                _streamer.DestPort = (int)(val & 0xFFFF);
                break;

            case 0x0D04:
                var pktSize = val & 0xFFFF;
                if (pktSize >= 576 && pktSize <= 9000)
                {
                    _regs[addr] = pktSize;
                    _streamer.PacketSize = pktSize;
                }
                if ((val & 0x80000000u) != 0) _streamer.SendTestPacket(_regs[addr]);
                break;

            case 0x0D08:
                _packetDelayExplicit = true;
                _regs[addr] = val;
                _streamer.PacketDelay = val;
                break;

            case 0x0D18:
                _regs[addr] = val;
                _streamer.DestIp = UInt32ToIp(val);
                break;

            case 0x00010000:
                var w = ProtocolConstants.AlignWidth((int)val);
                _regs[addr] = (uint)w;
                _streamer.Width = w;
                break;

            case 0x00010004:
                var h = ProtocolConstants.AlignHeight((int)val);
                _regs[addr] = (uint)h;
                _streamer.Height = h;
                break;

            case 0x00010010:
                var fmtName = ProtocolConstants.PixelFormatName(val);
                _regs[addr] = ProtocolConstants.PixelFormatCode(fmtName);
                _regs[0x0001006C] = (uint)ProtocolConstants.BytesPerPixel(fmtName);
                _streamer.PixelFormat = fmtName;
                UpdateDefaultPacketDelay();
                break;

            case 0x00010070:
                _regs[addr] = val;
                _streamer.AcquisitionFrameCount = val;
                break;

            case 0x00010018:
                _regs[addr] = val;
                _streamer.AcquisitionMode = val;
                UpdateDefaultPacketDelay();
                break;

            case 0x0001001C:
                if (val == 1) _streamer.StartAcquisition();
                break;

            case 0x00010020:
                if (val == 1) _streamer.StopAcquisition();
                break;

            case 0x00010024:
                _regs[addr] = val;
                _streamer.TriggerMode = val;
                break;

            case 0x00010028:
                _regs[addr] = val;
                _streamer.TriggerSource = val;
                break;

            case 0x0001002C:
                // SDK 写命令的 ACK 与实际触发准入分开，不能阻塞等待图像完成。
                if (val == 1 && _streamer.TryTrigger(0, _streamer.SessionId, out _) is string rejected)
                {
                    _rejectedSoftwareRequests++;
                    _log.Warn("GVCP", $"Software trigger rejected: {rejected}", Id);
                }
                break;

            case 0x00010038:
                _regs[addr] = val;
                _streamer.FrameRate = val / 100.0;
                break;

            case 0x0001003C:
                _regs[addr] = val;
                _streamer.IsLocked = val != 0;
                break;

            default:
                _regs[addr] = val;
                break;
        }
    }

    private void UpdateDefaultPacketDelay()
    {
        if (_packetDelayExplicit) return;
        // WSL2 本机实测：VisionPro RGB8 单帧在 15/30 us 下偶发重传失败，100 us 重复四次成功。
        // 仅调整未显式配置的单帧色彩图默认值，连续采集保持原有节流。
        uint delay = _streamer.PixelFormat == "RGB8Packed" &&
            _streamer.AcquisitionMode == ProtocolConstants.AcqModeSingleFrame ? 100000u : 15000u;
        _regs[0x0D08] = delay;
        _streamer.PacketDelay = delay;
    }

    private void ReadMemory(uint addr, Span<byte> dest)
    {
        dest.Clear();
        if (addr >= GenICamXmlBuilder.XmlBaseAddress && addr < GenICamXmlBuilder.XmlBaseAddress + (uint)_xmlBytes.Length)
        {
            var offset = (int)(addr - GenICamXmlBuilder.XmlBaseAddress);
            var copy = Math.Min(dest.Length, _xmlBytes.Length - offset);
            _xmlBytes.AsSpan(offset, copy).CopyTo(dest);
            return;
        }
        if (addr >= 0x0200 && addr < 0x0400)
        {
            var offset = (int)(addr - 0x0200);
            var copy = Math.Min(dest.Length, _firstUrlBytes.Length - offset);
            _firstUrlBytes.AsSpan(offset, copy).CopyTo(dest);
            return;
        }
        if (addr >= 0x0048 && addr < 0x00F8)
        {
            var block = BuildBootstrapStrings();
            var offset = (int)(addr - 0x0048);
            var copy = Math.Min(dest.Length, block.Length - offset);
            block.AsSpan(offset, copy).CopyTo(dest);
            return;
        }
        for (int i = 0; i + 4 <= dest.Length; i += 4)
        {
            BinaryPrimitives.WriteUInt32BigEndian(dest.Slice(i, 4), ReadRegister(addr + (uint)i));
        }
    }

    private byte[] BuildDiscoveryPayload()
    {
        var buf = new byte[248];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), 2);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4, 4), 0x80000001);
        Buffer.BlockCopy(_macBytes, 0, buf, 10, 6);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(16, 4), 0x00000007);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(20, 4), 0x00000005);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(36, 4), IpToUInt32(_ip));
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(52, 4), IpToUInt32(_mask));
        WriteAscii(buf.AsSpan(72, 32), _cfg.VendorName);
        WriteAscii(buf.AsSpan(104, 32), _cfg.ModelName);
        WriteAscii(buf.AsSpan(136, 32), "1.0.0");
        WriteAscii(buf.AsSpan(168, 48), "Standard GigE Vision Virtual Camera");
        WriteAscii(buf.AsSpan(216, 16), _cfg.SerialNumber);
        Buffer.BlockCopy(_userDefinedName, 0, buf, 232, 16);
        return buf;
    }

    private byte[] BuildBootstrapStrings()
    {
        var buf = new byte[176];
        WriteAscii(buf.AsSpan(0x0048 - 0x0048, 32), _cfg.VendorName);
        WriteAscii(buf.AsSpan(0x0068 - 0x0048, 32), _cfg.ModelName);
        WriteAscii(buf.AsSpan(0x0088 - 0x0048, 32), "1.0.0");
        WriteAscii(buf.AsSpan(0x00A8 - 0x0048, 48), "Standard GigE Vision Virtual Camera");
        WriteAscii(buf.AsSpan(0x00D8 - 0x0048, 16), _cfg.SerialNumber);
        Buffer.BlockCopy(_userDefinedName, 0, buf, 0x00E8 - 0x0048, 16);
        return buf;
    }

    private void SendAck(IPEndPoint remote, ushort ackCode, ushort reqId, ReadOnlySpan<byte> payload, ushort status = 0)
    {
        if (status != 0) _log.Warn("GVCP", $"ACK error={status:X4} command={ackCode:X4} id={reqId} remote={remote}", Id);
        var pkt = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(pkt, status);
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), ackCode);
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(4, 2), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(6, 2), reqId);
        payload.CopyTo(pkt.AsSpan(8));
        _udp.Send(pkt, pkt.Length, remote);
    }

    private bool IsController(IPEndPoint remote) => _ccp != 0 && remote.Equals(_controllerEndpoint);

    public void CheckHeartbeatTimeout()
    {
        lock (_handleLock) if (!_disposed) CheckHeartbeatTimeoutLocked();
    }

    private void CheckHeartbeatTimeoutLocked()
    {
        if (_ccp == 0 || _controllerEndpoint is null) return;
        var timeoutMs = _regs.GetValueOrDefault(0x0938u, 3000u);
        if (Stopwatch.GetElapsedTime(_lastControllerTick).TotalMilliseconds > timeoutMs)
            ReleaseControlLocked("heartbeat timeout");
    }

    private void ReleaseControlLocked(string reason)
    {
        _ccp = 0;
        _lastSoftwareRequest = null;
        _controllerEndpoint = null;
        _regs[0x0001003C] = 0;
        _streamer.IsLocked = false;
        _streamer.StopAcquisition(abort: true);
        _streamer.DestIp = null;
        _streamer.DestPort = 0;
        _regs[0x0D00] = 0;
        _regs[0x0D18] = 0;
        _log.Info("GVCP", $"Control released: {reason}", Id);
    }

    private static uint IpToUInt32(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());

    private static IPAddress UInt32ToIp(uint val)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, val);
        return new IPAddress(bytes);
    }

    private static void WriteAscii(Span<byte> dest, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text ?? "");
        var len = Math.Min(bytes.Length, dest.Length - 1);
        bytes.AsSpan(0, len).CopyTo(dest);
    }

    private static string ReadAscii(ReadOnlySpan<byte> src)
    {
        var idx = src.IndexOf((byte)0);
        return Encoding.ASCII.GetString(idx >= 0 ? src[..idx] : src);
    }

    private static string FormatMac(byte[] mac) => BitConverter.ToString(mac).Replace('-', ':');

    public void Dispose()
    {
        lock (_handleLock)
        {
            if (_disposed) return;
            _disposed = true;
            _streamer.StopAcquisition(abort: true);
        }
        _cts.Cancel();
        _udp.Dispose();
        _rxTask?.GetAwaiter().GetResult();
        _streamer.Dispose();
        _cts.Dispose();
    }
}
