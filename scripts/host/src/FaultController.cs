using System.Diagnostics;

namespace VirtualCameraHost;

public sealed class FaultController
{
    private readonly object _sync = new();
    private int _timeoutRemaining;
    private bool _disconnected;
    private long? _disconnectUntilTick;
    private int _dropPacketCount;
    private int _delayMs;
    private int _delayRemaining;

    public void Apply(FaultRequest req)
    {
        var fault = (req.Fault ?? "clear").Trim().ToLowerInvariant();
        lock (_sync)
        {
            switch (fault)
            {
                case "clear":
                case "recover":
                case "none":
                    _timeoutRemaining = 0;
                    _disconnected = false;
                    _disconnectUntilTick = null;
                    _dropPacketCount = 0;
                    _delayMs = 0;
                    _delayRemaining = 0;
                    break;

                case "timeout":
                    _timeoutRemaining = req.Count == 0 ? 1 : req.Count;
                    break;

                case "disconnect":
                    _disconnected = true;
                    _disconnectUntilTick = req.Ms > 0
                        ? Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * (req.Ms / 1000.0))
                        : null;
                    break;

                case "drop-packet":
                case "droppacket":
                    _dropPacketCount = req.Count <= 0 ? 1 : req.Count;
                    break;

                case "delay":
                    _delayMs = Math.Max(0, req.Ms);
                    _delayRemaining = req.Count == 0 ? -1 : req.Count;
                    break;

                default:
                    throw new ArgumentException($"Unsupported fault: {req.Fault}. Allowed: timeout, disconnect, drop-packet, delay, clear.");
            }
        }
    }

    public void Clear() => Apply(new FaultRequest { Fault = "clear" });

    public bool IsDisconnected()
    {
        lock (_sync)
        {
            if (!_disconnected) return false;
            if (_disconnectUntilTick.HasValue && Stopwatch.GetTimestamp() >= _disconnectUntilTick.Value)
            {
                _disconnected = false;
                _disconnectUntilTick = null;
                return false;
            }
            return true;
        }
    }

    public bool ConsumeTimeout()
    {
        lock (_sync)
        {
            if (_timeoutRemaining == 0) return false;
            if (_timeoutRemaining > 0) _timeoutRemaining--;
            return true;
        }
    }

    public int ConsumeDelayMs()
    {
        lock (_sync)
        {
            if (_delayMs <= 0 || _delayRemaining == 0) return 0;
            if (_delayRemaining > 0) _delayRemaining--;
            return _delayMs;
        }
    }

    public int ConsumeDropPackets()
    {
        lock (_sync)
        {
            if (_dropPacketCount <= 0) return 0;
            var n = _dropPacketCount;
            _dropPacketCount = 0;
            return n;
        }
    }

    public FaultSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return new FaultSnapshot
            {
                TimeoutRemaining = _timeoutRemaining,
                Disconnected = _disconnected && (!_disconnectUntilTick.HasValue || Stopwatch.GetTimestamp() < _disconnectUntilTick.Value),
                DropPacketCount = _dropPacketCount,
                DelayMs = _delayMs,
                DelayRemaining = _delayRemaining
            };
        }
    }
}
