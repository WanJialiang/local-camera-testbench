using Microsoft.VisualStudio.TestTools.UnitTesting;
using VirtualCameraHost;

[TestClass]
public class ImageSourceTests
{
    [TestMethod, TestCategory("Phase1")]
    public void InvalidSourceLeavesPatternUnchanged()
    {
        using var log = new JsonLogger(null);
        var source = new ImageSourceProvider("test", log);
        Assert.ThrowsException<FileNotFoundException>(() => source.Configure(
            new ImageSourceConfig { Type = "file", Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png") }, true));
        Assert.AreEqual("pattern", source.SourceType);
        Assert.AreEqual(640 * 480, source.GetNextFrame(640, 480, "Mono8", 1, 1, false).Bytes.Length);
    }
    [TestMethod, TestCategory("Phase1")]
    public void InvalidMainSourceDoesNotQueueNext()
    {
        using var log = new JsonLogger(null);
        var source = new ImageSourceProvider("test", log);
        var next = Path.GetTempFileName();
        try
        {
            Assert.ThrowsException<FileNotFoundException>(() => source.Configure(
                new ImageSourceConfig { Type = "file", Next = next, Path = next + ".missing" }, true));
            Assert.AreEqual("pattern#1", source.GetNextFrame(640, 480, "Mono8", 1, 1, false).SourceLabel);
        }
        finally { File.Delete(next); }
    }
    [TestMethod, TestCategory("Phase5"), TestCategory("Performance")]
    public void PatternWorkBufferReusesStorageAndPreservesPixels()
    {
        using var log = new JsonLogger(null);
        var source = new ImageSourceProvider("test", log);
        var initial = source.GetNextFrame(1920, 1080, "RGB8Packed", 1, 1, false);
        var expected = source.GetNextFrame(1920, 1080, "RGB8Packed", 2, 2, false);
        var reused = source.GetNextFrame(1920, 1080, "RGB8Packed", 2, 2, false, initial.Bytes);
        Assert.AreSame(initial.Bytes, reused.Bytes);
        CollectionAssert.AreEqual(expected.Bytes, reused.Bytes);
        var resized = source.GetNextFrame(640, 480, "Mono8", 3, 3, false, reused.Bytes);
        Assert.AreEqual(640 * 480, resized.Bytes.Length);
    }
}
