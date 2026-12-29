using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Net;
using System.Net.Sockets;
using VirtualCameraHost;

[TestClass]
public class AcquisitionTests
{
    private static async Task WaitIdle(GvspStreamer streamer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (streamer.IsAcquiring) await Task.Delay(5, timeout.Token);
    }

    [TestMethod, TestCategory("Phase2")]
    public async Task DelayCancellationAndSessionIsolation()
    {
        using var logger = new JsonLogger(null);
        var faults = new FaultController();
        using var rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("test", IPAddress.Loopback,
            new ImageSourceProvider("test", logger), faults, logger)
        {
            TriggerMode = 1, TriggerSource = 1, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)rx.Client.LocalEndPoint!).Port, Width = 64, Height = 64
        };
        streamer.StartAcquisition();
        long oldId = streamer.SessionId;
        streamer.StartAcquisition();
        Assert.AreEqual(oldId, streamer.SessionId);
        Assert.IsFalse(streamer.FireSoftwareTrigger());
        faults.Apply(new FaultRequest { Fault = "delay", Ms = 5000, Count = 1 });
        var pending = streamer.FireHardwareTriggerAsync(oldId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (faults.GetSnapshot().DelayRemaining != 0) await Task.Delay(5, timeout.Token);
        streamer.StopAcquisition();
        Assert.IsFalse(await pending.WaitAsync(TimeSpan.FromSeconds(1)));
        await WaitIdle(streamer);
        streamer.StartAcquisition();
        Assert.AreNotEqual(oldId, streamer.SessionId);
        Assert.IsFalse(await streamer.FireHardwareTriggerAsync(oldId));
        Assert.IsTrue(await streamer.FireHardwareTriggerAsync(streamer.SessionId));
        streamer.StopAcquisition();
        await WaitIdle(streamer);
    }

    [TestMethod, TestCategory("Phase2")]
    public async Task RepeatedStartStopDoesNotLeaveWorker()
    {
        using var logger = new JsonLogger(null);
        using var streamer = new GvspStreamer("test", IPAddress.Loopback,
            new ImageSourceProvider("test", logger), new FaultController(), logger)
        { TriggerMode = 1 };
        for (int i = 0; i < 100; i++)
        {
            streamer.StartAcquisition();
            streamer.StopAcquisition();
            await WaitIdle(streamer);
        }
        Assert.AreEqual("Idle", streamer.AcquisitionState);
    }
    [TestMethod, TestCategory("Phase2"), TestCategory("Integration")]
    public async Task SequentialTriggerFramesAndQueueCapacity()
    {
        using var logger = new JsonLogger(null);
        var faults = new FaultController();
        using var rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("test", IPAddress.Loopback,
            new ImageSourceProvider("test", logger), faults, logger)
        {
            Width = 64, Height = 64, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)rx.Client.LocalEndPoint!).Port, TriggerMode = 1, TriggerSource = 1
        };
        streamer.StartAcquisition();
        var id = streamer.SessionId;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        for (int i = 0; i < 60; i++)
        {
            Assert.IsTrue(await streamer.FireHardwareTriggerAsync(id));
            int bytes = 0;
            ushort block = 0;
            while (true)
            {
                var packet = (await rx.ReceiveAsync(timeout.Token)).Buffer;
                var packetBlock = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
                if (packet[4] == 1) block = packetBlock;
                Assert.AreEqual(block, packetBlock);
                if (packet[4] == 3) bytes += packet.Length - 8;
                if (packet[4] == 2) break;
            }
            Assert.AreEqual(4096, bytes);
            if (i < 59) await Task.Delay(200, timeout.Token);
        }
        Assert.AreEqual(60L, streamer.FramesSent);
        faults.Apply(new FaultRequest { Fault = "delay", Count = 1, Ms = 5000 });
        var active = streamer.FireHardwareTriggerAsync(id);
        while (faults.GetSnapshot().DelayRemaining != 0) await Task.Delay(5, timeout.Token);
        var queued = streamer.FireHardwareTriggerAsync(id);
        Assert.IsFalse(await streamer.FireHardwareTriggerAsync(id));
        streamer.StopAcquisition(true);
        Assert.IsFalse(await active);
        Assert.IsFalse(await queued);
        await WaitIdle(streamer);
    }
    [TestMethod, TestCategory("Phase2"), TestCategory("Integration")]
    public async Task SoftwareTriggerSequenceAndIndependentCameras()
    {
        using var logger = new JsonLogger(null);
        var f1 = new FaultController();
        using var rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)rx.Client.LocalEndPoint!).Port;
        using var a = new GvspStreamer("a", IPAddress.Loopback, new ImageSourceProvider("a", logger), f1, logger)
            { Width = 64, Height = 64, DestIp = IPAddress.Loopback, DestPort = port, TriggerMode = 1 };
        using var b = new GvspStreamer("b", IPAddress.Loopback, new ImageSourceProvider("b", logger), new FaultController(), logger)
            { Width = 64, Height = 64, DestIp = IPAddress.Loopback, DestPort = port, TriggerMode = 1, TriggerSource = 1 };
        a.StartAcquisition(); b.StartAcquisition();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        for (int i = 1; i <= 1000; i++)
        {
            Assert.IsTrue(a.FireSoftwareTrigger());
            while (a.FramesSent < i) await Task.Delay(1, limit.Token);
        }
        f1.Apply(new FaultRequest { Fault = "delay", Ms = 5000, Count = 1 });
        Assert.IsTrue(a.FireSoftwareTrigger());
        Assert.IsTrue(await b.FireHardwareTriggerAsync(b.SessionId).WaitAsync(TimeSpan.FromSeconds(1)));
        a.StopAcquisition(true); b.StopAcquisition();
        await WaitIdle(a); await WaitIdle(b);
        Assert.AreEqual(1000L, a.FramesSent);
    }
}
