using RetroBatMarqueeManager.Application.Services;
using Xunit;

public class DmdAttractTests
{
    [Fact]
    public void LegacyConfigDoesNothing()
    {
        var options = DmdAttract.Read((_, fallback) => fallback);
        Assert.False(options.Enabled);
        Assert.Empty(options.Playlist(Path.GetTempPath()));
    }

    [Fact]
    public void NativeNeverLaunchesVideoAndOrdersFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var file in new[] { "b.GIF", "a.png", "video.mp4", "notes.txt" })
                File.WriteAllText(Path.Combine(root.FullName, file), "");
            var options = DmdAttract.Read((k, d) => k switch
            {
                "Enabled" => "true", "Random" => "false", "MediaPath" => ".", "Duration" => "0", _ => d
            });
            Assert.Equal(1, options.Seconds);
            Assert.Equal(new[] { "a.png", "b.GIF" }, options.Playlist(root.FullName).Select(p => Path.GetFileName(p)));
            Assert.Empty((options with { External = true }).Playlist(root.FullName));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void OwnersAndStoppedAnimations()
    {
        Assert.True(DmdAttract.ReleasePanel(true, false));
        Assert.True(DmdAttract.ReleasePanel(false, true));
        Assert.False(DmdAttract.ReleasePanel(false, false));
        Assert.False(DmdAttract.CanReuse("blazstar", "blazstar", true, false));
        Assert.True(DmdAttract.CanReuse("blazstar", "blazstar", true, true));
        Assert.False(DmdAttract.CanReuse(null, "blazstar", true, true));
    }
}
