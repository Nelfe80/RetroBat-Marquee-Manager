using System.Xml;
using System.Xml.Linq;

namespace MarqueeManager.Compositions.Core.Resolution;

/// <summary>Read-only fallback for EmulationStation media when the stream has
/// no game-owned visual. Conventional names are cheap; the system gamelist
/// index is cached and refreshed on modification, never rewritten.</summary>
public static class RomVisualLookup
{
    public sealed record Visuals(string? Marquee = null, string? Wheel = null,
        string? Logo = null, string? Animation = null, string? Still = null);
    private sealed record Index(DateTime Stamp, long Length, Dictionary<string, Visuals> Entries);
    private static readonly object Sync = new();
    private static readonly Dictionary<string, Index> Indexes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".webp", ".gif" };
    private static readonly string[] AnimationExt = { ".gif", ".mp4", ".webm", ".mkv", ".avi", ".mov" };

    public static string CleanPath(string path)
        => path.Trim().Trim('"').TrimEnd('/', '\\');

    public static bool IsPackage(string path)
        => Path.GetExtension(CleanPath(path)).ToLowerInvariant() is ".ps3" or ".psvita" or ".vita";

    public static string Stem(string path)
        => Path.GetFileNameWithoutExtension(CleanPath(path).Replace('\\', '/'));

    public static Visuals Find(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return new();
        gamePath = CleanPath(gamePath);
        if (!Path.IsPathFullyQualified(gamePath)) return new();
        var directory = Path.GetDirectoryName(gamePath);
        var rom = Stem(gamePath);
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(rom)) return new();
        var roots = new List<string> { directory };
        // Nested ROMs can use the system's images directory too.
        for (var dir = new DirectoryInfo(directory); dir.Parent != null; dir = dir.Parent)
            if (dir.Parent.Name.Equals("roms", StringComparison.OrdinalIgnoreCase))
            {
                if (!roots.Contains(dir.FullName, StringComparer.OrdinalIgnoreCase)) roots.Add(dir.FullName);
                break;
            }
        var names = IsPackage(gamePath) ? new[] { rom, Path.GetFileName(gamePath) } : new[] { rom };
        string? Get(string kind, IEnumerable<string> extensions)
            => (from name in names
                from root in roots
                from ext in extensions
                let candidate = Path.Combine(root, "images", name + "-" + kind + ext)
                where File.Exists(candidate)
                select candidate).FirstOrDefault();

        var conventional = new Visuals(Get("marquee", ImageExt), Get("wheel", ImageExt),
            Get("logo", ImageExt), Get("dmd", AnimationExt), Get("dmd", ImageExt.Where(ext => ext != ".gif")));
        if (conventional.Marquee != null || (!IsPackage(gamePath) && (conventional.Wheel != null || conventional.Logo != null ||
            conventional.Animation != null || conventional.Still != null))) return conventional;

        // Only parse an actual gamelist if the cheap direct file probes missed.
        foreach (var root in roots)
        {
            var entry = FindInGamelist(root, gamePath);
            if (entry != null) return new(conventional.Marquee ?? entry.Marquee,
                conventional.Wheel ?? entry.Wheel, conventional.Logo ?? entry.Logo,
                conventional.Animation ?? entry.Animation, conventional.Still ?? entry.Still);
        }
        return conventional;
    }

    private static Visuals? FindInGamelist(string root, string gamePath)
    {
        try
        {
            var list = new FileInfo(Path.Combine(root, "gamelist.xml"));
            if (!list.Exists) return null;
            var stamp = list.LastWriteTimeUtc;
            var length = list.Length;
            Index? index;
            lock (Sync) Indexes.TryGetValue(list.FullName, out index);
            if (index == null || index.Stamp != stamp || index.Length != length)
            {
                using var xml = XmlReader.Create(list.FullName, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                });
                var doc = XDocument.Load(xml);
                var entries = new Dictionary<string, Visuals>(StringComparer.OrdinalIgnoreCase);
                foreach (var game in doc.Descendants("game"))
                {
                    string? Value(string name) => game.Element(name)?.Value;
                    var romPath = FullPath(root, Value("path"));
                    if (romPath == null) continue;
                    string? Image(string name)
                    {
                        var path = FullPath(root, Value(name));
                        return path != null && ImageExt.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                            ? path : null;
                    }
                    var dmd = FullPath(root, Value("dmd"));
                    entries[Path.TrimEndingDirectorySeparator(romPath)] = new(Image("marquee"), Image("wheel"), Image("logo"),
                        dmd != null && AnimationExt.Contains(Path.GetExtension(dmd), StringComparer.OrdinalIgnoreCase) ? dmd : null,
                        Image("dmd") is { } still && !still.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ? still : null);
                }
                index = new Index(stamp, length, entries);
                lock (Sync)
                {
                    if (Indexes.Count >= 12 && !Indexes.ContainsKey(list.FullName)) Indexes.Remove(Indexes.Keys.First());
                    Indexes[list.FullName] = index;
                }
            }
            if (!index.Entries.TryGetValue(Path.GetFullPath(gamePath), out var visual)) return null;
            string? Present(string? file) => file != null && File.Exists(file) ? file : null;
            return new(Present(visual.Marquee), Present(visual.Wheel), Present(visual.Logo),
                Present(visual.Animation), Present(visual.Still));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? FullPath(string root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        // Never fetch URL media; only open local files referenced by ES.
        if (path.Contains("://", StringComparison.Ordinal)) return null;
        try { return Path.GetFullPath(Path.Combine(root, path.Trim())); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }
}
