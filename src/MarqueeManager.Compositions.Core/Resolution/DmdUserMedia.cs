using System.Text.Json;

namespace MarqueeManager.Compositions.Core.Resolution;

/// <summary>One shared lookup for Setup and runtime; never moves or deletes existing files.</summary>
public static class DmdUserMedia
{
    // Exact frontend wins; the arcade library is a shared fallback for equivalent ROM
    // short names. Do not treat these as interchangeable for system-level logos.
    private static readonly string[] ArcadeFolders =
        { "arcade", "mame", "fbneo", "fba", "hbmame", "cps1", "cps2", "cps3", "neogeo", "capcom" };
    private static readonly string[] Extensions =
        { ".gif", ".mp4", ".webm", ".mkv", ".avi", ".mov", ".png", ".jpg", ".jpeg", ".webp" };

    public static IEnumerable<string> GameSystems(string system)
    {
        yield return system;
        if (ArcadeFolders.Contains(system, StringComparer.OrdinalIgnoreCase))
            foreach (var alias in ArcadeFolders)
                if (!alias.Equals(system, StringComparison.OrdinalIgnoreCase)) yield return alias;
    }

    public static IEnumerable<string> Roots(string pluginRoot)
    {
        yield return Path.Combine(pluginRoot, "media", "dmd");
        yield return Path.Combine(pluginRoot, "media", "dmds"); // historical runtime / assignments
    }

    public static IEnumerable<string> Folders(string pluginRoot, string system)
        => Roots(pluginRoot).Select(root => Path.Combine(root, "user", Safe(system)));

    public static string? Find(string pluginRoot, string system, string? rom,
        Func<string, IReadOnlyDictionary<string, string>>? readIndex = null)
    {
        if (string.IsNullOrWhiteSpace(system)) return null;
        readIndex ??= ReadIndex;
        if (string.IsNullOrWhiteSpace(rom))
        {
            foreach (var root in Roots(pluginRoot))
            {
                var found = Exact(Path.Combine(root, "user", "systems"), system);
                if (found != null) return found;
            }
            return null;
        }
        foreach (var candidate in GameSystems(system))
        foreach (var folder in Folders(pluginRoot, candidate))
        {
            if (!Directory.Exists(folder)) continue;
            var exact = Exact(folder, rom);
            var indexed = readIndex(folder)
                .Where(pair => pair.Value.Equals(rom, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key)
                .Where(file => file == Path.GetFileName(file) && !file.Contains('/') && !file.Contains('\\'))
                .Select(file => Path.Combine(folder, file))
                .Where(File.Exists);
            // Prefer an animation over an older still, even in an indexed alias.
            var result = indexed.Append(exact).OfType<string>()
                .Where(file => Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                .OrderBy(file => Array.FindIndex(Extensions, ext => ext.Equals(Path.GetExtension(file), StringComparison.OrdinalIgnoreCase)))
                .ThenBy(file => !string.Equals(file, exact, StringComparison.OrdinalIgnoreCase))
                .ThenBy(file => file, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (result != null) return result;
        }
        return null;
    }

    private static string? Exact(string folder, string stem)
        => Extensions.Select(ext => Path.Combine(folder, Safe(stem) + ext)).FirstOrDefault(File.Exists);

    private static string Safe(string name)
        => new(name.ToLowerInvariant().Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray());

    public static IReadOnlyDictionary<string, string> ReadIndex(string folder)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, ".index.json")));
            foreach (var pair in doc.RootElement.EnumerateObject())
                if (pair.Value.ValueKind == JsonValueKind.String)
                    result[pair.Name] = pair.Value.GetString() ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return result;
    }
}
