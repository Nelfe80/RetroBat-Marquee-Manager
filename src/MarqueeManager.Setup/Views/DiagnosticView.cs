using System.IO;
using System.Windows;
using System.Windows.Controls;
using MarqueeManager.Setup.Config;
using MarqueeManager.Setup.Controls;
using MarqueeManager.Setup.Detection;
using MarqueeManager.Setup.Localization;
using MarqueeManager.Setup.Processes;

namespace MarqueeManager.Setup.Views;

/// <summary>
/// Why is my screen black? - human-readable health: detection report (screens,
/// DMD stack, serial ports with LED-panel labels), source status (APIExpose,
/// online keys) and the tail of the runtime log.
/// </summary>
public sealed class DiagnosticView : UserControl
{
    private readonly string _pluginRoot;
    private readonly TextBlock _report = Ui.MutedLabel("", 12);
    private readonly TextBlock _sources = Ui.MutedLabel("", 12);
    private readonly TextBlock _logs = Ui.MutedLabel("", 11);

    public DiagnosticView(string pluginRoot)
    {
        _pluginRoot = pluginRoot;

        var page = new StackPanel();
        page.Children.Add(Ui.Title("Diagnostic"));
        page.Children.Add(Ui.Subtitle(L.T(
            "L'état complet de l'installation : détection matérielle, sources de données et derniers événements du runtime.",
            "The full installation health: hardware detection, data sources and the runtime's latest events.")));

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        actions.Children.Add(Ui.Button(L.T("Rafraîchir", "Refresh"), (_, _) => _ = RefreshAsync(), primary: true));
        actions.Children.Add(Ui.Button(L.T("Identifier les écrans", "Identify screens"), (_, _) =>
            IdentifyWindow.ShowAll(ScreenProbe.Detect())));
        page.Children.Add(actions);

        page.Children.Add(Ui.SectionHeader(L.T("Détection matérielle", "Hardware detection")));
        _report.TextWrapping = TextWrapping.Wrap;
        page.Children.Add(Ui.Card(_report));

        page.Children.Add(Ui.SectionHeader(L.T("Sources de données", "Data sources")));
        _sources.TextWrapping = TextWrapping.Wrap;
        page.Children.Add(Ui.Card(_sources));

        // the runtime log tail is HIDDEN by default: a toggle reveals it on demand
        _logs.TextWrapping = TextWrapping.Wrap;
        _logs.FontFamily = new System.Windows.Media.FontFamily("Consolas");
        var logsSection = new StackPanel { Visibility = Visibility.Collapsed };
        logsSection.Children.Add(Ui.SectionHeader(L.T("Derniers événements du runtime", "Latest runtime events")));
        logsSection.Children.Add(Ui.Card(_logs));
        Button logsToggle = null!;
        logsToggle = Ui.Button(L.T("Afficher les derniers événements du runtime", "Show the latest runtime events"), (_, _) =>
        {
            var show = logsSection.Visibility != Visibility.Visible;
            logsSection.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            logsToggle.Content = show
                ? L.T("Masquer les derniers événements du runtime", "Hide the latest runtime events")
                : L.T("Afficher les derniers événements du runtime", "Show the latest runtime events");
        });
        logsToggle.Margin = new Thickness(0, 8, 0, 0);
        page.Children.Add(logsToggle);
        page.Children.Add(logsSection);

        Content = Ui.Page(page);
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var lines = ScreenProbe.Detect().Select(screen => screen.Describe()).ToList();
        lines.Add("");
        lines.Add(DmdProbe.Inspect(_pluginRoot).Describe());
        lines.Add("");
        lines.Add(MarqueeManagerProcess.IsRunning()
            ? L.T("MarqueeManager : en cours d'exécution.", "MarqueeManager: running.")
            : L.T("MarqueeManager : arrêté.", "MarqueeManager: stopped."));
        var surfacesPath = Path.Combine(_pluginRoot, "state", "surfaces.json");
        lines.Add(File.Exists(surfacesPath)
            ? L.T("surfaces.json : présent (modèle dynamique actif).", "surfaces.json: present (dynamic model active).")
            : L.T("surfaces.json : absent (mode [Screens] hérité).", "surfaces.json: absent (legacy [Screens] mode)."));
        _report.Text = string.Join(Environment.NewLine, lines);

        var ini = IniFile.Load(PluginPaths.ConfigPath(_pluginRoot));
        var sourceLines = new List<string> { L.T("APIExpose : test en cours…", "APIExpose: testing…") };
        _sources.Text = string.Join(Environment.NewLine, sourceLines);

        var apiUrl = ini.Get("Settings", "ApiExposeBaseUrl", "ws://127.0.0.1:12345");
        var alive = await ApiExposeProbe.IsAliveAsync(apiUrl);
        sourceLines.Clear();
        sourceLines.Add(alive
            ? L.T($"APIExpose : connecté ({apiUrl}).", $"APIExpose: connected ({apiUrl}).")
            : L.T($"APIExpose : injoignable ({apiUrl}) - les surfaces resteront vides.",
                $"APIExpose: unreachable ({apiUrl}) - surfaces will stay empty."));
        // Read-only: do not override the user's APIExpose/EmulationStation settings.
        if (ini.Get("DMD", "Enabled", "false").Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            var esSettings = Path.GetFullPath(Path.Combine(_pluginRoot, "..", "..", "emulationstation",
                ".emulationstation", "es_settings.cfg"));
            try
            {
                if (File.Exists(esSettings))
                {
                    var config = System.Xml.Linq.XDocument.Load(esSettings);
                    string? Setting(string key) => config.Descendants()
                        .FirstOrDefault(e => (string?)e.Attribute("name") == "global.apiexpose.marquee_manager." + key)
                        ?.Attribute("value")?.Value;
                    bool Off(string? value) => value is "0" || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
                    if (Off(Setting("enabled")))
                        sourceLines.Add(L.T("APIExpose : intégration MarqueeManager désactivée dans ES.", "APIExpose: MarqueeManager integration disabled in ES."));
                    if (Off(Setting("websocket_assets.enabled")))
                        sourceLines.Add(L.T("APIExpose : envoi des médias WebSocket désactivé dans ES.", "APIExpose: WebSocket media assets disabled in ES."));
                    var profile = Setting("dmd_autogen_profile");
                    var target = ini.Get("DMD", "Width", "128") + "x" + ini.Get("DMD", "Height", "32");
                    if (!string.IsNullOrEmpty(profile) && !profile.Equals(target, StringComparison.OrdinalIgnoreCase))
                        sourceLines.Add(L.T($"APIExpose : profil DMD {profile}, panneau {target}. Les DMD générés peuvent manquer.",
                            $"APIExpose: DMD profile {profile}, panel {target}. Generated DMD images may be missing."));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                sourceLines.Add(L.T("Réglages ES non lisibles : vérifier le profil DMD dans APIExpose.", "ES settings unreadable: check the DMD profile in APIExpose."));
            }
        }
        sourceLines.Add(L.T("Dossier DMD personnel : media\\dmd\\user (ancien media\\dmds\\user toujours lu).",
            "Personal DMD folder: media\\dmd\\user (legacy media\\dmds\\user still read)."));
        foreach (var (key, label) in new[]
                 {
                     ("SteamGridDbApiKey", "SteamGridDB"), ("TheGamesDbApiKey", "TheGamesDB"),
                     ("TwitchClientId", "Twitch"), ("YouTubeApiKey", "YouTube")
                 })
        {
            sourceLines.Add(ini.Get("Scraper", key, "").Length > 0
                ? L.T($"{label} : clé renseignée.", $"{label}: key set.")
                : L.T($"{label} : pas de clé (source inactive).", $"{label}: no key (source inactive)."));
        }
        _sources.Text = string.Join(Environment.NewLine, sourceLines);

        try
        {
            var logPath = Path.Combine(_pluginRoot, ini.Get("Settings", "LogFilePath", @".log\debug.log"));
            _logs.Text = File.Exists(logPath)
                ? string.Join(Environment.NewLine, ReadLastLines(logPath, 25))
                : L.T("Aucun fichier de log (LogToFile désactivé ?).", "No log file (LogToFile disabled?).");
        }
        catch (Exception ex)
        {
            _logs.Text = L.T($"Logs illisibles : {ex.Message}", $"Unreadable logs: {ex.Message}");
        }
    }

    /// <summary>Tail without loading the whole file (the runtime log grows).</summary>
    private static IEnumerable<string> ReadLastLines(string path, int count)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var length = stream.Length;
        var chunk = Math.Min(length, 64 * 1024);
        stream.Seek(-chunk, SeekOrigin.End);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines.Skip(Math.Max(0, lines.Count - count));
    }
}
