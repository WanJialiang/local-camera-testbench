using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Net;
using VirtualCameraHost;

[TestClass]
public class CameraTests
{
    [TestMethod, TestCategory("Phase1")]
    public void DefaultsAndAlignment()
    {
        var cfg = new CameraConfig();
        ProtocolConstants.ValidateCameraConfig(cfg);
        Assert.AreEqual(640, cfg.Width);
        Assert.AreEqual(640, ProtocolConstants.AlignWidth(643));
        Assert.AreEqual(480, ProtocolConstants.AlignHeight(481));
        Assert.AreEqual(3, ProtocolConstants.BytesPerPixel("RGB8Packed"));
    }

    [TestMethod, TestCategory("Phase1")]
    public void InvalidMixedConfigurationDoesNotChangeWidth()
    {
        using var log = new JsonLogger(null);
        using var cam = new GvcpCameraInstance(new CameraConfig(), IPAddress.Loopback,
            IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, 0, log);
        Assert.ThrowsException<ArgumentException>(() => cam.UpdateConfig(new ConfigUpdateRequest
        {
            Width = 800, PixelFormat = "invalid"
        }));
        Assert.AreEqual(640, cam.GetStatus().Width);
    }

    [TestMethod, TestCategory("Phase1")]
    public void TimeoutFaultConsumesExactlyRequestedCount()
    {
        var faults = new FaultController();
        faults.Apply(new FaultRequest { Fault = "timeout", Count = 2 });
        Assert.IsTrue(faults.ConsumeTimeout());
        Assert.IsTrue(faults.ConsumeTimeout());
        Assert.IsFalse(faults.ConsumeTimeout());
    }
    [TestMethod, TestCategory("Phase1"), TestCategory("Integration")]
    public async Task LockedRegisterBatchDoesNotChangePayload()
    {
        using var log = new JsonLogger(null);
        using var socket = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        socket.Dispose();
        using var cam = new GvcpCameraInstance(new CameraConfig(), IPAddress.Loopback,
            IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, port, log);
        using var client = new System.Net.Sockets.UdpClient();
        client.Connect(IPAddress.Loopback, port);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        async Task<ushort> Write(params uint[] words)
        {
            var bytes = new byte[8 + words.Length * 4];
            bytes[0] = 0x42;
            bytes[1] = 1;
            bytes[3] = 0x82;
            bytes[5] = (byte)(words.Length * 4);
            bytes[7] = 1;
            for (int j = 0; j < words.Length; j++)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + j * 4), words[j]);
            await client.SendAsync(bytes);
            var response = await client.ReceiveAsync(cts.Token);
            return System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(response.Buffer);
        }
        Assert.AreEqual((ushort)0, await Write(0x0001003C, 1));
        Assert.AreNotEqual((ushort)0, await Write(0x00010030, 55, 0x00010000, 800));
        Assert.AreEqual(640, cam.GetStatus().Width);
        Assert.AreEqual(10000d, cam.GetStatus().ExposureUs);
        Assert.ThrowsException<InvalidOperationException>(() => cam.UpdateConfig(new ConfigUpdateRequest { Height = 600 }));
    }
    [TestMethod, TestCategory("Phase1"), TestCategory("Integration")]
    public void InvalidSourceConstructionReleasesBoundSocket()
    {
        using var log = new JsonLogger(null);
        using var socket = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        socket.Dispose();
        var cfg = new CameraConfig { Source = new ImageSourceConfig { Type = "file", Path = Guid.NewGuid() + ".png" } };
        Assert.ThrowsException<FileNotFoundException>(() =>
            new GvcpCameraInstance(cfg, IPAddress.Loopback, IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, port, log));
        using var rebound = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, port));
    }
}
