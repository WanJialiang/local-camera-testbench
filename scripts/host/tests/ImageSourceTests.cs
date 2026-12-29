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
}
