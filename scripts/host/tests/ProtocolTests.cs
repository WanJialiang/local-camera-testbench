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
}
