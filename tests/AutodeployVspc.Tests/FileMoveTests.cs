using AutodeployVspc.Service.Hosting;

namespace AutodeployVspc.Tests;

public sealed class FileMoveTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("filemove").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Replace_waits_for_a_reader_to_let_go()
    {
        var target = Path.Combine(_dir, "a.json");
        File.WriteAllText(target, "old");
        File.WriteAllText(target + ".tmp", "new");
        var reader = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
        var replace = Task.Run(() => FileMove.Replace(target + ".tmp", target));
        await Task.Delay(300);
        Assert.False(replace.IsCompleted);
        reader.Dispose();
        await replace.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("new", File.ReadAllText(target));
    }

    [Fact]
    public void New_never_overwrites()
    {
        var target = Path.Combine(_dir, "b");
        File.WriteAllText(target, "old");
        File.WriteAllText(target + ".tmp", "new");
        Assert.ThrowsAny<IOException>(() => FileMove.New(target + ".tmp", target));
        Assert.Equal("old", File.ReadAllText(target));
    }
}
