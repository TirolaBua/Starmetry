using System.Collections.Concurrent;
using System.Collections.Immutable;
using ScTelemetrie.Core.Catalog;
using ScTelemetrie.Core.Channels;
using ScTelemetrie.Core.Protocol;
using ScTelemetrie.Core.Recording;
using ScTelemetrie.Core.Schema;
using ScTelemetrie.Core.Settings;

namespace ScTelemetrie.Web.Services;

public enum LinkState
{
    NoChannel,
    LoadingSchema,
    Connecting,
    Streaming,
    Waiting,
    Error,
}

public sealed record GameEventEntry(DateTime TimeUtc, string Type);

/// <summary>
/// Central connection to the game (one for all browsers). Runs as a background service:
/// pick a channel → load/extract the schema → stream → reconnect when the stream breaks.
/// The pages only read the state and throttle their own updates.
/// </summary>
public sealed class TelemetryHub : BackgroundService
{
    private readonly SettingsStore _settings;
    private readonly SchemaCache _schemas;
    private readonly BuildChangeTracker _changes;
    private readonly ILogger<TelemetryHub> _log;
    private readonly ConcurrentDictionary<Guid, (string Action, DateTime IssuedUtc)> _confirmations = new();
    private CancellationTokenSource _restart = new();
    private TelemetryClient? _client;
    private long _version;

    private int _framesThisSecond;
    private DateTime _fpsWindowStart = DateTime.UtcNow;

    private readonly PlayerContextTracker _context = new();

    private readonly string _recordingsDir;
    private FrameRecorder? _recorder;

    public TelemetryHub(SettingsStore settings, SchemaCache schemas, BuildChangeTracker changes, ScTelemetrie.Core.Install.AppPaths paths, ILogger<TelemetryHub> log)
    {
        _settings = settings;
        _schemas = schemas;
        _changes = changes;
        _log = log;
        _recordingsDir = paths.RecordingsDir;
        Channels = ChannelScanner.Scan(settings.Current.ScRoot);
        settings.Changed += _ => { Rescan(); Restart(); };
    }

    public LinkState State { get; private set; } = LinkState.NoChannel;
    public string StatusMessage { get; private set; } = "";
    public IReadOnlyList<GameChannel> Channels { get; private set; }
    public GameChannel? Channel { get; private set; }
    public TelemetrySchema? Schema { get; private set; }
    public int Port { get; private set; }
    public string PortSource { get; private set; } = "";
    public string Endpoint => Channel is null ? "" : $"{_settings.Current.GameHost}:{Port}";

    public ImmutableDictionary<string, object> Snapshot { get; private set; } = ImmutableDictionary<string, object>.Empty;
    public ImmutableHashSet<string> SnapshotMessages { get; private set; } = ImmutableHashSet<string>.Empty;
    public ImmutableDictionary<string, object> SnapshotUnknown { get; private set; } = ImmutableDictionary<string, object>.Empty;
    public ImmutableList<GameEventEntry> Events { get; private set; } = ImmutableList<GameEventEntry>.Empty;
    public DateTime? LastFrameUtc { get; private set; }
    public double FramesPerSecond { get; private set; }
    public long FrameCount { get; private set; }

    /// <summary>On foot, EVA or in a ship – smoothed, see <see cref="PlayerContextTracker"/>.</summary>
    public PlayerContext Context => _context.Current;

    /// <summary>The stream is running and the game sends player data (character logged in).</summary>
    public bool CharacterConnected => State == LinkState.Streaming && SnapshotMessages.Contains("actor");

    /// <summary>Ship mode, but the vehicle part is still missing (e.g. Liberator: arrives a few seconds later).</summary>
    public bool WaitingForVehicle => _context.WaitingForVehicle;

    /// <summary>Raised for every frame that reports a hit, see <see cref="HitAlert"/>.</summary>
    public event Action? HitFrame;

    /// <summary>Channel whose StarCitizen.exe is running right now (null = none detected).</summary>
    public GameChannel? RunningChannel { get; private set; }

    /// <summary>true/false = game is running/not running; null = detection not possible on this system.</summary>
    public bool? GameRunning { get; private set; }

    public bool AutoChannel => _settings.Current.AutoChannel;

    public IReadOnlyList<TriggerableAction> Actions { get; private set; } = [];

    /// <summary>
    /// Last command per door button (key → true = open/unlocked), shared by all devices.
    /// Used where the game sends no state (ports). Lost on restart.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, bool> LastCommanded { get; } = new();
    public string ActionsMessage { get; private set; } = "";

    /// <summary>Increases with every change; pages compare it in their timer.</summary>
    public long Version => Interlocked.Read(ref _version);

    private void Bump() => Interlocked.Increment(ref _version);

    public void Rescan()
    {
        Channels = ChannelScanner.Scan(_settings.Current.ScRoot);
        Bump();
    }

    public void Restart()
    {
        var old = Interlocked.Exchange(ref _restart, new CancellationTokenSource());
        old.Cancel();
        old.Dispose();
    }

    /// <summary>Picks a channel by hand – turns automatic selection off.</summary>
    public void SelectChannel(string name) => _settings.Update(s =>
    {
        s.ActiveChannel = name;
        s.AutoChannel = false;
    });

    public void SetAutoChannel(bool on) => _settings.Update(s => s.AutoChannel = on);

    public async Task ReextractAsync(GameChannel channel)
    {
        await _schemas.GetOrExtractAsync(channel, force: true);
        if (Channel?.BuildKey == channel.BuildKey) Restart();
    }

    // ---------- Changes since the last build ----------

    private readonly HashSet<string> _checkedBuilds = new(StringComparer.Ordinal);
    private int _scanningOthers;

    /// <summary>Comparison of the active build with the previous build of the same channel (null = none yet).</summary>
    public BuildChanges? Changes => Channel is { } c ? _changes.Get(c.BuildKey) : null;

    /// <summary>Switch "Highlight changes since last build" – for all devices.</summary>
    public bool HighlightChanges => _changes.Highlight;

    /// <summary>Highlight (block at the top of Raw data / Actions): switch on and there is something new.
    /// Depends only on the switch, not on "Mark as seen".</summary>
    public bool ShowChanges => HighlightChanges && Changes is { HasChanges: true };

    /// <summary>Dot in the menu and note in the message log: like <see cref="ShowChanges"/>, but only until "Mark as seen".</summary>
    public bool ChangesUnseen => ShowChanges && Changes is { SeenUtc: null };

    public void SetHighlightChanges(bool on)
    {
        _changes.SetHighlight(on);
        Bump();
    }

    public void MarkChangesSeen()
    {
        if (Channel is { } c) _changes.MarkSeen(c.BuildKey);
        Bump();
    }

    private void EnsureChanges(GameChannel channel, TelemetrySchema schema)
    {
        try
        {
            var before = _changes.Get(channel.BuildKey);
            var c = _changes.EnsureSchema(channel.BuildKey, schema);
            if (before is null && c is { HasChanges: true })
                _log.LogInformation("New build {Build} (base {Base}): {Fields} new fields, {Enums} enums",
                    channel.BuildKey, c.BaseBuildKey, c.Schema.AddedLeafCount, c.Schema.Enums.Count);
            Bump();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Build comparison {Build}", channel.BuildKey);
        }
    }

    /// <summary>
    /// Reads and compares new builds of the inactive channels in the background,
    /// so that e.g. a LIVE patch is also noticed while PTU is active.
    /// </summary>
    private async Task CheckOtherChannelsAsync(IReadOnlyList<GameChannel> channels, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _scanningOthers, 1) == 1) return;
        try
        {
            foreach (var c in channels)
            {
                if (ct.IsCancellationRequested) return;
                lock (_checkedBuilds)
                    if (!_checkedBuilds.Add(c.BuildKey)) continue;
                try
                {
                    var schema = await _schemas.GetOrExtractAsync(c, ct: ct);
                    EnsureChanges(c, schema);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _log.LogDebug(ex, "Schema for {Build} not readable", c.BuildKey);
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _scanningOthers, 0);
        }
    }

    // ---------- Actions ----------

    /// <summary>First step for dangerous actions: a confirmation token, valid for 10 s.</summary>
    public Guid RequestConfirmation(string action)
    {
        var now = DateTime.UtcNow;
        foreach (var (k, v) in _confirmations)
            if (now - v.IssuedUtc > TimeSpan.FromSeconds(10)) _confirmations.TryRemove(k, out _);
        var id = Guid.NewGuid();
        _confirmations[id] = (action, now);
        return id;
    }

    public async Task<TriggerResult> TriggerAsync(string action, uint? holdMs = null, Guid? confirmation = null)
    {
        if (UiCatalog.IsDangerous(action))
        {
            // Server-side check – independent of what the UI shows.
            if (confirmation is not { } id || !_confirmations.TryRemove(id, out var c)
                || c.Action != action || DateTime.UtcNow - c.IssuedUtc > TimeSpan.FromSeconds(10))
                return new TriggerResult("CONFIRMATION_REQUIRED", "Dangerous action – please confirm.");
        }

        var client = _client;
        if (client is null || Schema is null) return new TriggerResult("NOT_CONNECTED", "Not connected to the game.");
        if (!Schema.CanTrigger) return new TriggerResult("NOT_SUPPORTED", "This build cannot trigger actions.");
        try
        {
            var r = await client.TriggerAsync(action, holdMs);
            _recorder?.AddTriggered(action, r.Status, r.Message);
            _log.LogInformation("Action {Action} → {Status} {Message}", action, r.Status, r.Message);
            return r;
        }
        catch (Exception ex)
        {
            return new TriggerResult("ERROR", ex.Message);
        }
    }

    public async Task RefreshActionsAsync()
    {
        var client = _client;
        if (client is null || Schema is not { CanListActions: true })
        {
            Actions = [];
            ActionsMessage = Schema is null ? "No schema loaded." : "This build does not support ListTriggerableActions.";
            Bump();
            return;
        }
        try
        {
            Actions = await client.ListActionsAsync();
            _recorder?.UpdateActions(Actions);
            if (Channel is { } ch && Schema is { } sc && Actions.Count > 0)
            {
                try { _changes.RecordActions(ch.BuildKey, sc, Actions); }
                catch (Exception ex) { _log.LogWarning(ex, "Saving the action list"); }
            }
            ActionsMessage = Actions.Count == 0
                ? "The game reports no actions (server.game.telemetry.trigger.actions.enabled = 1?)."
                : "";
        }
        catch (Exception ex)
        {
            ActionsMessage = "Request failed: " + ex.Message;
        }
        Bump();
    }

    // ---------- Recording ----------

    public FrameRecorder? Recorder => _recorder;

    /// <summary>Starts a recording; limit = null runs until StopRecording.</summary>
    public FrameRecorder StartRecording(TimeSpan? limit, string note)
    {
        var channel = Channel ?? throw new InvalidOperationException("No active channel.");
        StopRecording();
        var meta = new RecordingMeta
        {
            Channel = channel.Name,
            BuildKey = channel.BuildKey,
            Branch = channel.Manifest?.Branch ?? "",
            ChangeNum = channel.Manifest?.ChangeNum ?? "",
            SchemaFile = Path.GetFileName(_schemas.PathFor(channel)),
            Endpoint = Endpoint,
            Note = note,
            Actions = Actions.Select(a => new RecordedAction(a.Name, a.Category, a.Holdable)).ToList(),
        };
        var rec = new FrameRecorder(_recordingsDir, meta, limit);
        // copy the schema too, so the recording can be analysed on its own
        try
        {
            var desc = _schemas.PathFor(channel);
            if (File.Exists(desc)) File.Copy(desc, Path.Combine(rec.Directory, "schema.desc"), overwrite: true);
        }
        catch (IOException) { }
        _recorder = rec;
        _log.LogInformation("Recording started: {Dir}", rec.Directory);
        Bump();
        return rec;
    }

    public void StopRecording()
    {
        var rec = Interlocked.Exchange(ref _recorder, null);
        if (rec is null) return;
        rec.Dispose();
        LastRecordingDirectory = rec.Directory;
        _log.LogInformation("Recording finished: {Dir}, {Frames} frames", rec.Directory, rec.Frames);
        Bump();
    }

    public void AddMarker(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _recorder?.AddMarker(text.Trim());
        Bump();
    }

    public string? LastRecordingDirectory { get; private set; }

    public IReadOnlyList<DirectoryInfo> ListRecordings()
    {
        try
        {
            if (!Directory.Exists(_recordingsDir)) return [];
            return new DirectoryInfo(_recordingsDir).GetDirectories()
                .OrderByDescending(d => d.Name, StringComparer.Ordinal).Take(20).ToList();
        }
        catch (IOException)
        {
            return [];
        }
    }

    private void Record(DateTime now, byte[] raw, DecodedMessage frame)
    {
        var rec = _recorder;
        if (rec is null) return;
        try
        {
            rec.Write(now, raw, frame);
            if (rec.LimitReached) StopRecording();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Recording aborted");
            StopRecording();
        }
    }

    public override void Dispose()
    {
        StopRecording();
        base.Dispose();
    }

    // ---------- Hintergrundschleife ----------

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Run(_changes.Backfill, stoppingToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Catching up on the build comparison"); }
        _ = WatchRunningGameAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _restart.Token);
            var ct = linked.Token;
            try
            {
                await RunOnceAsync(ct);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // restart requested (channel change, settings)
                continue;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Grpc.Core.RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.Cancelled && ct.IsCancellationRequested)
            {
                // gRPC reports our own cancellation as RpcException – that is a restart or shutdown, not an error
                if (stoppingToken.IsCancellationRequested) break;
                continue;
            }
            catch (Grpc.Core.RpcException ex) when (ex.StatusCode is Grpc.Core.StatusCode.Unauthenticated or Grpc.Core.StatusCode.PermissionDenied)
            {
                // 5.0 RC1+: the game checks "authorization: Bearer <passphrase>"
                SetState(LinkState.Error, _client?.SendsPassphrase == true
                    ? "The game rejected the passphrase. If you made a new one in the game (Regenerate), exit the game once so it saves it, then start it again."
                    : "No passphrase found. In the game, turn on Game Telemetry (Options › Comms, FOIP, VR & Head Tracking), then exit the game once so it saves the passphrase.");
                _log.LogWarning("Telemetry rejected: {Status} {Detail}", ex.StatusCode, ex.Status.Detail);
            }
            catch (Exception ex)
            {
                SetState(LinkState.Error, ex.Message);
                _log.LogWarning(ex, "Telemetry loop");
            }
            finally
            {
                _client?.Dispose();
                _client = null;
            }

            try { await Task.Delay(TimeSpan.FromSeconds(3), ct); }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// Checks every 3 s which StarCitizen.exe is running. With automatic selection it reconnects
    /// when the channel changes; the detected channel is saved as the active channel.
    /// </summary>
    private async Task WatchRunningGameAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        do
        {
            try
            {
                var channels = ChannelScanner.Scan(_settings.Current.ScRoot);
                var running = RunningGame.Detect(channels);
                var anyRunning = running is not null || RunningGame.IsAnyRunning();
                var changed = running?.Name != RunningChannel?.Name || GameRunning != anyRunning;
                RunningChannel = running;
                GameRunning = anyRunning;
                if (changed) Bump();
                _ = CheckOtherChannelsAsync(channels, ct);

                var settings = _settings.Current;
                if (settings.AutoChannel && running is not null
                    && !running.Name.Equals(Channel?.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _log.LogInformation("Running game detected: {Channel} – switching", running.Name);
                    // Update triggers a reconnect through Changed
                    _settings.Update(s => s.ActiveChannel = running.Name);
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Process detection");
            }
        }
        while (await SafeWait(timer, ct));
    }

    private static async Task<bool> SafeWait(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        var settings = _settings.Current;
        Channels = ChannelScanner.Scan(settings.ScRoot);
        var running = settings.AutoChannel ? RunningGame.Detect(Channels) : null;
        var channel = running
                      ?? Channels.FirstOrDefault(c => c.Name.Equals(settings.ActiveChannel, StringComparison.OrdinalIgnoreCase))
                      ?? Channels.FirstOrDefault();

        if (channel is null)
        {
            Channel = null;
            Schema = null;
            SetState(LinkState.NoChannel, $"No channel found under {settings.ScRoot}.");
            await Task.Delay(Timeout.Infinite, ct);
            return;
        }

        if (Channel?.BuildKey != channel.BuildKey)
        {
            ClearSnapshot();
            Actions = [];
            ActionsMessage = "";
        }
        Channel = channel;

        SetState(LinkState.LoadingSchema, _schemas.IsCached(channel) ? "Loading schema …" : "Extracting schema from StarCitizen.exe …");
        Schema = await _schemas.GetOrExtractAsync(channel, ct: ct);
        EnsureChanges(channel, Schema);

        (Port, PortSource) = ResolvePort(channel, settings);

        if (!Schema.CanStream)
        {
            SetState(LinkState.Error, "This build has no TelemetryStream.");
            await Task.Delay(Timeout.Infinite, ct);
            return;
        }

        _client = new TelemetryClient(settings.GameHost, Port, Schema, TelemetrySetup.FindPassphrase(channel.Directory));
        SetState(LinkState.Connecting, $"Connecting to {Endpoint} …");

        var first = true;
        var responseType = Schema.StreamResponse!;
        await foreach (var raw in _client.StreamRawAsync(ct))
        {
            var now = DateTime.UtcNow;
            var frame = ProtoDecoder.Decode(responseType, raw);
            if (first)
            {
                first = false;
                SetState(LinkState.Streaming, "");
                _ = RefreshActionsAsync();
            }
            Record(now, raw, frame);
            Apply(frame);
        }

        SetState(LinkState.Waiting, "Stream ended – waiting for the game.");
    }

    private (int Port, string Source) ResolvePort(GameChannel channel, AppSettings settings)
    {
        if (settings.PortOverrides.TryGetValue(channel.Name, out var p) && p > 0) return (p, "settings");

        // only use Game.log if the game is running from this channel – otherwise it is from an old session
        if (RunningGame.Detect([channel]) is not null && GameLog.FindTelemetryEndpoint(channel.Directory) is { } ep)
            return (ep.Port, "Game.log");

        if (channel.LoadUserCfg().Port is { } cfgPort) return (cfgPort, "USER.cfg");
        return (AppSettings.DefaultGamePort, "default");
    }

    private void Apply(DecodedMessage frame)
    {
        // [assumption] every frame is a complete state (missing values = 0/false).
        // If the game turns out to send partial frames, merge them here per part (vehicle, actor …).
        Snapshot = frame.Values.ToImmutableDictionary(StringComparer.Ordinal);
        SnapshotMessages = frame.PresentMessages.ToImmutableHashSet(StringComparer.Ordinal);
        if (frame.Unknown.Count > 0)
            SnapshotUnknown = frame.Unknown.ToImmutableDictionary(StringComparer.Ordinal);

        var now = DateTime.UtcNow;
        _context.Update(now, SnapshotMessages.Contains("vehicle"),
            frame.Values.TryGetValue("actor.state.locomotion", out var loco) ? loco.ToString() : null,
            frame.Values.ContainsKey("actor.state.crew_role"));
        if (frame.Values.TryGetValue(HitAlert.Path, out var hit) && HitAlert.IsSet(hit)) HitFrame?.Invoke();

        foreach (var (k, v) in frame.Values)
        {
            if (k.StartsWith("events.events[", StringComparison.Ordinal) && k.EndsWith(".type", StringComparison.Ordinal))
                Events = Events.Insert(0, new GameEventEntry(now, v.ToString() ?? "")).Take(100).ToImmutableList();
        }

        LastFrameUtc = now;
        FrameCount++;
        _framesThisSecond++;
        var elapsed = now - _fpsWindowStart;
        if (elapsed >= TimeSpan.FromSeconds(1))
        {
            FramesPerSecond = _framesThisSecond / elapsed.TotalSeconds;
            _framesThisSecond = 0;
            _fpsWindowStart = now;
        }
        Bump();
    }

    private void ClearSnapshot()
    {
        Snapshot = ImmutableDictionary<string, object>.Empty;
        SnapshotMessages = ImmutableHashSet<string>.Empty;
        SnapshotUnknown = ImmutableDictionary<string, object>.Empty;
        _context.Reset();
        FramesPerSecond = 0;
        Bump();
    }

    private void SetState(LinkState state, string message)
    {
        if (state != LinkState.Streaming) FramesPerSecond = 0;
        State = state;
        StatusMessage = message;
        Bump();
    }
}
