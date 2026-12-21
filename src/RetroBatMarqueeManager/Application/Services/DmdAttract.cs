namespace RetroBatMarqueeManager.Application.Services;

internal sealed record DmdAttract(bool Enabled, bool External, string Folder, int Seconds, bool Shuffle)
{
    internal static DmdAttract Read(Func<string,string,string> read)
    {
        var mode = read("Mode", "Native").Trim();
        var external = mode.Equals("External", StringComparison.OrdinalIgnoreCase);
        var enabled = bool.TryParse(read("Enabled", "false"), out var on) && on
            && (external || mode.Equals("Native", StringComparison.OrdinalIgnoreCase));
        var folder = read("MediaPath", "").Trim();
        return new(enabled, external, folder.Length == 0 ? @"media\dmd\attract" : folder,
            int.TryParse(read("Duration", "10"), out var seconds) ? Math.Clamp(seconds, 1, 3600) : 10,
            !bool.TryParse(read("Random", "true"), out var random) || random);
    }

    internal string[] Playlist(string root)
    {
        if (!Enabled || External) return [];
        var path = Path.GetFullPath(Folder, root);
        if (!Directory.Exists(path)) return [];
        var files = Directory.EnumerateFiles(path)
            .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".gif" or ".jpg" or ".jpeg" or ".png")
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        if (Shuffle) Random.Shared.Shuffle(files.AsSpan());
        return files;
    }

    internal static bool ReleasePanel(bool pinball, bool externalAttract) => pinball || externalAttract;

    internal static bool CanReuse(string? previous, string? key, bool animated, bool playing)
        => key != null && previous == key && (!animated || playing);
}
