using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using VirtualCameraHost;

[TestClass]
public class ProtocolTests
{
    private static async Task<ushort> Command(UdpClient client, byte cmd, params uint[] words)
    {
        var bytes = new byte[8 + words.Length * 4];
        bytes[0] = 0x42; bytes[1] = 1; bytes[3] = cmd; bytes[5] = (byte)(words.Length * 4); bytes[7] = 1;
        for (int i = 0; i < words.Length; i++)
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + i * 4), words[i]);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await client.SendAsync(bytes);
        var ack = await client.ReceiveAsync(cts.Token);
        return BinaryPrimitives.ReadUInt16BigEndian(ack.Buffer);
    }

    [TestMethod, TestCategory("Integration")]
    public async Task BatchWritesRespectProjectedStateAndRepeatedRequestIds()
    {
        using var logger = new JsonLogger(null);
        using var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Dispose();
        using var cam = new GvcpCameraInstance(new CameraConfig(), IPAddress.Loopback,
            IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, port, logger);
        using var client = new UdpClient();
        client.Connect(IPAddress.Loopback, port);
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0xA00, 2));
        Assert.AreEqual((ushort)0x8006, await Command(client, 0x82, 0x1001C, 1, 0x10000, 800));
        Assert.AreEqual((ushort)0x8006, await Command(client, 0x82, 0x1003C, 1, 0x10000, 800));
        Assert.AreEqual((ushort)0x8002, await Command(client, 0x82, 0x10000, uint.MaxValue));
        Assert.AreEqual((ushort)0x8002, await Command(client, 0x82, 0x10038, 0));
        Assert.AreEqual(640, cam.GetStatus().Width);
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0x10000, 800, 0x1001C, 1));
        Assert.AreEqual((ushort)0x8007, await Command(client, 0x82, 0x10020, 1, 0x1001C, 1));
        Assert.AreEqual(800, cam.GetStatus().Width);
    }

    [TestMethod, TestCategory("Integration")]
    public async Task ReusedSoftwareRequestIdStillAcquiresTwoFrames()
    {
        using var logger = new JsonLogger(null);
        using var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Dispose();
        using var cam = new GvcpCameraInstance(new CameraConfig(), IPAddress.Loopback,
            IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, port, logger);
        using var client = new UdpClient();
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        client.Connect(IPAddress.Loopback, port);
        uint target = (uint)((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0xA00, 2, 0xD18, 0x7F000001,
            0xD00, target, 0x10024, 1, 0x10028, 0, 0x1001C, 1));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        for (int i = 1; i <= 2; i++)
        {
            Assert.AreEqual((ushort)0, await Command(client, 0x82, 0x1002C, 1));
            while (cam.GetStatus().FramesSent < i) await Task.Delay(5, limit.Token);
        }
        Assert.AreEqual(2L, cam.GetStatus().FramesAcquired);
        Assert.AreEqual(0L, cam.GetStatus().RejectedSoftwareRequests);
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0x10020, 1));
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0x1002C, 1));
        Assert.AreEqual(1L, cam.GetStatus().RejectedSoftwareRequests);
    }

    [TestMethod, TestCategory("Integration")]
    public async Task StopInterruptsLongBatchInterval()
    {
        using var logger = new JsonLogger(null);
        using var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Dispose();
        using var cam = new GvcpCameraInstance(new CameraConfig(), IPAddress.Loopback,
            IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, port, logger);
        using var client = new UdpClient();
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        client.Connect(IPAddress.Loopback, port);
        uint target = (uint)((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0xA00, 2, 0xD18, 0x7F000001,
            0xD00, target, 0x10024, 1, 0x10028, 1, 0x1001C, 1));
        var batch = cam.TriggerAsync(2, 60000);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (cam.GetStatus().FramesSent == 0) await Task.Delay(5, limit.Token);
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0x10020, 1));
        Assert.AreEqual(1, await batch.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [TestMethod, TestCategory("Phase3"), TestCategory("Integration")]
    public async Task ControlOwnershipAndHeartbeatRelease()
    {
        using var logger = new JsonLogger(null);
        using var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Dispose();
        using var cam = new GvcpCameraInstance(new CameraConfig(), IPAddress.Loopback,
            IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, port, logger);
        using var a = new UdpClient(); using var b = new UdpClient();
        a.Connect(IPAddress.Loopback, port); b.Connect(IPAddress.Loopback, port);
        Assert.AreEqual((ushort)0, await Command(a, 0x82, 0x0A00, 2, 0x0938, 500));
        Assert.AreEqual((ushort)0x8006, await Command(b, 0x82, 0x00010000, 800));
        Assert.AreEqual((ushort)0x8006, await Command(b, 0x82, 0x0A00, 0));
        Assert.AreEqual((ushort)0, await Command(b, 0x80, 0x00010000));
        Assert.AreEqual(640, cam.GetStatus().Width);
        await Task.Delay(600);
        cam.CheckHeartbeatTimeout();
        Assert.IsNull(cam.GetStatus().ControllerIp);
        Assert.AreEqual((ushort)0, await Command(b, 0x82, 0x0A00, 1));
        Assert.AreEqual((ushort)0x8006, await Command(a, 0x80, 0x00010000));
        Assert.AreEqual((ushort)0, await Command(a, 0x80, 0x0A00));
        Assert.AreEqual((ushort)0x8002, await Command(b, 0x84, 0x0200, 540));
        Assert.AreEqual((ushort)0, await Command(b, 0x84, 0x0200, 536));
    }

    [TestMethod, TestCategory("Phase3")]
    public async Task MultiFrameConsumesTimeoutWithoutSendingExtraFrame()
    {
        using var logger = new JsonLogger(null);
        var faults = new FaultController();
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("frame", IPAddress.Loopback,
            new ImageSourceProvider("frame", logger), faults, logger)
        {
            Width = 64, Height = 64, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port, TriggerMode = 1,
            TriggerSource = 1, AcquisitionMode = ProtocolConstants.AcqModeMultiFrame, AcquisitionFrameCount = 10
        };
        faults.Apply(new FaultRequest { Fault = "timeout", Count = 1 });
        streamer.StartAcquisition();
        var id = streamer.SessionId;
        for (int i = 0; i < 10; i++) Assert.AreEqual(i != 0, await streamer.FireHardwareTriggerAsync(id));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (streamer.IsAcquiring) await Task.Delay(5, timeout.Token);
        Assert.AreEqual(10L, streamer.FramesAcquired);
        Assert.AreEqual(9L, streamer.FramesSent);
        Assert.IsFalse(await streamer.FireHardwareTriggerAsync(id));
    }
    [TestMethod, TestCategory("Phase3"), TestCategory("Integration")]
    public async Task ResendMatchesCompletedFrame()
    {
        using var logger = new JsonLogger(null);
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("resend", IPAddress.Loopback,
            new ImageSourceProvider("resend", logger), new FaultController(), logger)
        {
            Width = 64, Height = 64, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port,
            TriggerMode = 1, TriggerSource = 1, PacketDelay = 0
        };
        streamer.StartAcquisition();
        Assert.IsTrue(await streamer.FireHardwareTriggerAsync(streamer.SessionId));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var packets = new List<byte[]>();
        do { packets.Add((await receiver.ReceiveAsync(timeout.Token)).Buffer); }
        while (packets[^1][4] != 2);
        var id = BinaryPrimitives.ReadUInt16BigEndian(packets[0].AsSpan(2));
        streamer.QueueResend(id, 0, (uint)packets.Count - 1);
        foreach (var original in packets)
            CollectionAssert.AreEqual(original, (await receiver.ReceiveAsync(timeout.Token)).Buffer);
        streamer.StopAcquisition();
    }
    [TestMethod, TestCategory("Integration")]
    public async Task DelayedResendPreservesPreviousPatternAndFaults()
    {
        using var logger = new JsonLogger(null);
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var faults = new FaultController();
        using var streamer = new GvspStreamer("history", IPAddress.Loopback,
            new ImageSourceProvider("history", logger), faults, logger)
        {
            Width = 64, Height = 64, DestIp = IPAddress.Loopback, PacketDelay = 0,
            DestPort = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port,
            TriggerMode = 1, TriggerSource = 1, ResendFrameCount = 2, FrameLogInterval = 3
        };
        streamer.StartAcquisition();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        List<byte[]> previous = [];
        for (int i = 1; i <= 6; i++)
        {
            if (i == 2) faults.Apply(new FaultRequest { Fault = "drop-packet", Count = 1 });
            Assert.IsTrue(await streamer.FireHardwareTriggerAsync(streamer.SessionId));
            var packets = new List<byte[]>();
            do { packets.Add((await receiver.ReceiveAsync(limit.Token)).Buffer); }
            while (packets[^1][4] != 2);
            Assert.AreEqual(i == 2 ? 4 : 5, packets.Count);
            if (i > 1)
            {
                streamer.QueueResend((ushort)(i - 1), 0, 4);
                foreach (var original in previous)
                    CollectionAssert.AreEqual(original, (await receiver.ReceiveAsync(limit.Token)).Buffer);
            }
            previous = packets;
        }
        Assert.AreEqual(6L, streamer.FramesSent);
        Assert.AreEqual(4, logger.Tail(100).Count(entry => entry.Message.StartsWith("Sent frame ")));
    }

    [TestMethod, TestCategory("Phase5"), TestCategory("Integration")]
    public async Task DoubleBufferKeepsLastPacketSnapshotAcrossFrames()
    {
        using var logger = new JsonLogger(null);
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("resend", IPAddress.Loopback,
            new ImageSourceProvider("resend", logger), new FaultController(), logger)
        {
            Width = 64, Height = 64, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port,
            TriggerMode = 1, TriggerSource = 1
        };
        streamer.StartAcquisition();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        for (int i = 0; i < 5; i++)
        {
            Assert.IsTrue(await streamer.FireHardwareTriggerAsync(streamer.SessionId));
            var original = new List<byte[]>();
            do { original.Add((await receiver.ReceiveAsync(timeout.Token)).Buffer); }
            while (original[^1][4] != 2);
            var id = BinaryPrimitives.ReadUInt16BigEndian(original[0].AsSpan(2));
            streamer.QueueResend(id, 0, (uint)original.Count - 1);
            foreach (var packet in original)
                CollectionAssert.AreEqual(packet, (await receiver.ReceiveAsync(timeout.Token)).Buffer);
        }
    }
    [TestMethod, TestCategory("Phase3")]
    public async Task SingleFrameReservesExactlyOneTrigger()
    {
        using var logger = new JsonLogger(null);
        var faults = new FaultController();
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("single", IPAddress.Loopback,
            new ImageSourceProvider("single", logger), faults, logger)
        {
            Width = 64, Height = 64, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port, TriggerMode = 1,
            TriggerSource = 1, AcquisitionMode = ProtocolConstants.AcqModeSingleFrame
        };
        faults.Apply(new FaultRequest { Fault = "delay", Count = 1, Ms = 100 });
        streamer.StartAcquisition();
        var session = streamer.SessionId;
        var first = streamer.FireHardwareTriggerAsync(session);
        Assert.IsFalse(await streamer.FireHardwareTriggerAsync(session));
        Assert.IsTrue(await first);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (streamer.IsAcquiring) await Task.Delay(5, limit.Token);
        Assert.AreEqual(1L, streamer.FramesAcquired);
        Assert.AreEqual(1L, streamer.FramesSent);
    }

    [TestMethod, TestCategory("Phase3"), TestCategory("Integration")]
    public async Task MultiFrameFreeRunStopsAtConfiguredCount()
    {
        using var logger = new JsonLogger(null);
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("multi", IPAddress.Loopback,
            new ImageSourceProvider("multi", logger), new FaultController(), logger)
        {
            Width = 64, Height = 64, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port, FrameRate = 120,
            AcquisitionMode = ProtocolConstants.AcqModeMultiFrame, AcquisitionFrameCount = 10
        };
        streamer.StartAcquisition();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        int trailers = 0;
        while (trailers < 10)
        {
            var packet = (await receiver.ReceiveAsync(limit.Token)).Buffer;
            if (packet[4] == 2) trailers++;
        }
        while (streamer.IsAcquiring) await Task.Delay(5, limit.Token);
        Assert.AreEqual(10L, streamer.FramesSent);
    }

    [TestMethod, TestCategory("Phase3"), TestCategory("Integration")]
    public async Task PacketDelayChangesTransmissionDuration()
    {
        using var logger = new JsonLogger(null);
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("delay", IPAddress.Loopback,
            new ImageSourceProvider("delay", logger), new FaultController(), logger)
        {
            Width = 640, Height = 480, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port,
            TriggerMode = 1, TriggerSource = 1, PacketDelay = 0
        };
        streamer.StartAcquisition();
        var session = streamer.SessionId;
        Assert.IsTrue(await streamer.FireHardwareTriggerAsync(session));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        async Task<double> Measure(uint ticks)
        {
            streamer.PacketDelay = ticks;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.IsTrue(await streamer.FireHardwareTriggerAsync(session).WaitAsync(limit.Token));
            return clock.Elapsed.TotalMilliseconds;
        }
        var fast = await Measure(0);
        var slow = await Measure(300000);
        Assert.IsTrue(slow > fast + 25, $"fast={fast:F1}ms slow={slow:F1}ms");
    }
    [TestMethod, TestCategory("Phase3"), TestCategory("Integration")]
    public async Task NewStreamDestinationPreservesBlockSequence()
    {
        using var logger = new JsonLogger(null);
        using var first = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var second = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var streamer = new GvspStreamer("stream-switch", IPAddress.Loopback,
            new ImageSourceProvider("stream-switch", logger), new FaultController(), logger)
        {
            Width = 64, Height = 64, DestIp = IPAddress.Loopback,
            DestPort = ((IPEndPoint)first.Client.LocalEndPoint!).Port, TriggerMode = 1, TriggerSource = 1
        };
        async Task<ushort> ReceiveBlock(UdpClient receiver)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            ushort block = 0;
            while (true)
            {
                var packet = (await receiver.ReceiveAsync(timeout.Token)).Buffer;
                if (packet[4] == 1) block = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
                if (packet[4] == 2) return block;
            }
        }
        streamer.StartAcquisition();
        Assert.IsTrue(await streamer.FireHardwareTriggerAsync(streamer.SessionId));
        Assert.AreEqual((ushort)1, await ReceiveBlock(first));
        Assert.IsTrue(await streamer.FireHardwareTriggerAsync(streamer.SessionId));
        Assert.AreEqual((ushort)2, await ReceiveBlock(first));
        streamer.StopAcquisition();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (streamer.IsAcquiring) await Task.Delay(5, limit.Token);
        streamer.DestPort = ((IPEndPoint)second.Client.LocalEndPoint!).Port;
        streamer.StartAcquisition();
        Assert.IsTrue(await streamer.FireHardwareTriggerAsync(streamer.SessionId));
        Assert.AreEqual((ushort)3, await ReceiveBlock(second));
    }
    [TestMethod, TestCategory("Phase3")]
    public async Task RgbSingleFrameDefaultDelayPreservesExplicitSdkSetting()
    {
        using var logger = new JsonLogger(null);
        using var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Dispose();
        using var cam = new GvcpCameraInstance(new CameraConfig { PixelFormat = "RGB8Packed" },
            IPAddress.Loopback, IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, port, logger);
        using var client = new UdpClient();
        client.Connect(IPAddress.Loopback, port);
        Assert.AreEqual(15000u, cam.GetStatus().PacketDelay);
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0x0A00, 2, 0x00010018, 0));
        Assert.AreEqual(100000u, cam.GetStatus().PacketDelay);
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0x00010018, 2));
        Assert.AreEqual(15000u, cam.GetStatus().PacketDelay);
        Assert.AreEqual((ushort)0, await Command(client, 0x82, 0x0D08, 45000, 0x00010018, 0));
        Assert.AreEqual(45000u, cam.GetStatus().PacketDelay);
    }
}
