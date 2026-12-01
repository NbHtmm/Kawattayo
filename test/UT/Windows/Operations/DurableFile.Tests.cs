using Xunit;

namespace ShareFileWatch;

public sealed class DurableFileTests
{
    [Fact]
    public void FailedWriteLeavesOriginalAndSuccessfulReplaceKeepsBackup()
    {
        var directory = Directory.CreateTempSubdirectory("kw-durable-");
        var path = Path.Combine(directory.FullName, "file");
        try
        {
            File.WriteAllBytes(path, [12]);
            Assert.Throws<IOException>(() => DurableFile.Publish(path, DurableFile.WriteMode.Overwrite, output =>
            {
                output.WriteByte(34);
                throw new IOException("could not finish");
            }));
            Assert.Equal(new byte[] { 12 }, File.ReadAllBytes(path));
            Assert.Single(directory.EnumerateFiles());
            Assert.Throws<IOException>(() => DurableFile.Publish(path, DurableFile.WriteMode.New, output => output.WriteByte(3)));
            DurableFile.Publish(path, DurableFile.WriteMode.ReplaceWithBackup, output => output.WriteByte(56), path + ".bak");
            Assert.Equal(new byte[] { 56 }, File.ReadAllBytes(path));
            Assert.Equal(new byte[] { 12 }, File.ReadAllBytes(path + ".bak"));
        }
        finally { directory.Delete(recursive: true); }
    }
}
