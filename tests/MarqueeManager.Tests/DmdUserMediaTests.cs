using MarqueeManager.Compositions.Core.Resolution;
using RetroBatMarqueeManager.Application.Services;
using Xunit;

namespace MarqueeManager.Tests;

public sealed class DmdUserMediaTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mm-dmd-" + Guid.NewGuid().ToString("N"));

    private string Make(params string[] parts)
    {
        var path = Path.Combine(new[] { _root }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "fixture");
        return path;
    }

    [Fact]
    public void Reads_the_canonical_folder_and_prefers_animation()
    {
        Make("media", "dmd", "user", "mame", "jackrabt.png");
        var gif = Make("media", "dmd", "user", "mame", "jackrabt.gif");
        Assert.Equal(gif, DmdUserMedia.Find(_root, "mame", "jackrabt"));
    }

    [Fact]
    public void Legacy_dmds_is_still_supported_and_never_deleted()
    {
        var legacy = Make("media", "dmds", "user", "psx", "tekken 3.mp4");
        Assert.Equal(legacy, DmdUserMedia.Find(_root, "psx", "Tekken 3"));
        var modern = Make("media", "dmd", "user", "psx", "tekken 3.gif");
        Assert.Equal(modern, DmdUserMedia.Find(_root, "psx", "Tekken 3"));
        Assert.True(File.Exists(legacy));
    }

    [Theory]
    [InlineData("mame")]
    [InlineData("fbneo")]
    [InlineData("fba")]
    [InlineData("cps2")]
    public void Arcade_shared_game_folder_is_available(string system)
    {
        var shared = Make("media", "dmd", "user", "arcade", "19xx.gif");
        Assert.Equal(shared, DmdUserMedia.Find(_root, system, "19xx"));
    }

    [Fact]
    public void Exact_frontend_beats_shared_and_other_consoles_are_not_mixed()
    {
        Make("media", "dmd", "user", "arcade", "19xx.gif");
        var specific = Make("media", "dmds", "user", "cps2", "19xx.gif");
        Assert.Equal(specific, DmdUserMedia.Find(_root, "cps2", "19xx"));
        Assert.Null(DmdUserMedia.Find(_root, "psx", "19xx"));
    }

    [Fact]
    public void System_visuals_are_not_borrowed_from_sibling_systems()
    {
        Make("media", "dmd", "user", "systems", "fbneo.gif");
        Assert.Null(DmdUserMedia.Find(_root, "mame", null));
    }

    [Fact]
    public void Reuses_existing_alias_index_and_rejects_non_media()
    {
        var gif = Make("media", "dmds", "user", "cps2", "nineteen.gif");
        var index = Make("media", "dmds", "user", "cps2", ".index.json");
        File.WriteAllText(index, "{\"nineteen.gif\":\"19xx\",\"readme.txt\":\"19xx\"}");
        Make("media", "dmds", "user", "cps2", "readme.txt");
        Assert.Equal(gif, DmdUserMedia.Find(_root, "cps2", "19xx"));
    }

    [Fact]
    public void The_roms_image_folder_is_an_independent_fallback()
    {
        var rom = Make("roms", "psx", "region", "tekken.chd");
        var wheel = Make("roms", "psx", "images", "tekken-wheel.webp");
        Assert.Equal(wheel, RomVisualLookup.Find(rom).Wheel);
        Assert.Null(RomVisualLookup.Find(Path.Combine(_root, "roms", "psx", "another.chd")).Wheel);
    }

    [Fact]
    public void Custom_gamelist_media_is_resolved_for_the_exact_rom()
    {
        var rom = Make("roms", "ps2", "region", "tekken.chd");
        var wheel = Make("roms", "ps2", "custom", "unusual-logo.png");
        var list = Make("roms", "ps2", "gamelist.xml");
        File.WriteAllText(list, """<gameList><game><path>./region/tekken.chd</path><marquee>./custom/unusual-logo.png</marquee></game></gameList>""");
        Assert.Equal(wheel, RomVisualLookup.Find(rom).Marquee);
        Assert.Null(RomVisualLookup.Find(Path.Combine(_root, "roms", "ps2", "not-tekken.chd")).Marquee);
    }

    [Fact]
    public void Explicit_scope_prevents_a_system_media_from_becoming_a_game_media()
    {
        const string path = @"E:\RetroBat\roms\mame\images\game-wheel.png";
        Assert.True(SurfaceVisual.IsGameMedia(path));
        Assert.False(SurfaceVisual.IsGameMedia(path, "system"));
        Assert.True(SurfaceVisual.IsGameMedia(@"E:\custom\logo.webp", "game"));
    }

    [Fact]
    public void Own_dmd_selection_never_returns_a_system_fallback()
    {
        Assert.Null(SurfaceVisual.OwnDmd(null, null, null, null, GameAssetVisuals.None));
        Assert.Equal("wheel.webp", SurfaceVisual.OwnDmd(null, null, null, null, new(null, "wheel.webp", null)));
        Assert.Equal("generated.png", SurfaceVisual.OwnDmd(null, null, "generated.png", null, new(null, "wheel.webp", null)));
    }

    [Theory]
    [InlineData("ps3", ".ps3")]
    [InlineData("psvita", ".psvita")]
    [InlineData("psvita", ".vita")]
    public void Folder_games_use_the_same_stem_with_or_without_a_trailing_separator(string system, string extension)
    {
        const string stem = "Game.II [BLES01047]";
        var package = Path.Combine(_root, "roms", system, stem + extension);
        Directory.CreateDirectory(package);
        var legacy = Make("roms", system, "images", stem + extension + "-marquee.png");
        Assert.Equal(legacy, RomVisualLookup.Find(package + "/").Marquee);
        var canonical = Make("roms", system, "images", stem + "-marquee.png");
        foreach (var suffix in new[] { "", "/", "\\" })
        {
            Assert.Equal(stem, RomVisualLookup.Stem(package + suffix));
            Assert.Equal(canonical, RomVisualLookup.Find(package + suffix).Marquee);
        }
    }

    [Fact]
    public void Package_can_have_a_conventional_wheel_and_an_explicit_gamelist_marquee()
    {
        var path = Path.Combine(_root, "roms", "ps3", "Game.ps3");
        Directory.CreateDirectory(path);
        var wheel = Make("roms", "ps3", "images", "Game-wheel.png");
        var art = Make("roms", "ps3", "images", "custom.png");
        File.WriteAllText(Make("roms", "ps3", "gamelist.xml"),
            "<gameList><game><path>./Game.ps3/</path><marquee>./images/custom.png</marquee></game></gameList>");
        var found = RomVisualLookup.Find(path);
        Assert.Equal(art, found.Marquee);
        Assert.Equal(wheel, found.Wheel);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
