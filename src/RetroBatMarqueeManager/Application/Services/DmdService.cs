using System.Diagnostics;
using System.Threading.Channels;
using RetroBatMarqueeManager.Core.Interfaces;
using RetroBatMarqueeManager.Infrastructure.Native;

namespace RetroBatMarqueeManager.Application.Services;

public sealed class DmdService : IDmdService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".avi", ".mkv", ".webm", ".mov" };
    private readonly IConfigService _config;
    private readonly DmdDeviceWrapper _wrapper;
    private readonly DmdFrameRenderer _renderer;
    private readonly ILogger<DmdService> _logger;
    private readonly object _sync = new();
    private readonly Dictionary<string, PersistentContent> _persistent = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _statusBadges = new();
    private readonly Channel<Notification> _notifications = Channel.CreateUnbounded<Notification>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _mediaCancellation;
    private Process? _ownedDmdExt;
    private string? _baseMedia;
    private string? _baseFallbackLabel;
    private string? _textBackgroundMedia;
    private byte[]? _layoutFrame;
    private volatile bool _externalControl;
    private bool _initialized;
    private bool _nativeOpen;
    private bool _stopped;
    private Task? _notificationWorker;
    private Task? _rotationWorker;
    private Task? _deferredRenderTask;
    // Lot A: base-media renders run on a dedicated latest-wins worker (bounded to 1)
    // so a slow ZeDMD or a many-frame GIF decode never blocks the WS selection thread.
    private readonly Channel<int> _mediaPipeline = Channel.CreateBounded<int>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private Task? _mediaPipelineWorker;
    private int _mediaSignal;
    private string? _displayedMediaKey;
    private string? _displayedPersistentOwner;
    private DateTime _displayedPersistentSince;
    private bool _notificationActive;
    private string? _focusedOwner;
    private DateTime _focusedUntil;
    private readonly Dictionary<string, DateTime> _lastFocusByOwner = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _rotationStartedAt = DateTime.UtcNow;
    private static readonly TimeSpan RotationPollInterval = TimeSpan.FromMilliseconds(250);

    public DmdService(IConfigService config, DmdDeviceWrapper wrapper, DmdFrameRenderer renderer, ILogger<DmdService> logger)
    {
        _config = config;
        _wrapper = wrapper;
        _renderer = renderer;
        _logger = logger;
    }

    public string? ActivePersistentOwner
    {
        get
        {
            lock (_sync) return SelectPersistentContent(DateTime.UtcNow)?.Owner;
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized || !_config.DmdEnabled) return;
        var folder = Path.GetDirectoryName(_config.DmdExePath) ?? Path.Combine(_config.BaseDirectory, "tools", "dmd");
        PrepareDmdDeviceConfig(folder);
        if (_wrapper.Load(folder))
        {
            _initialized = await OpenNativeAsync(folder, cancellationToken);
            _nativeOpen = _initialized;
        }
        if (!_initialized) _logger.LogWarning("Native DMD unavailable; private dmdext fallback remains available for media playback.");
        var options = DmdAttract.Read((key, fallback) => _config.GetValue("DMDAttract", key, fallback));
        if (options.Enabled)
        {
            _request = Path.GetFullPath(@"..\..\emulationstation\.emulationstation\scripts\MarqueeManager.attract", _config.BaseDirectory);
            _ = WatchAttractAsync(options, _request, _lifetime.Token);
        }
        _notificationWorker = Task.Run(() => RunNotificationsAsync(_lifetime.Token), _lifetime.Token);
        _rotationWorker = Task.Run(() => RunPersistentRotationAsync(_lifetime.Token), _lifetime.Token);
        if (_config.DmdAsyncMediaPipeline)
            _mediaPipelineWorker = Task.Run(() => RunMediaPipelineAsync(_lifetime.Token), _lifetime.Token);
        if (_wrapper.IsLoaded && IsUsbZeDmd)
            _ = Task.Run(() => WatchPanelAsync(folder, _lifetime.Token), _lifetime.Token);
    }

    private bool IsUsbZeDmd =>
        _config.DmdModel.StartsWith("zedmd", StringComparison.OrdinalIgnoreCase)
        && !_config.DmdModel.Contains("wifi", StringComparison.OrdinalIgnoreCase);

    /// <summary>The serial port the open panel answers on, when known.</summary>
    private string? _activePort;

    /// <summary>
    /// Probe then open. Used at start and each time the panel comes back.
    /// </summary>
    private async Task<bool> OpenNativeAsync(string folder, CancellationToken cancellationToken)
    {
        _zeDmdAbsent = false;
        PrepareDmdDeviceConfig(folder);
        var optimizationReset = await OptimizeZeDmdAsync(cancellationToken);
        if (_zeDmdAbsent)
        {
            // The ZeDMD library has just scanned every port and found nothing:
            // DmdDevice.Open() would run the same scan, fail, reset, wait and scan
            // again - about ten seconds spent confirming an absence.
            _logger.LogWarning("No ZeDMD answered on any port; native DMD open skipped.");
            return false;
        }

        // The probe found the panel: hand its port to DmdDevice so Open() goes
        // straight to it instead of scanning every serial port again.
        var port = string.IsNullOrWhiteSpace(_config.ZeDmdPort) ? _wrapper.DiscoveredPort : _config.ZeDmdPort;
        if (string.IsNullOrWhiteSpace(_config.ZeDmdPort) && !string.IsNullOrWhiteSpace(port))
            PrepareDmdDeviceConfig(folder, port);
        var openStarted = System.Diagnostics.Stopwatch.StartNew();
        var opened = _wrapper.Open();
        _logger.LogInformation("DMD open returned {Result} in {Elapsed} ms", opened, openStarted.ElapsedMilliseconds);
        if (opened < 0)
        {
            if (optimizationReset)
            {
                _logger.LogWarning("DMD open failed after ZeDMD optimization reset; retrying without a second hardware reset.");
            }
            else
            {
                _logger.LogWarning("DMD open failed; performing one private hardware reset before retry.");
                _wrapper.HwReset(string.IsNullOrWhiteSpace(_config.ZeDmdPort) ? null : _config.ZeDmdPort);
            }
            await Task.Delay(3000, cancellationToken);
            opened = _wrapper.Open();
        }
        _activePort = opened >= 0 && !string.IsNullOrWhiteSpace(port) ? port : null;
        return opened >= 0;
    }

    private static HashSet<string> SerialPorts()
    {
        try { return new HashSet<string>(System.IO.Ports.SerialPort.GetPortNames(), StringComparer.OrdinalIgnoreCase); }
        catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>
    /// Follows the panel being unplugged and plugged back. Nothing used to: a ZeDMD
    /// that lost its cable for a second stayed dark until MarqueeManager was restarted,
    /// and one plugged in after the start was never seen at all. The list of serial
    /// ports is read once a second (a registry read); the panel is only probed when
    /// that list changes.
    /// </summary>
    private async Task WatchPanelAsync(string folder, CancellationToken cancellationToken)
    {
        var known = SerialPorts();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(1000, cancellationToken);
                var now = SerialPorts();
                // a pinball owns the panel, or dmdext is playing a video on it: not ours to judge
                if (_resuming || _externalControl || _stopped || _ownedDmdExt != null)
                {
                    known = now;
                    continue;
                }

                if (_nativeOpen && _activePort is { } port && !now.Contains(port))
                {
                    _logger.LogWarning("DMD unplugged ({Port}); waiting for it to come back.", port);
                    try
                    {
                        lock (_nativeRenderSync) CloseNative();
                    }
                    catch (Exception ex) { _logger.LogDebug(ex, "Closing the unplugged DMD failed"); }
                    _nativeOpen = false;
                    _activePort = null;
                    lock (_sync) _displayedMediaKey = null;
                }

                var appeared = now.Any(candidate => !known.Contains(candidate));
                known = now;
                if (_nativeOpen || !appeared) continue;

                // let the firmware boot before knocking
                await Task.Delay(1500, cancellationToken);
                if (_resuming || _externalControl || _stopped || _nativeOpen) continue;
                _logger.LogInformation("A serial port appeared; looking for the DMD.");
                try
                {
                    _nativeOpen = await OpenNativeAsync(folder, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Reopening the DMD failed");
                    _nativeOpen = false;
                }
                if (_nativeOpen)
                {
                    _initialized = true;
                    _logger.LogInformation("DMD is back on {Port}.", _activePort ?? "?");
                    lock (_sync)
                    {
                        _displayedMediaKey = null;
                        _displayedPersistentOwner = null;
                    }
                    await RenderTopAsync(cancellationToken);
                }
                known = SerialPorts();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task<bool> OptimizeZeDmdAsync(CancellationToken cancellationToken)
    {
        if (!_config.DmdOptimizeZeDmd) return false;
        if (!_wrapper.IsZeDmdDllLoaded || !_config.DmdModel.StartsWith("zedmd", StringComparison.OrdinalIgnoreCase)) return false;

        var cachedPort = string.IsNullOrWhiteSpace(_config.ZeDmdPort) ? null : _config.ZeDmdPort;
        try
        {
            _logger.LogInformation("[ZeDMD] Pre-boot hardware optimization starting.");
            if (!_wrapper.HwOpen(cachedPort))
            {
                _logger.LogWarning("[ZeDMD] Hardware optimization skipped: HwOpen failed.");
                // only the USB models are found by this scan: a Wi-Fi ZeDMD is not
                // absent just because no serial port answered
                _zeDmdAbsent = !_config.DmdModel.Contains("wifi", StringComparison.OrdinalIgnoreCase);
                return false;
            }

            var isHd = _wrapper.ZeDmdWidth >= 256 ||
                       _config.DmdWidth >= 256 ||
                       _config.DmdModel.Contains("hd", StringComparison.OrdinalIgnoreCase);
            var changed = _wrapper.PushHardwareCalibration(
                isHd,
                _config.DmdBrightness,
                _config.ZeDmdUsbPackageSize > 0 ? _config.ZeDmdUsbPackageSize : -1,
                _config.ZeDmdPanelMinRefreshRate > 0 ? _config.ZeDmdPanelMinRefreshRate : -1);
            _wrapper.HwClose();
            if (changed)
            {
                _logger.LogInformation("[ZeDMD] Hardware optimization changed settings; waiting 2s for firmware restart.");
                await Task.Delay(2000, cancellationToken);
                return true;
            }
            else
            {
                _logger.LogInformation("[ZeDMD] Hardware optimization already current.");
                return false;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[ZeDMD] Hardware optimization failed; continuing with DmdDevice.Open().");
            try { _wrapper.HwClose(); } catch { }
            return false;
        }
    }

    private bool _zeDmdAbsent;

    private void PrepareDmdDeviceConfig(string folder, string? port = null)
    {
        if (string.IsNullOrWhiteSpace(port)) port = _config.ZeDmdPort;
        try
        {
            Directory.CreateDirectory(folder);
            var selected = NormalizeDmdModel(_config.DmdModel);
            var models = new[]
            {
                "virtual", "virtualdmd", "pin2dmd", "zedmd", "zedmdhd", "zedmdwifi", "zedmdhdwifi",
                "pindmdv1", "pindmdv2", "pindmdv3", "pixelcade", "alphanumeric", "pinup",
                "rawoutput", "networkstream", "browserstream", "vpdbstream"
            };

            var lines = new List<string>
            {
                "; Generated by RetroBatMarqueeManager",
                "[global]",
                "resize = Fit",
                "flip_horizontally = false",
                "flip_vertically = false",
                string.Empty
            };
            foreach (var model in models)
            {
                lines.Add($"[{model}]");
                var isSelected = model.Equals(selected, StringComparison.OrdinalIgnoreCase);
                lines.Add($"enabled = {isSelected.ToString().ToLowerInvariant()}");
                // a known port disables DmdDevice's own discovery, which scans every
                // serial port and takes about twelve seconds
                if (isSelected && model is "zedmd" or "zedmdhd" && !string.IsNullOrWhiteSpace(port))
                    lines.Add($"port = {port.Trim()}");
                lines.Add(string.Empty);
            }

            var path = Path.Combine(folder, "DmdDevice.ini");
            File.WriteAllLines(path, lines);
            Environment.SetEnvironmentVariable("DMDDEVICE_CONFIG", path, EnvironmentVariableTarget.Process);
            _logger.LogInformation("Updated private DmdDevice.ini: {Model}.enabled=true", selected);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unable to update private DmdDevice.ini for DMD model {Model}", _config.DmdModel);
        }
    }

    private static string NormalizeDmdModel(string model)
    {
        var value = string.IsNullOrWhiteSpace(model) ? "zedmd" : model.Trim().ToLowerInvariant();
        return value switch
        {
            "virtual" => "virtualdmd",
            "ze-dmd" => "zedmd",
            "ze_dmd" => "zedmd",
            "zedmd-hd" => "zedmdhd",
            "ze-dmd-hd" => "zedmdhd",
            _ => value
        };
    }

    public Task SetBaseMediaAsync(string? path, CancellationToken cancellationToken = default,
        string? textBackgroundPath = null, string? fallbackLabel = null)
    {
        lock (_sync)
        {
            if (!_inGame && _request != null && File.Exists(_request)) return Task.CompletedTask;
            _baseMedia = !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
            _baseFallbackLabel = fallbackLabel ?? "";
            _textBackgroundMedia = !string.IsNullOrWhiteSpace(textBackgroundPath) && File.Exists(textBackgroundPath)
                ? textBackgroundPath
                : path;
        }
        return RenderTopAsync(cancellationToken);
    }

    public Task SetPersistentTextAsync(string owner, string text, int priority, CancellationToken cancellationToken = default, string? rotationGroup = null, string? detailColor = null, int rotationDurationMs = 4000, bool focusOnChange = false)
    {
        if (!_config.DmdEnabled || _externalControl) return Task.CompletedTask;
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                _persistent.Remove(owner);
                if (string.Equals(_focusedOwner, owner, StringComparison.OrdinalIgnoreCase)) _focusedOwner = null;
            }
            else
            {
                var now = DateTime.UtcNow;
                var changed = !_persistent.TryGetValue(owner, out var previous) || !string.Equals(previous.Text, text, StringComparison.Ordinal);
                var groupCountBefore = CountRotationGroup(rotationGroup);
                _persistent[owner] = new PersistentContent(owner, text, priority, now, rotationGroup, detailColor, Math.Max(250, rotationDurationMs));
                if (groupCountBefore < 2 && CountRotationGroup(rotationGroup) >= 2)
                    _rotationStartedAt = now;
                if (changed && focusOnChange && !string.Equals(_displayedPersistentOwner, owner, StringComparison.OrdinalIgnoreCase))
                {
                    var focusDuration = TimeSpan.FromMilliseconds(_config.DmdMinimumBlockDisplayMs);
                    var cooldown = TimeSpan.FromMilliseconds(Math.Max(6000, _config.DmdMinimumBlockDisplayMs * 2));
                    if (!_lastFocusByOwner.TryGetValue(owner, out var lastFocus) || now - lastFocus >= cooldown)
                    {
                        _focusedOwner = owner;
                        _focusedUntil = now + focusDuration;
                        _lastFocusByOwner[owner] = now;
                    }
                }
            }
        }
        return RenderTopAsync(cancellationToken);
    }

    public void SetStatusBadges(IReadOnlyList<string> badgePaths)
    {
        lock (_sync)
        {
            _statusBadges.Clear();
            _statusBadges.AddRange(badgePaths
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2));
        }
        _ = RenderTopAsync(_lifetime.Token);
    }

    public Task ShowNotificationAsync(string owner, string title, string detail, string? badgePath, int durationMs, int priority, CancellationToken cancellationToken = default)
    {
        if (!_config.DmdEnabled || _stopped || _attractActive || _resuming || _externalControl || cancellationToken.IsCancellationRequested) return Task.CompletedTask;
        return _notifications.Writer.WriteAsync(new Notification(owner, title, detail, badgePath, Math.Max(250, durationMs), priority), cancellationToken).AsTask();
    }

    public void ClearOwner(string owner)
    {
        lock (_sync) _persistent.Remove(owner);
        _ = RenderTopAsync(_lifetime.Token);
    }

    private int _layoutRenderBusy;

    public void SetLayoutFrame(byte[] pixels)
    {
        if (_externalControl || _attractActive) return;
        lock (_sync) _layoutFrame = pixels.Length == 0 ? null : pixels.ToArray();
        // latest-wins, single render in flight: high-frequency pushes (lighting
        // mirror) must never pile up concurrent renders on the native device
        if (Interlocked.CompareExchange(ref _layoutRenderBusy, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try { await RenderTopAsync(_lifetime.Token); }
            catch (Exception ex) { _logger.LogDebug(ex, "Layout frame render failed"); }
            finally { Volatile.Write(ref _layoutRenderBusy, 0); }
        });
    }

    private volatile bool _pinball;
    private bool _externalAttractSession;
    private volatile bool _inGame;
    private volatile bool _attractActive;
    private string? _slide;
    private int _ownershipVersion;
    private Task? _animation;
    private string? _request;

    public void SetGameRunning(bool running)
    {
        if (!_config.DmdEnabled) return;
        lock (_nativeRenderSync)
        {
            _inGame = running;
            if (running && _attractActive) ApplyAttract(false, null);
            if (running || _stopped) return;
            lock (_sync)
            {
                _layoutFrame = null;
                _displayedMediaKey = null;
            }
            // ES may never re-select the same ROM after game-end.
            StopOwnedPlayback();
            _ = RenderTopAsync(_lifetime.Token);
        }
    }

    private async Task WatchAttractAsync(DmdAttract options, string request, CancellationToken token)
    {
        var ready = request + ".ready";
        string[] files = [];
        int index = 0;
        long next = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    bool requested = File.Exists(request) && !_inGame;
                    if (!requested)
                    {
                        if (_attractActive) ApplyAttract(false, null);
                        if (File.Exists(ready)) File.Delete(ready);
                        next = 0;
                        index = 0;
                        files = [];
                    }
                    else if (options.External)
                    {
                        if (!_attractActive) ApplyAttract(true, null);
                        if (_attractActive && !_pinball && !File.Exists(ready))
                            File.WriteAllText(ready, "released");
                    }
                    else if (Environment.TickCount64 >= next)
                    {
                        if (index >= files.Length)
                        {
                            files = options.Playlist(_config.BaseDirectory);
                            index = 0;
                        }
                        if (files.Length > 0) ApplyAttract(true, files[index++]);
                        else if (_attractActive) ApplyAttract(false, null);
                        next = Environment.TickCount64 + (files.Length == 0 ? 2000 : 1000L * options.Seconds);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    _logger.LogWarning(ex, "DMD attract path unavailable");
                    ApplyAttract(false, null);
                    await Task.Delay(2000, token);
                }
                await Task.Delay(80, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void ApplyAttract(bool active, string? slide)
    {
        lock (_nativeRenderSync)
        {
            if (_stopped || (active && (_inGame || _pinball))) return;
            _attractActive = active;
            _slide = slide;
            lock (_sync) _displayedMediaKey = null;
            UpdateOwnership();
            if (!_externalControl && !_resuming) _ = RenderTopAsync(_lifetime.Token);
        }
    }

    public void SetExternalControl(bool active)
    {
        lock (_nativeRenderSync)
        {
            _pinball = active;
            UpdateOwnership();
        }
    }

    private volatile bool _resuming;

    private void UpdateOwnership()
    {
        bool externalAttract = _attractActive && _slide == null;
        if (externalAttract) _externalAttractSession = true;
        bool active = DmdAttract.ReleasePanel(_pinball, externalAttract);
        if (_stopped || _externalControl == active) return;
        _externalControl = active;
        int version = ++_ownershipVersion;
        _resuming = !active;
        if (active)
        {
            _logger.LogInformation("DMD external control enabled; releasing private DMD device.");
            StopOwnedPlayback(reopenNative: false);
            ClearPhysicalDmd();
            CloseNative();
            lock (_sync)
            {
                _layoutFrame = null;
                _displayedMediaKey = null;
            }
            return;
        }
        bool fromAttract = _externalAttractSession;
        _externalAttractSession = false;
        _ = ResumePrivateDmdAsync(version, fromAttract, _lifetime.Token);
    }

    private async Task ResumePrivateDmdAsync(int version, bool avoidReset, CancellationToken token)
    {
        try
        {
            // Let the external reader close COM. Never reset a panel another process may still own.
            var delays = avoidReset ? new[] { 250, 500, 1000, 2000, 3000 } : new[] { 2000, 3000 };
            foreach (int delay in delays)
            {
                await Task.Delay(delay, token);
                lock (_nativeRenderSync)
                {
                    if (version != _ownershipVersion || _stopped || _externalControl) return;
                    if (_wrapper.IsLoaded && !_nativeOpen && _wrapper.Open() < 0)
                    {
                        // Retain the original pinball recovery sequence.
                        if (!avoidReset && delay == 2000)
                            _wrapper.HwReset(string.IsNullOrWhiteSpace(_config.ZeDmdPort) ? null : _config.ZeDmdPort);
                        continue;
                    }
                    _nativeOpen = _wrapper.IsLoaded;
                    lock (_sync) _displayedMediaKey = null;
                    _resuming = false;
                    _ = RenderTopAsync(token);
                    return;
                }
            }
            _logger.LogWarning("DMD reopen failed after external control.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (_nativeRenderSync)
                if (version == _ownershipVersion) _resuming = false;
        }
    }

    private async Task RunNotificationsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in _notifications.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    lock (_nativeRenderSync)
                    {
                        if (_stopped || _externalControl || _attractActive || _resuming) continue;
                        StopOwnedPlayback();
                        string? background;
                        string[] statusBadges;
                        lock (_sync)
                        {
                            _notificationActive = true;
                            _displayedMediaKey = null;
                            background = _textBackgroundMedia;
                            statusBadges = _statusBadges.ToArray();
                        }
                        if (_nativeOpen)
                            RenderPixels(_renderer.RenderText(item.Title, item.Detail, item.BadgePath, _config.DmdWidth, _config.DmdHeight, background, statusBadges));
                    }
                    await Task.Delay(item.DurationMs, cancellationToken);
                }
                finally
                {
                    lock (_sync) _notificationActive = false;
                }
                await RenderTopAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    /// <summary>Lot A: renders the latest base-media state off the WS selection thread.
    /// Bounded to one in-flight signal (latest-wins), so a slow ZeDMD or a many-frame
    /// GIF decode never delays the next selection; only the most recent state renders.</summary>
    private async Task RunMediaPipelineAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var _ in _mediaPipeline.Reader.ReadAllAsync(cancellationToken))
            {
                try { await RenderTopAsync(cancellationToken, inlineMedia: true); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
                catch (Exception ex) { _logger.LogDebug(ex, "DMD media pipeline render failed"); }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void SignalMediaPipeline() => _mediaPipeline.Writer.TryWrite(Interlocked.Increment(ref _mediaSignal));

    // Lot A: identity of the base media on the panel, for dedup (path + size + mtime).
    private static string? MediaKey(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : null;
        }
        catch { return null; }
    }

    private Task RenderTopAsync(CancellationToken cancellationToken, bool inlineMedia = false)
    {
        if (!inlineMedia && _config.DmdAsyncMediaPipeline)
        {
            if (!Monitor.TryEnter(_nativeRenderSync))
            {
                SignalMediaPipeline();
                return Task.CompletedTask;
            }
            try { return RenderCurrent(cancellationToken, false); }
            finally { Monitor.Exit(_nativeRenderSync); }
        }
        lock (_nativeRenderSync) return RenderCurrent(cancellationToken, inlineMedia);
    }

    private Task RenderCurrent(CancellationToken cancellationToken, bool inlineMedia)
    {
        if (!_config.DmdEnabled || _stopped || _resuming || _externalControl || cancellationToken.IsCancellationRequested) return Task.CompletedTask;
        PersistentContent? content;
        string? media;
        string? fallbackLabel;
        string? textBackground;
        string[] statusBadges;
        byte[]? layout;
        TimeSpan defer = TimeSpan.Zero;
        lock (_sync)
        {
            if (_notificationActive && _slide == null) return Task.CompletedTask;
            var now = DateTime.UtcNow;
            content = _slide == null ? SelectPersistentContent(now) : null;
            media = _slide ?? _baseMedia;
            fallbackLabel = _baseFallbackLabel;
            textBackground = _textBackgroundMedia;
            statusBadges = _statusBadges.ToArray();
            layout = _slide == null ? _layoutFrame : null;
            if (content != null &&
                !string.IsNullOrWhiteSpace(_displayedPersistentOwner) &&
                !string.Equals(_displayedPersistentOwner, content.Owner, StringComparison.OrdinalIgnoreCase))
            {
                var elapsed = now - _displayedPersistentSince;
                var minimumBlockDisplay = TimeSpan.FromMilliseconds(_config.DmdMinimumBlockDisplayMs);
                if (elapsed < minimumBlockDisplay) defer = minimumBlockDisplay - elapsed;
            }

            if (content != null && defer == TimeSpan.Zero &&
                !string.Equals(_displayedPersistentOwner, content.Owner, StringComparison.OrdinalIgnoreCase))
            {
                _displayedPersistentOwner = content.Owner;
                _displayedPersistentSince = now;
            }
        }
        if (defer > TimeSpan.Zero)
        {
            ScheduleDeferredRender(defer);
            return Task.CompletedTask;
        }
        if (content != null)
        {
            StopOwnedPlayback();
            lock (_sync) _displayedMediaKey = null;
            if (_nativeOpen)
                RenderPixels(_renderer.RenderText(content.Owner, content.Text, null, _config.DmdWidth, _config.DmdHeight, textBackground, statusBadges, content.DetailColor));
            return Task.CompletedTask;
        }
        lock (_sync) _displayedPersistentOwner = null;
        if (layout is { Length: > 0 })
        {
            StopOwnedPlayback();
            lock (_sync) _displayedMediaKey = null;
            RenderPixels(layout);
            return Task.CompletedTask;
        }
        if (string.IsNullOrWhiteSpace(media) && fallbackLabel == null) return Task.CompletedTask;
        // Lot A: hand the (potentially slow) base-media decode to the DMD worker,
        // unless we ARE that worker (inlineMedia) or the async pipeline is disabled.
        if (_config.DmdAsyncMediaPipeline && !inlineMedia)
        {
            SignalMediaPipeline();
            return Task.CompletedTask;
        }
        return RenderMediaAsync(media, fallbackLabel, cancellationToken);
    }

    private async Task RunPersistentRotationAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(RotationPollInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                bool shouldRender;
                lock (_sync)
                {
                    var selected = SelectPersistentContent(DateTime.UtcNow);
                    shouldRender = selected != null &&
                                   !string.Equals(selected.Owner, _displayedPersistentOwner, StringComparison.OrdinalIgnoreCase);
                }
                if (shouldRender) await RenderTopAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private PersistentContent? SelectPersistentContent(DateTime now)
    {
        if (!string.IsNullOrWhiteSpace(_focusedOwner))
        {
            if (now < _focusedUntil && _persistent.TryGetValue(_focusedOwner, out var focused)) return focused;
            _focusedOwner = null;
        }
        var candidates = new List<(PersistentContent Content, int EffectivePriority)>();
        candidates.AddRange(_persistent.Values
            .Where(item => string.IsNullOrWhiteSpace(item.RotationGroup))
            .Select(item => (item, item.Priority)));

        foreach (var group in _persistent.Values
                     .Where(item => !string.IsNullOrWhiteSpace(item.RotationGroup))
                     .GroupBy(item => item.RotationGroup!, StringComparer.OrdinalIgnoreCase))
        {
            var items = group.OrderBy(RotationOrder).ThenBy(item => item.Owner, StringComparer.OrdinalIgnoreCase).ToList();
            var totalMs = items.Sum(RotationDurationMs);
            var cursor = Math.Max(0, (now - _rotationStartedAt).TotalMilliseconds) % totalMs;
            var selected = items[0];
            foreach (var item in items)
            {
                selected = item;
                var duration = RotationDurationMs(item);
                if (cursor < duration) break;
                cursor -= duration;
            }
            candidates.Add((selected, items.Max(item => item.Priority)));
        }

        return candidates
            .OrderByDescending(item => item.EffectivePriority)
            .ThenByDescending(item => item.Content.UpdatedAt)
            .Select(item => item.Content)
            .FirstOrDefault();
    }

    private int CountRotationGroup(string? group)
        => string.IsNullOrWhiteSpace(group)
            ? 0
            : _persistent.Values.Count(item => string.Equals(item.RotationGroup, group, StringComparison.OrdinalIgnoreCase));

    private void ScheduleDeferredRender(TimeSpan delay)
    {
        lock (_sync)
        {
            if (_deferredRenderTask is { IsCompleted: false }) return;
            _deferredRenderTask = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay, _lifetime.Token);
                    lock (_sync) _deferredRenderTask = null;
                    await RenderTopAsync(_lifetime.Token);
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            }, _lifetime.Token);
        }
    }

    private static int RotationOrder(PersistentContent item)
        => item.Owner.StartsWith("LIVE SCORE", StringComparison.OrdinalIgnoreCase) ? 0
            : item.Owner.StartsWith("RETROACHIEVEMENTS", StringComparison.OrdinalIgnoreCase) ? 1
            : item.Owner.StartsWith("LIVE TIMER", StringComparison.OrdinalIgnoreCase) ? 2
            : 3;

    private static int RotationDurationMs(PersistentContent item) => item.RotationDurationMs;

    private Task RenderMediaAsync(string? path, string? fallbackLabel, CancellationToken cancellationToken)
    {
        var key = string.IsNullOrWhiteSpace(path) ? "text:" + fallbackLabel : MediaKey(path) + "|" + fallbackLabel;
        // Lot A: skip a redundant decode/native render when the exact same base media
        // (path + size + mtime) is already on the panel.
        if (_config.DmdAsyncMediaPipeline && key != null)
        {
            lock (_sync)
                if (DmdAttract.CanReuse(_displayedMediaKey, key,
                    string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase),
                    _animation is { IsCompleted: false } && _mediaCancellation is { IsCancellationRequested: false }))
                    return Task.CompletedTask;
        }
        StopOwnedPlayback();
        if (string.IsNullOrWhiteSpace(path))
        {
            RenderFallback(fallbackLabel, key);
            return Task.CompletedTask;
        }
        var extension = Path.GetExtension(path);
        if (VideoExtensions.Contains(extension))
        {
            if (StartOwnedDmdExt(path))
                lock (_sync) _displayedMediaKey = key;
            else RenderFallback(fallbackLabel, key);
            return Task.CompletedTask;
        }
        // no native panel connected: RenderPixels drops every frame, so decoding
        // images/animations here would only burn CPU on the hot selection path
        if (!_nativeOpen) return Task.CompletedTask;
        if (extension.Equals(".gif", StringComparison.OrdinalIgnoreCase))
        {
            var frames = _renderer.RenderAnimation(path, _config.DmdWidth, _config.DmdHeight);
            if (frames.Count == 0)
            {
                RenderFallback(fallbackLabel, key);
                return Task.CompletedTask;
            }
            _mediaCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var token = _mediaCancellation.Token;
            _animation = Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                        foreach (var frame in frames)
                        {
                            lock (_nativeRenderSync)
                            {
                                token.ThrowIfCancellationRequested();
                                if (!RenderPixels(frame.Pixels)) return;
                            }
                            await Task.Delay(frame.DelayMs, token);
                        }
                }
                catch (OperationCanceledException) { }
            }, token);
            lock (_sync) _displayedMediaKey = key;
            return Task.CompletedTask;
        }
        var pixels = _renderer.RenderImage(path, _config.DmdWidth, _config.DmdHeight);
        if (pixels.Length == 0) RenderFallback(fallbackLabel, key);
        else
        {
            if (RenderPixels(pixels))
                lock (_sync) _displayedMediaKey = key;
        }
        return Task.CompletedTask;
    }

    private void RenderFallback(string? label, string? key)
    {
        if (!_nativeOpen) return;
        if (RenderPixels(_renderer.RenderEntryName(label ?? "", _config.DmdWidth, _config.DmdHeight)))
            lock (_sync) _displayedMediaKey = key;
    }

    private readonly object _nativeRenderSync = new();
    private readonly MarqueeManager.Compositions.Core.Policy.DmdRetryBudget _retryBudget = new();

    private bool RenderPixels(byte[] pixels)
    {
        lock (_nativeRenderSync)
        {
            if (_externalControl || _stopped || pixels.Length == 0 || !_wrapper.IsLoaded || !_nativeOpen) return false;
            try
            {
                _wrapper.Render((ushort)_config.DmdWidth, (ushort)_config.DmdHeight, pixels);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "DMD frame rendering failed on {Port}", _activePort ?? "?");
                lock (_sync) _displayedMediaKey = null;
                if (!IsUsbZeDmd || _ownedDmdExt != null) return false;
                if (!_retryBudget.TryStart(Environment.TickCount64))
                {
                    _logger.LogWarning("ZeDMD recovery rate limited; leaving port open for next selection.");
                    return false;
                }
                // The COM port can remain present after an I/O failure. Reuse
                // the versioned resume path so an external handoff takes priority.
                StopOwnedPlayback(reopenNative: false);
                CloseNative();
                _resuming = true;
                _ = ResumePrivateDmdAsync(++_ownershipVersion, true, _lifetime.Token);
                return false;
            }
        }
    }

    private bool StartOwnedDmdExt(string path)
    {
        if (!File.Exists(_config.DmdExePath))
        {
            _logger.LogWarning("Private dmdext executable unavailable for {Path}", path);
            return false;
        }
        try
        {
            CloseNative();
            var info = new ProcessStartInfo
            {
                FileName = _config.DmdExePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(_config.DmdExePath) ?? _config.BaseDirectory
            };
            info.ArgumentList.Add("play");
            info.ArgumentList.Add("-f");
            info.ArgumentList.Add(path);
            info.ArgumentList.Add("-d");
            info.ArgumentList.Add(_config.DmdModel);
            _ownedDmdExt = Process.Start(info);
            if (_ownedDmdExt != null) return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unable to start private dmdext for {Path}", path);
        }
        if (!_externalControl && _wrapper.IsLoaded && !_nativeOpen) _nativeOpen = _wrapper.Open() >= 0;
        return false;
    }

    private void StopOwnedPlayback(bool reopenNative = true)
    {
        _animation = null;
        _mediaCancellation?.Cancel();
        _mediaCancellation?.Dispose();
        _mediaCancellation = null;
        var process = _ownedDmdExt;
        _ownedDmdExt = null;
        if (process != null)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) { _logger.LogDebug(ex, "Unable to stop owned dmdext process"); }
            process.Dispose();
            if (reopenNative && !_externalControl && _wrapper.IsLoaded)
            {
                var opened = _wrapper.Open();
                _nativeOpen = opened >= 0;
            }
        }
    }

    public void Stop()
    {
        lock (_nativeRenderSync) StopLocked();
    }

    private void StopLocked()
    {
        if (_stopped) return;
        _stopped = true;
        if (_request != null)
        {
            try { File.Delete(_request + ".ready"); }
            catch (Exception ex) { _logger.LogDebug(ex, "Unable to clear external DMD marker"); }
        }
        _lifetime.Cancel();
        StopOwnedPlayback(reopenNative: false);
        ClearPhysicalDmd();
        CloseNative();
        _logger.LogInformation("Private DMD stack stopped.");
    }

    private void CloseNative()
    {
        if (!_wrapper.IsLoaded || !_nativeOpen) return;
        _wrapper.Close();
        _nativeOpen = false;
    }

    private void ClearPhysicalDmd()
    {
        if (!_wrapper.IsLoaded || !_nativeOpen) return;
        try
        {
            var pixels = new byte[Math.Max(1, _config.DmdWidth * _config.DmdHeight * 3)];
            _wrapper.Render((ushort)_config.DmdWidth, (ushort)_config.DmdHeight, pixels);
            _logger.LogInformation("DMD clear frame sent before shutdown.");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Unable to send DMD clear frame before shutdown.");
        }
    }

    public void Dispose()
    {
        Stop();
        _lifetime.Dispose();
        _wrapper.Dispose();
    }

    private sealed record PersistentContent(string Owner, string Text, int Priority, DateTime UpdatedAt, string? RotationGroup, string? DetailColor, int RotationDurationMs);
    private sealed record Notification(string Owner, string Title, string Detail, string? BadgePath, int DurationMs, int Priority);
}
