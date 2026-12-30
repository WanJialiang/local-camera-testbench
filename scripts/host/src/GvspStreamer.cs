using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace VirtualCameraHost;

public sealed class GvspStreamer : IDisposable
{
    private readonly string _cameraId;
    private readonly UdpClient _udp;
    private readonly ImageSourceProvider _source;
    private readonly FaultController _faults;
    private readonly JsonLogger _log;
    private readonly object _sync = new();
    private readonly object _txSync = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private AcquisitionSession? _session;
    private long _sessionId;
    private bool _disposed;
    private bool _faulted;
    private long _streamEpoch;
    private long _lastEpoch;
    // 测试包和重传在独立有界队列等待发送锁，避免阻塞 GVCP 接收。
    private readonly Channel<Action> _controlPackets = Channel.CreateBounded<Action>(16);
    private readonly Task _controlWorker;
    private ushort _blockId = 1;
    private long _frameCounter;
    private long _framesSent;
    private long _framesAcquired;
    public long FramesAcquired => Interlocked.Read(ref _framesAcquired);
    public uint AcquisitionFrameCount { get; set; } = 1;

    // 复用单帧发包缓冲；重传直接基于上一帧原图按 packetId 现算偏移，避免每包堆分配
    private byte[] _sendBuf = new byte[8 + 8192];
    private ushort _lastBlockId;
    private byte[]? _lastImageBytes;
    private byte[]? _patternWork;
    private bool _lastWasPattern;
    private int _lastWidth;
    private int _lastHeight;
    private int _lastMaxChunk;
    private string _lastPixelFormat = "Mono8";
    private ulong _lastTicks;
    private uint _lastTrailerPacketId;
    private readonly HashSet<uint> _intentionallyDropped = new();

    public int SourcePort { get; }
    public int Width { get; set; } = 640;
    public int Height { get; set; } = 480;
    public string PixelFormat { get; set; } = "Mono8";
    public uint PacketSize { get; set; } = 1500;
    public uint PacketDelay { get; set; } = 15000;
    public double FrameRate { get; set; } = 10.0;
    public uint TriggerMode { get; set; }     // 0=Off, 1=On
    public uint TriggerSource { get; set; }   // 0=Software, 1=Line0
    public uint AcquisitionMode { get; set; } = ProtocolConstants.AcqModeContinuous; // 0=Single, 1=Multi, 2=Continuous
    public bool IsLocked { get; set; }
    private IPAddress? _destIp;
    private int _destPort;
    public IPAddress? DestIp
    {
        get { lock (_sync) return _destIp; }
        set
        {
            lock (_sync)
            {
                if (Equals(_destIp, value)) return;
                _destIp = value;
                Interlocked.Increment(ref _streamEpoch);
            }
        }
    }
    public int DestPort
    {
        get { lock (_sync) return _destPort; }
        set
        {
            lock (_sync)
            {
                if (_destPort == value) return;
                _destPort = value;
                Interlocked.Increment(ref _streamEpoch);
            }
        }
    }
    public bool IsAcquiring { get { lock (_sync) return _session != null; } }
    private TaskCompletionSource? _sessionEnding;

    // 仅暴露异步结束通知，避免在会话锁中触发 HTTP 层的同步取消回调。
    internal (long Id, Task Ending) CaptureSession()
    {
        lock (_sync) return (_session?.Id ?? 0, _sessionEnding?.Task ?? Task.CompletedTask);
    }

    public long SessionId { get { lock (_sync) return _session?.Id ?? 0; } }
    public string AcquisitionState
    {
        get
        {
            lock (_sync) return _session is { } s
                ? s.Stopping ? "Stopping" : s.FreeRunning ? "FreeRunning" : "Armed"
                : _faulted ? "Faulted" : "Idle";
        }
    }
    public long FramesSent => Interlocked.Read(ref _framesSent);

    public GvspStreamer(string cameraId, IPAddress bindIp, ImageSourceProvider source, FaultController faults, JsonLogger log)
    {
        _cameraId = cameraId;
        _source = source;
        _faults = faults;
        _log = log;
        _udp = new UdpClient(new IPEndPoint(bindIp, 0));
        _udp.Client.SendBufferSize = 4 * 1024 * 1024;
        SourcePort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
        _controlWorker = Task.Run(async () =>
        {
            await foreach (var command in _controlPackets.Reader.ReadAllAsync()) command();
        });
    }

    public void StartAcquisition()
    {
        lock (_sync)
        {
            if (_disposed || _session != null) return;
            _faulted = false;
            Interlocked.Increment(ref _streamEpoch);
            var budget = AcquisitionMode switch
            {
                ProtocolConstants.AcqModeSingleFrame => 1L,
                ProtocolConstants.AcqModeMultiFrame => AcquisitionFrameCount,
                _ => long.MaxValue
            };
            var session = new AcquisitionSession(++_sessionId, TriggerMode == 0, TriggerSource, budget);
            _sessionEnding = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _session = session;
            session.Worker = Task.Run(() => RunSessionAsync(session, budget));
        }
    }

    public void StopAcquisition(bool abort = false)
    {
        lock (_sync)
        {
            if (abort) Interlocked.Increment(ref _streamEpoch);
            if (_session is not { } session) { _faulted = false; return; }
            // 重复普通停止不能延长首个截止时间，断连仍可升级为立即中止。
            if (session.Stopping && !abort) return;
            session.Stopping = true;
            _sessionEnding?.TrySetResult();
            session.Triggers.Writer.TryComplete();
            // 令牌仅供本发送任务等待使用，没有外部回调；不在控制路径等待任务。
            session.Stop.Cancel();
            if (abort) session.Abort.Cancel();
            else session.Abort.CancelAfter(TimeSpan.FromSeconds(2));
        }
    }

    public bool FireSoftwareTrigger() => TryTrigger(0, SessionId, out _) == null;

    public Task<bool> FireHardwareTriggerAsync(long sessionId)
        => TryTrigger(1, sessionId, out var result) == null ? result : Task.FromResult(false);

    internal string? TryTrigger(uint source, long sessionId, out Task<bool> result)
    {
        lock (_sync)
        {
            result = Task.FromResult(false);
            if (_session is not { } session || session.Id != sessionId) return "inactive";
            if (session.Stopping || _faults.IsDisconnected()) return "stopping";
            if (session.FreeRunning || session.TriggerSource != source) return "wrong_source";
            if (session.TriggerBudget == 0) return "exhausted";
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!session.Triggers.Writer.TryWrite(completion)) return "queue_full";
            if (session.TriggerBudget != long.MaxValue) session.TriggerBudget--;
            result = completion.Task;
            return null;
        }
    }

    public void SendTestPacket(uint scpsPacketSize)
    {
        IPEndPoint dest;
        long epoch;
        lock (_sync)
        {
            if (DestIp is null || DestPort <= 0) return;
            dest = new IPEndPoint(DestIp, DestPort);
            epoch = Interlocked.Read(ref _streamEpoch);
        }

        // SDK 在获取推荐包大小时依赖测试包与 WRITEREG_ACK 的顺序。
        // 空闲发送通道立即发出测试包，繁忙时才进入有界请求队列。
        if (Monitor.TryEnter(_txSync))
        {
            try { SendTestPacketLocked(scpsPacketSize, dest, epoch); }
            finally { Monitor.Exit(_txSync); }
        }
        else if (!_controlPackets.Writer.TryWrite(() =>
        {
            lock (_txSync) SendTestPacketLocked(scpsPacketSize, dest, epoch);
        }))
            _log.Warn("GVSP", "Test packet queue full", _cameraId);
    }

    private void SendTestPacketLocked(uint scpsPacketSize, IPEndPoint dest, long epoch)
    {
        if (epoch != Interlocked.Read(ref _streamEpoch)) return;
        var udpPayloadLen = Math.Clamp((int)scpsPacketSize - 28, 36, 8972);
        try
        {
            var buf = new byte[udpPayloadLen];
            _udp.Send(buf, buf.Length, dest);
            _log.Info("GVSP", $"TestPacket sent size={udpPayloadLen} dest={dest}", _cameraId);
        }
        catch (Exception ex)
        {
            _log.Warn("GVSP", $"TestPacket failed: {ex.Message}", _cameraId);
        }
    }

    public void QueueResend(ushort blockId, uint firstPacketId, uint lastPacketId)
    {
        var epoch = Interlocked.Read(ref _streamEpoch);
        if (!_controlPackets.Writer.TryWrite(() => ResendPacketsCore(blockId, firstPacketId, lastPacketId, epoch)))
            _log.Warn("GVSP", "Resend queue full", _cameraId);
    }

    private int ResendPacketsCore(ushort blockId, uint firstPacketId, uint lastPacketId, long epoch)
    {
        IPEndPoint dest;
        lock (_sync)
        {
            if (DestIp is null || DestPort <= 0) return 0;
            dest = new IPEndPoint(DestIp, DestPort);
        }

        var resent = 0;
        lock (_txSync)
        {
            if (epoch != Interlocked.Read(ref _streamEpoch) || epoch != _lastEpoch || blockId != _lastBlockId || _lastImageBytes is null || _lastMaxChunk <= 0)
            {
                _log.Info("GVSP", $"Resend cache miss request block={blockId} epoch={epoch}, last block={_lastBlockId} epoch={_lastEpoch}, current epoch={Interlocked.Read(ref _streamEpoch)}", _cameraId);
                return 0;
            }
            var image = _lastImageBytes;
            var maxChunk = _lastMaxChunk;
            var trailerPid = _lastTrailerPacketId;
            var pixelFormatCode = ProtocolConstants.PixelFormatCode(_lastPixelFormat);
            var end = Math.Min(Math.Min(lastPacketId, trailerPid), firstPacketId + 512);
            EnsureSendBuffer(Math.Max(44, 8 + maxChunk));

            for (uint pid = firstPacketId; pid <= end; pid++)
            {
                if (epoch != Interlocked.Read(ref _streamEpoch)) break;
                if (_intentionallyDropped.Contains(pid)) continue;
                try
                {
                    if (pid == 0)
                    {
                        WriteLeader(_sendBuf, blockId, _lastTicks, pixelFormatCode, _lastWidth, _lastHeight);
                        _udp.Send(_sendBuf, 44, dest);
                        resent++;
                    }
                    else if (pid == trailerPid)
                    {
                        WriteTrailer(_sendBuf, blockId, pid, _lastHeight);
                        _udp.Send(_sendBuf, 16, dest);
                        resent++;
                    }
                    else
                    {
                        var offset = (int)((pid - 1) * maxChunk);
                        if (offset < 0 || offset >= image.Length) continue;
                        var chunk = Math.Min(maxChunk, image.Length - offset);
                        WritePayloadHeader(_sendBuf, blockId, pid);
                        Buffer.BlockCopy(image, offset, _sendBuf, 8, chunk);
                        _udp.Send(_sendBuf, 8 + chunk, dest);
                        resent++;
                    }
                }
                catch
                {
                    break;
                }
            }
        }
        if (resent > 0)
        {
            _log.Info("GVSP", $"Resent {resent} packets for blockId={blockId} ({firstPacketId}..{lastPacketId})", _cameraId);
        }
        return resent;
    }

    private async Task RunSessionAsync(AcquisitionSession session, long remaining)
    {
        var ct = session.Stop.Token;
        try
        {
            // 等待启动命令 ACK，兼容现有 SDK 首帧接收。
            if (session.FreeRunning)
            {
                await Task.Delay(15, ct);
                while (!ct.IsCancellationRequested)
                {
                    var start = Stopwatch.GetTimestamp();
                    SendOneFrame("freerun", session);
                    if (--remaining == 0) break;
                    var delay = Math.Max(1, (int)(1000 / Math.Clamp(FrameRate, 0.2, 120.0)
                        - Stopwatch.GetElapsedTime(start).TotalMilliseconds));
                    await Task.Delay(delay, ct);
                }
            }
            else
            {
                await foreach (var request in session.Triggers.Reader.ReadAllAsync(ct))
                {
                    try { request.TrySetResult(SendOneFrame(session.TriggerSource == 0 ? "soft-trigger" : "cli-hw-trigger", session) == FrameResult.Sent); }
                    catch { request.TrySetResult(false); throw; }
                    if (--remaining == 0) break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            session.Faulted = true;
            _log.Error("GVSP", $"Acquisition worker failed: {ex.Message}", _cameraId);
        }
        finally
        {
            session.Triggers.Writer.TryComplete();
            while (session.Triggers.Reader.TryRead(out var pending)) pending.TrySetResult(false);
            lock (_sync)
            {
                if (ReferenceEquals(_session, session))
                {
                    _faulted = session.Faulted;
                    _sessionEnding?.TrySetResult();
                    _sessionEnding = null;
                    _session = null;
                }
                session.Dispose();
            }
        }
    }

    private enum FrameResult { Sent, Timeout, Cancelled, SourceError, TransportError }

    private FrameResult SendOneFrame(string reason, AcquisitionSession session)
    {
        var ct = session.Stop.Token;
        var abort = session.Abort.Token;
        long epoch;
        if (ct.IsCancellationRequested) return FrameResult.Cancelled;

        if (_faults.IsDisconnected())
        {
            _log.Warn("FAULT", $"Frame suppressed (disconnected, reason={reason})", _cameraId);
            return FrameResult.Cancelled;
        }

        if (_faults.ConsumeTimeout())
        {
            Interlocked.Increment(ref _framesAcquired);
            _log.Warn("FAULT", $"Injected timeout fault: dropped entire frame (reason={reason})", _cameraId);
            return FrameResult.Timeout;
        }

        var injectedDelay = _faults.ConsumeDelayMs();
        if (injectedDelay > 0)
        {
            _log.Warn("FAULT", $"Injected delay fault: sleeping {injectedDelay}ms (reason={reason})", _cameraId);
            if (ct.WaitHandle.WaitOne(injectedDelay)) return FrameResult.Cancelled;
        }

        IPEndPoint? dest;
        int w, h;
        string fmt;
        uint pktSize;
        ushort blockId;
        long frameNo;
        bool locked;

        lock (_sync)
        {
            if (ct.IsCancellationRequested || !ReferenceEquals(_session, session)) return FrameResult.Cancelled;
            if (DestIp is null || DestPort <= 0)
            {
                _log.Warn("GVSP", "Cannot send frame: destination not configured", _cameraId);
                return FrameResult.TransportError;
            }
            dest = new IPEndPoint(DestIp, DestPort);
            epoch = Interlocked.Read(ref _streamEpoch);
            w = Width;
            h = Height;
            fmt = PixelFormat;
            pktSize = PacketSize;
            locked = IsLocked;
            blockId = _blockId;
            _blockId = _blockId == ushort.MaxValue ? (ushort)1 : (ushort)(_blockId + 1);
            frameNo = Interlocked.Increment(ref _frameCounter);
        }

        FrameData frame;
        try
        {
            frame = _source.GetNextFrame(w, h, fmt, blockId, frameNo, locked, _patternWork);
        }
        catch (Exception ex)
        {
            _log.Error("SOURCE", $"Failed to load frame: {ex.Message}", _cameraId);
            return FrameResult.SourceError;
        }

        Interlocked.Increment(ref _framesAcquired);
        var image = frame.Bytes;
        if (frame.IsPattern) _patternWork = image;
        var totalBytes = image.Length;
        var pixelFormatCode = ProtocolConstants.PixelFormatCode(fmt);
        var dropCount = _faults.ConsumeDropPackets();
        var ticks = (ulong)(_clock.Elapsed.TotalSeconds * 1_000_000_000.0);
        var maxChunk = Math.Clamp((int)pktSize - 36, 500, 8964);
        var paceTicks = (long)(PacketDelay * (double)Stopwatch.Frequency / 1_000_000_000);

        try
        {
            uint packetId = 1;
            var droppedCount = 0;

            lock (_txSync)
            {
                if (ct.IsCancellationRequested || epoch != Interlocked.Read(ref _streamEpoch)) return FrameResult.Cancelled;
                EnsureSendBuffer(Math.Max(44, 8 + maxChunk));
                HashSet<uint>? droppedPackets = dropCount > 0 ? new() : null;

                // 1. GVSP Data Leader (44 bytes)
                WriteLeader(_sendBuf, blockId, ticks, pixelFormatCode, w, h);
                _udp.Send(_sendBuf, 44, dest);

                // 2. GVSP Payload packets（零每包堆分配）
                var offset = 0;
                while (offset < totalBytes)
                {
                    if (abort.IsCancellationRequested) return FrameResult.Cancelled;
                    var pStart = Stopwatch.GetTimestamp();
                    var chunk = Math.Min(maxChunk, totalBytes - offset);
                    WritePayloadHeader(_sendBuf, blockId, packetId);
                    Buffer.BlockCopy(image, offset, _sendBuf, 8, chunk);

                    // 若注入丢包故障，从第 2 个 Payload 包开始跳过 dropCount 个包
                    if (dropCount > 0 && packetId >= 2 && droppedCount < dropCount)
                    {
                        droppedPackets!.Add(packetId);
                        droppedCount++;
                    }
                    else
                    {
                        _udp.Send(_sendBuf, 8 + chunk, dest);
                    }

                    offset += chunk;
                    packetId++;
                    while (Stopwatch.GetTimestamp() - pStart < paceTicks)
                    {
                        if (abort.IsCancellationRequested) return FrameResult.Cancelled;
                        var remainingTicks = paceTicks - (Stopwatch.GetTimestamp() - pStart);
                        if (remainingTicks >= Stopwatch.Frequency / 1000)
                        {
                            if (abort.WaitHandle.WaitOne(1)) return FrameResult.Cancelled;
                        }
                        else if (remainingTicks > Stopwatch.Frequency / 5000)
                            Thread.Yield();
                        else
                            Thread.SpinWait(12);
                    }
                }

                // 3. GVSP Data Trailer (16 bytes)
                if (abort.IsCancellationRequested) return FrameResult.Cancelled;
                WriteTrailer(_sendBuf, blockId, packetId, h);
                _udp.Send(_sendBuf, 16, dest);

                _intentionallyDropped.Clear();
                if (droppedPackets != null) _intentionallyDropped.UnionWith(droppedPackets);
                _lastEpoch = epoch;
                _lastBlockId = blockId;
                // 仅在发帧完整且持发送锁时交换：重传仍持有旧图像时不得覆盖旧缓冲。
                if (_lastWasPattern)
                    _patternWork = _lastImageBytes;
                else if (frame.IsPattern)
                    _patternWork = null;
                _lastImageBytes = image;
                _lastWasPattern = frame.IsPattern;
                _lastWidth = w;
                _lastHeight = h;
                _lastMaxChunk = maxChunk;
                _lastPixelFormat = fmt;
                _lastTicks = ticks;
                _lastTrailerPacketId = packetId;
            }

            Interlocked.Increment(ref _framesSent);
            _log.Info("GVSP", $"Sent frame blockId={blockId} {w}x{h} {fmt} packets={packetId + 1} dropped={droppedCount} src={frame.SourceLabel}", _cameraId,
                new Dictionary<string, object?>
                {
                    ["reason"] = reason,
                    ["dest"] = dest.ToString(),
                    ["origSize"] = $"{frame.OriginalWidth}x{frame.OriginalHeight}",
                    ["resized"] = frame.WasResized
                });
            return FrameResult.Sent;
        }
        catch (Exception ex)
        {
            _log.Error("GVSP", $"Send frame failed: {ex.Message}", _cameraId);
            return FrameResult.TransportError;
        }
    }

    private void EnsureSendBuffer(int requiredLen)
    {
        if (_sendBuf.Length < requiredLen)
        {
            _sendBuf = new byte[requiredLen];
        }
    }

    private static void WriteLeader(Span<byte> leader, ushort blockId, ulong ticks, uint pixelFormatCode, int w, int h)
    {
        leader[..44].Clear();
        BinaryPrimitives.WriteUInt16BigEndian(leader.Slice(2, 2), blockId);
        leader[4] = 0x01; // Leader
        BinaryPrimitives.WriteUInt16BigEndian(leader.Slice(10, 2), 0x0001); // Image
        BinaryPrimitives.WriteUInt64BigEndian(leader.Slice(12, 8), ticks);
        BinaryPrimitives.WriteUInt32BigEndian(leader.Slice(20, 4), pixelFormatCode);
        BinaryPrimitives.WriteUInt32BigEndian(leader.Slice(24, 4), (uint)w);
        BinaryPrimitives.WriteUInt32BigEndian(leader.Slice(28, 4), (uint)h);
    }

    private static void WritePayloadHeader(Span<byte> pkt, ushort blockId, uint packetId)
    {
        pkt[0] = 0;
        pkt[1] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.Slice(2, 2), blockId);
        pkt[4] = 0x03; // Payload
        pkt[5] = (byte)((packetId >> 16) & 0xFF);
        pkt[6] = (byte)((packetId >> 8) & 0xFF);
        pkt[7] = (byte)(packetId & 0xFF);
    }

    private static void WriteTrailer(Span<byte> trailer, ushort blockId, uint packetId, int h)
    {
        trailer[..16].Clear();
        BinaryPrimitives.WriteUInt16BigEndian(trailer.Slice(2, 2), blockId);
        trailer[4] = 0x02; // Trailer
        trailer[5] = (byte)((packetId >> 16) & 0xFF);
        trailer[6] = (byte)((packetId >> 8) & 0xFF);
        trailer[7] = (byte)(packetId & 0xFF);
        BinaryPrimitives.WriteUInt16BigEndian(trailer.Slice(10, 2), 0x0001);
        BinaryPrimitives.WriteUInt32BigEndian(trailer.Slice(12, 4), (uint)h);
    }

    public void Dispose()
    {
        Task? worker;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            worker = _session?.Worker;
        }
        StopAcquisition(abort: true);
        worker?.GetAwaiter().GetResult();
        _controlPackets.Writer.TryComplete();
        _controlWorker.GetAwaiter().GetResult();
        lock (_txSync) _udp.Dispose();
    }
}
