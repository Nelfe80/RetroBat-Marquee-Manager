using MarqueeManager.Compositions.Core.Policy;
using Xunit;

namespace MarqueeManager.Tests;

public sealed class CabinetPolicyTests
{
    [Fact]
    public void Reordering_or_removing_the_marquee_never_assigns_it_to_the_game_display()
    {
        var binding = new ScreenBinding();
        binding.Observe(["game", "marquee"]);
        string[] swapped = ["marquee", "game"];
        binding.Observe(swapped);
        Assert.Equal(0, ScreenBinding.Resolve(1, binding.Name(1), swapped));
        binding.Observe(["game", "other"]);
        Assert.Equal(-1, ScreenBinding.Resolve(1, binding.Name(1), ["game", "other"]));
        Assert.Equal(-1, ScreenBinding.Resolve(1, binding.Name(1), ["game"]));
        Assert.Equal(1, ScreenBinding.Resolve(1, binding.Name(1), ["game", "MARQUEE"]));
    }

    [Fact]
    public void A_screen_missing_at_launch_can_still_be_added()
    {
        var binding = new ScreenBinding();
        binding.Observe(["game"]);
        Assert.Null(binding.Name(1));
        binding.Observe(["game", "panel"]);
        Assert.Equal("panel", binding.Name(1));
    }

    [Fact]
    public void Failed_frames_cannot_create_an_unbounded_reopen_loop()
    {
        var budget = new DmdRetryBudget();
        Assert.True(budget.TryStart(0));
        Assert.True(budget.TryStart(500));
        Assert.True(budget.TryStart(1000));
        Assert.False(budget.TryStart(59999));
        Assert.True(budget.TryStart(60000));
        Assert.False(budget.TryStart(60001));
    }
}
