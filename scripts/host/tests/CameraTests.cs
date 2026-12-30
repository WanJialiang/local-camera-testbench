using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Net;
using VirtualCameraHost;

[TestClass]
public class CameraTests
{
    [TestMethod]
    public void InvalidImagesDoNotReplacePatternOrConsumeNext()
    {
        using var log = new JsonLogger(null);
        var provider = new ImageSourceProvider("probe", log);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "invalid image");
            Assert.ThrowsException<ArgumentException>(() => provider.Configure(
                new ImageSourceConfig { Type = "file", Path = path, ResizeMode = "fit" }, false));
            Assert.ThrowsException<ArgumentException>(() => provider.Configure(
                new ImageSourceConfig { Type = "next", Next = path }, false));
            Assert.IsTrue(provider.GetNextFrame(64, 64, "Mono8", 1, 1, false).IsPattern);
        }
        finally { File.Delete(path); }
    }

    [TestMethod, TestCategory("Performance")]
    public void LargeRgbFramesEvictOldestAndPreservePixels()
    {
        using var log = new JsonLogger(null);
        var provider = new ImageSourceProvider("cache", log);
        var paths = Enumerable.Range(0, 3).Select(_ => Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.bmp")).ToList();
        try
        {
            using var image = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgb24>(64, 64,
                new SixLabors.ImageSharp.PixelFormats.Rgb24(255, 0, 0));
            foreach (var path in paths)
            {
                using var stream = File.Create(path);
                image.Save(stream, new SixLabors.ImageSharp.Formats.Bmp.BmpEncoder());
            }
            provider.Configure(new ImageSourceConfig { Type = "files", Paths = paths }, false);
            byte[] Next() => provider.GetNextFrame(4096, 4096, "RGB8Packed", 1, 1, false).Bytes;
            var first = Next();
            CollectionAssert.AreEqual(new byte[] { 255, 0, 0 }, first[..3]);
            Next();
            Next();
            Assert.AreNotSame(first, Next());
            Assert.AreEqual((byte)76, provider.GetNextFrame(64, 64, "Mono8", 1, 1, false).Bytes[0]);
        }
        finally
        {
            foreach (var path in paths) File.Delete(path);
        }
    }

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
        Assert.AreEqual((ushort)0, await Write(0x0A00, 2, 0x0001003C, 1));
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
    [TestMethod, TestCategory("Phase1")]
    public async Task SourceChangeAndLockedConfigurationStayConsistent()
    {
        using var log = new JsonLogger(null);
        using var cam = new GvcpCameraInstance(new CameraConfig(), IPAddress.Loopback,
            IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, 0, log);
        var source = new ImageSourceConfig { Type = "pattern" };
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(() =>
        {
            if (i % 2 == 0) cam.ApplySource(source);
            else cam.UpdateConfig(new ConfigUpdateRequest { Width = 800, Height = 600 });
        })));
        Assert.AreEqual(800, cam.GetStatus().Width);
        Assert.AreEqual(600, cam.GetStatus().Height);
    }
    [TestMethod, TestCategory("Phase1"), TestCategory("Integration")]
    public async Task LoadAndStartRacePreservesFirstFrameGeometry()
    {
        using var log = new JsonLogger(null);
        using var reservation = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Dispose();
        using var receiver = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var client = new System.Net.Sockets.UdpClient();
        client.Connect(IPAddress.Loopback, port);
        using var cam = new GvcpCameraInstance(new CameraConfig(), IPAddress.Loopback,
            IPAddress.Parse("255.0.0.0"), [2, 0, 0, 0, 0, 1], false, port, log);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bmp");
        using (var image = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgb24>(320, 240))
        using (var stream = File.Create(path)) image.Save(stream, new SixLabors.ImageSharp.Formats.Bmp.BmpEncoder());
        async Task Write(params uint[] words)
        {
            var bytes = new byte[8 + words.Length * 4];
            bytes[0] = 0x42; bytes[1] = 1; bytes[3] = 0x82; bytes[5] = (byte)(words.Length * 4); bytes[7] = 1;
            for (var i = 0; i < words.Length; i++)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + i * 4), words[i]);
            await client.SendAsync(bytes);
            var ack = await client.ReceiveAsync(limit.Token);
            Assert.AreEqual((ushort)0, System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(ack.Buffer));
        }
        try
        {
            await Write(0x0A00, 2, 0x0D18, 0x7F000001, 0x0D00, (uint)((IPEndPoint)receiver.Client.LocalEndPoint!).Port);
            await Task.WhenAll(Task.Run(() => cam.ApplySource(new ImageSourceConfig { Type = "file", Path = path })),
                Write(0x0001001C, 1));
            var packet = await receiver.ReceiveAsync(limit.Token);
            Assert.AreEqual((byte)1, packet.Buffer[4]);
            var status = cam.GetStatus();
            Assert.AreEqual((uint)status.Width, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(packet.Buffer.AsSpan(24)));
            Assert.AreEqual((uint)status.Height, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(packet.Buffer.AsSpan(28)));
            await Write(0x00010020, 1);
        }
        finally { File.Delete(path); }
    }
}
