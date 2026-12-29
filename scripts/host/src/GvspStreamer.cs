using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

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

    private CancellationTokenSource? _acqCts;
    private Task? _loopTask;
    private ushort _blockId = 1;
    private long _frameCounter;
    private long _framesSent;

    // 复用单帧发包缓冲；重传直接基于上一帧原图按 packetId 现算偏移，避免每包堆分配
    private byte[] _sendBuf = new byte[8 + 8192];
    private ushort _lastBlockId;
    private byte[]? _lastImageBytes;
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
    public uint PacketDelay { get; set; }
    public double FrameRate { get; set; } = 10.0;
    public uint TriggerMode { get; set; }     // 0=Off, 1=On
    public uint TriggerSource { get; set; }   // 0=Software, 1=Line0
    public uint AcquisitionMode { get; set; } = ProtocolConstants.AcqModeContinuous; // 0=Single, 1=Multi, 2=Continuous
    public bool IsLocked { get; set; }
    public IPAddress? DestIp { get; set; }
    public int DestPort { get; set; }
    public bool IsAcquiring { get; private set; }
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
    }

    public void StartAcquisition()
    {
        lock (_sync)
        {
            IsAcquiring = true;
            StopLoopLocked();
            _acqCts = new CancellationTokenSource();

            if (TriggerMode == 0)
            {
                var ct = _acqCts.Token;
                _loopTask = Task.Run(() => RunFreeRunAsync(ct), ct);
                _log.Info("GVSP", $"Acquisition started (FreeRun, {Width}x{Height} {PixelFormat}, {FrameRate:F2} fps, mode={AcquisitionMode}, dest={DestIp}:{DestPort})", _cameraId);
            }
            else
            {
                _log.Info("GVSP", $"Acquisition started (Triggered, src={(TriggerSource == 1 ? "Line0" : "Software")}, {Width}x{Height} {PixelFormat}, dest={DestIp}:{DestPort})", _cameraId);
            }
        }
    }

    public void StopAcquisition()
    {
        lock (_sync)
        {
            IsAcquiring = false;
            StopLoopLocked();
            _log.Info("GVSP", "Acquisition stopped", _cameraId);
        }
    }

    public bool FireSoftwareTrigger()
    {
        bool shouldSend;
        CancellationToken ct;
        lock (_sync)
        {
            shouldSend = IsAcquiring;
            ct = _acqCts?.Token ?? CancellationToken.None;
        }
        if (!shouldSend)
        {
            _log.Warn("GVSP", "TriggerSoftware ignored (not acquiring)", _cameraId);
            return false;
        }
        Task.Run(() => SendOneFrame("soft-trigger", ct), ct);
        return true;
    }

    public bool FireHardwareTrigger()
    {
        bool shouldSend;
        CancellationToken ct;
        lock (_sync)
        {
            shouldSend = IsAcquiring;
            ct = _acqCts?.Token ?? CancellationToken.None;
        }
        if (!shouldSend)
        {
            _log.Warn("GVSP", "CLI hardware trigger ignored (camera not acquiring)", _cameraId);
            return false;
        }
        return SendOneFrame("cli-hw-trigger", ct);
    }

    public void SendTestPacket(uint scpsPacketSize)
    {
        IPEndPoint dest;
        lock (_sync)
        {
            if (DestIp is null || DestPort <= 0) return;
            dest = new IPEndPoint(DestIp, DestPort);
        }
        var udpPayloadLen = Math.Clamp((int)scpsPacketSize - 28, 36, 8972);
        var buf = new byte[udpPayloadLen];
        try
        {
            lock (_txSync)
            {
                _udp.Send(buf, buf.Length, dest);
            }
            _log.Info("GVSP", $"TestPacket sent size={udpPayloadLen} dest={dest}", _cameraId);
        }
        catch (Exception ex)
        {
            _log.Warn("GVSP", $"TestPacket failed: {ex.Message}", _cameraId);
        }
    }

    public int ResendPackets(ushort blockId, uint firstPacketId, uint lastPacketId)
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
            if (blockId != _lastBlockId || _lastImageBytes is null || _lastMaxChunk <= 0) return 0;
            var image = _lastImageBytes;
            var maxChunk = _lastMaxChunk;
            var trailerPid = _lastTrailerPacketId;
            var pixelFormatCode = ProtocolConstants.PixelFormatCode(_lastPixelFormat);
            var end = Math.Min(Math.Min(lastPacketId, trailerPid), firstPacketId + 512);
            EnsureSendBuffer(Math.Max(44, 8 + maxChunk));

            for (uint pid = firstPacketId; pid <= end; pid++)
            {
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

    private async Task RunFreeRunAsync(CancellationToken ct)
    {
        // 等待 WRITEREG_ACK 先被上位机处理完再发出首帧 Leader
        try { await Task.Delay(15, ct); } catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            if (_faults.IsDisconnected())
            {
                try { await Task.Delay(100, ct); } catch (OperationCanceledException) { break; }
                continue;
            }

            var start = Stopwatch.GetTimestamp();
            SendOneFrame("freerun", ct);

            if (AcquisitionMode == ProtocolConstants.AcqModeSingleFrame)
            {
                lock (_sync) IsAcquiring = false;
                break;
            }

            var fps = Math.Clamp(FrameRate, 0.2, 120.0);
            var targetMs = 1000.0 / fps;
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var delayMs = Math.Max(1, (int)(targetMs - elapsedMs));
            try { await Task.Delay(delayMs, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private bool SendOneFrame(string reason, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return false;

        if (_faults.IsDisconnected())
        {
            _log.Warn("FAULT", $"Frame suppressed (disconnected, reason={reason})", _cameraId);
            return false;
        }

        if (_faults.ConsumeTimeout())
        {
            _log.Warn("FAULT", $"Injected timeout fault: dropped entire frame (reason={reason})", _cameraId);
            return false;
        }

        var injectedDelay = _faults.ConsumeDelayMs();
        if (injectedDelay > 0)
        {
            _log.Warn("FAULT", $"Injected delay fault: sleeping {injectedDelay}ms (reason={reason})", _cameraId);
            if (ct.CanBeCanceled)
            {
                if (ct.WaitHandle.WaitOne(injectedDelay)) return false;
            }
            else
            {
                Thread.Sleep(injectedDelay);
            }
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
            if (ct.IsCancellationRequested || !IsAcquiring) return false;
            if (DestIp is null || DestPort <= 0)
            {
                _log.Warn("GVSP", "Cannot send frame: destination not configured", _cameraId);
                return false;
            }
            dest = new IPEndPoint(DestIp, DestPort);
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
            frame = _source.GetNextFrame(w, h, fmt, blockId, frameNo, locked);
        }
        catch (Exception ex)
        {
            _log.Error("SOURCE", $"Failed to load frame: {ex.Message}", _cameraId);
            return false;
        }

        var image = frame.Bytes;
        var totalBytes = image.Length;
        var pixelFormatCode = ProtocolConstants.PixelFormatCode(fmt);
        var dropCount = _faults.ConsumeDropPackets();
        var ticks = (ulong)(_clock.Elapsed.TotalSeconds * 1_000_000_000.0);
        var maxChunk = Math.Clamp((int)pktSize - 36, 500, 8192);
        var paceTicks = Stopwatch.Frequency / 65_000; // ~15 us pacing

        try
        {
            uint packetId = 1;
            var droppedCount = 0;

            lock (_txSync)
            {
                if (ct.IsCancellationRequested) return false;
                EnsureSendBuffer(Math.Max(44, 8 + maxChunk));
                _intentionallyDropped.Clear();

                // 1. GVSP Data Leader (44 bytes)
                WriteLeader(_sendBuf, blockId, ticks, pixelFormatCode, w, h);
                _udp.Send(_sendBuf, 44, dest);

                // 2. GVSP Payload packets（零每包堆分配）
                var offset = 0;
                while (offset < totalBytes)
                {
                    var pStart = Stopwatch.GetTimestamp();
                    var chunk = Math.Min(maxChunk, totalBytes - offset);
                    WritePayloadHeader(_sendBuf, blockId, packetId);
                    Buffer.BlockCopy(image, offset, _sendBuf, 8, chunk);

                    // 若注入丢包故障，从第 2 个 Payload 包开始跳过 dropCount 个包
                    if (dropCount > 0 && packetId >= 2 && droppedCount < dropCount)
                    {
                        _intentionallyDropped.Add(packetId);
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
                        Thread.SpinWait(12);
                    }
                }

                // 3. GVSP Data Trailer (16 bytes)
                WriteTrailer(_sendBuf, blockId, packetId, h);
                _udp.Send(_sendBuf, 16, dest);

                _lastBlockId = blockId;
                _lastImageBytes = image;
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
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("GVSP", $"Send frame failed: {ex.Message}", _cameraId);
            return false;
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

    private void StopLoopLocked()
    {
        if (_acqCts is null) return;
        try
        {
            _acqCts.Cancel();
            _loopTask?.Wait(500);
        }
        catch { }
        finally
        {
            _acqCts.Dispose();
            _acqCts = null;
            _loopTask = null;
        }
    }

    public void Dispose()
    {
        StopAcquisition();
        _udp.Dispose();
    }
}
