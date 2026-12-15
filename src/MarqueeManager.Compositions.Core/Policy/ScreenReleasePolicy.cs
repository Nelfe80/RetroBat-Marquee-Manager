using System.Text.Json;

namespace MarqueeManager.Compositions.Core.Policy;

/// <summary>Opt-in window ownership per physical Windows screen. Missing fields are
/// the historical "managed" behavior; the separate hardware DMD is not affected.</summary>
public sealed record ScreenReleasePolicy(string Mode, IReadOnlyList<string> Systems)
{
    public const string Managed = "managed";
    public const string External = "external";
    public const string Selected = "selected";
    public static readonly ScreenReleasePolicy Default = new(Managed, Array.Empty<string>());
    public static readonly string[] PinballSystems =
        { "fpinball", "vpinball", "pinballfx", "pinballfx2", "pinballfx3", "pinballfm", "pinballm", "zaccariapinball" };

    public bool Release(string scene, string? system)
        => scene.Equals("ingame", StringComparison.OrdinalIgnoreCase) &&
           (Mode == External ||
            (Mode == Selected && !string.IsNullOrWhiteSpace(system) &&
             Systems.Contains(system.Trim(), StringComparer.OrdinalIgnoreCase)));

    public static string NormalizeMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        External => External,
        Selected => Selected,
        _ => Managed
    };

    public static IReadOnlyList<string> ParseSystems(string value)
        => value.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static ScreenReleasePolicy Read(JsonElement element)
    {
        var mode = element.TryGetProperty("ingameMode", out var m) && m.ValueKind == JsonValueKind.String
            ? NormalizeMode(m.GetString()) : Managed;
        var systems = element.TryGetProperty("externalIngameSystems", out var s) && s.ValueKind == JsonValueKind.Array
            ? ParseSystems(string.Join(",", s.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString())))
            : Array.Empty<string>();
        return new(mode, systems);
    }

    public static IReadOnlyDictionary<int, ScreenReleasePolicy> ReadScreens(string path)
    {
        var result = new Dictionary<int, ScreenReleasePolicy>();
        if (!File.Exists(path)) return result;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("screens", out var screens) || screens.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var screen in screens.EnumerateArray())
            if (screen.ValueKind == JsonValueKind.Object &&
                screen.TryGetProperty("windowsIndex", out var index) && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out int n) && n >= 0)
                result[n] = Read(screen);
        return result;
    }
}
