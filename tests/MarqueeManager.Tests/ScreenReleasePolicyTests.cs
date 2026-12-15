using System.Text.Json;
using MarqueeManager.Compositions.Core.Policy;
using Xunit;

namespace MarqueeManager.Tests;

public sealed class ScreenReleasePolicyTests
{
    [Fact]
    public void Missing_or_unknown_fields_preserve_previous_ownership()
    {
        using var old = JsonDocument.Parse("""{"windowsIndex":1,"managedByMarqueeManager":true}""");
        using var invalid = JsonDocument.Parse("""{"ingameMode":"unknown","externalIngameSystems":["vpinball"]}""");
        Assert.False(ScreenReleasePolicy.Read(old.RootElement).Release("ingame", "vpinball"));
        Assert.False(ScreenReleasePolicy.Read(invalid.RootElement).Release("ingame", "vpinball"));
    }

    [Fact]
    public void External_only_applies_while_a_game_is_running()
    {
        var policy = new ScreenReleasePolicy("external", Array.Empty<string>());
        Assert.False(policy.Release("navigation", "vpinball"));
        Assert.True(policy.Release("ingame", null));
        Assert.True(policy.Release("ingame", "mame"));
    }

    [Fact]
    public void Selected_systems_only_release_their_own_screen()
    {
        using var doc = JsonDocument.Parse("""{"ingameMode":"selected","externalIngameSystems":["vpinball","PINBALLFX"]}""");
        var policy = ScreenReleasePolicy.Read(doc.RootElement);
        Assert.True(policy.Release("ingame", "VPINBALL"));
        Assert.True(policy.Release("ingame", "pinballfx"));
        Assert.False(policy.Release("ingame", "fbneo"));
        Assert.False(policy.Release("navigation", "vpinball"));
        Assert.False(ScreenReleasePolicy.Default.Release("ingame", "vpinball"));
    }

    [Fact]
    public void Policy_document_is_independent_per_screen_and_skips_hardware_dmd()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"screens":[{"windowsIndex":1,"ingameMode":"selected","externalIngameSystems":["vpinball"]},{"windowsIndex":2},{"windowsIndex":-1,"ingameMode":"external"}]}""");
            var rules = ScreenReleasePolicy.ReadScreens(path);
            Assert.True(rules[1].Release("ingame", "vpinball"));
            Assert.False(rules[2].Release("ingame", "vpinball"));
            Assert.False(rules.ContainsKey(-1));
        }
        finally { File.Delete(path); }
    }
}
