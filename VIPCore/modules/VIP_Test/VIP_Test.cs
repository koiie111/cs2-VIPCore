using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Entities;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIP_Test;

public class VipTest : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Test";
    public override string ModuleVersion => "2.2.0";

    private const string Feature = "vip_test_count";
    private const int ClientSlotCount = 70;
    private const float JoinDelay = 5;
    private const float DatabaseRetryDelay = 15;

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private readonly Session?[] _sessions = new Session?[ClientSlotCount];
    private readonly Dictionary<ulong, Request> _pending = [];
    private readonly CancellationTokenSource _unloading = new();
    private IVipCoreApi _api = null!;
    private Config _config = null!;
    private LifetimeTrialStore _store = null!;
    private Task _ready = Task.CompletedTask;
    private bool _initialized;
    private bool _loaded;
    private int _serverId;
    private int _timeMode;

    // Identity of this object also identifies the connection within the current map.
    private sealed class Session(int slot, int userId)
    {
        public readonly int Slot = slot;
        public readonly int UserId = userId;
        public ulong? SteamId;
        public bool Checked;
        public bool WaitingForAuthorization;
        public bool RetryScheduled;
        public Timer? Timer;
        public double TimerDue;
        public double DeferredDue;
        public bool WaitingForCapacity;
        public Request? Pending;
    }

    private sealed class Request(Session session, ulong steamId, bool silent)
    {
        public readonly Session Session = session;
        public readonly ulong SteamId = steamId;
        public readonly bool Silent = silent;
        public Session? WaitingSession;
    }

    public override void Load(bool hotReload)
    {
        // Keep the retryable CSS entity cache used by the deployed auto-grant version.
        var field = typeof(EntitySystem).GetField("ConcreteEntityListPointer", BindingFlags.Static | BindingFlags.NonPublic);
        if (field?.FieldType == typeof(Lazy<nint>) && !field.IsInitOnly &&
            field.GetValue(null) is Lazy<nint> { IsValueCreated: false })
            field.SetValue(null, new Lazy<nint>(NativeAPI.GetConcreteEntityListPointer, LazyThreadSafetyMode.PublicationOnly));
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_initialized || _unloading.IsCancellationRequested || _capability.Get() is not { } api) return;
        _api = api;
        _config = LoadConfig();
        _initialized = true;
        if (!_config.VipTestEnabled) return;

        // Match VIPCore's comment handling and CoreConfig defaults for older configs.
        using var core = JsonDocument.Parse(File.ReadAllText(Path.Combine(_api.CoreConfigDirectory, "vip_core.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        _serverId = core.RootElement.TryGetProperty("ServerId", out var id) ? id.GetInt32() : 0;
        _timeMode = core.RootElement.TryGetProperty("TimeMode", out var mode) ? mode.GetInt32() : 0;
        _store = new LifetimeTrialStore(_api.GetDatabaseConnectionString);
        StartInitialization();
        _loaded = true;

        RegisterListener<Listeners.OnClientDisconnect>(ForgetSession);
        RegisterListener<Listeners.OnMapEnd>(ClearSessions);
        RegisterListener<Listeners.OnMapStart>(_ => ClearSessions());
        if (!_config.AutoGrantOnJoin) return;

        RegisterListener<Listeners.OnClientAuthorized>((slot, _) =>
        {
            if ((uint)slot >= _sessions.Length ||
                _sessions[slot] is not { WaitingForAuthorization: true } session) return;
            session.WaitingForAuthorization = false;
            if (session.Timer is null) ScheduleAt(session, Server.TickedTime + JoinDelay);
        });
        RegisterEventHandler<EventPlayerConnectFull>((ev, _) => { Schedule(ev.Userid); return HookResult.Continue; });
        RegisterEventHandler<EventPlayerSpawn>((ev, _) => { Schedule(ev.Userid); return HookResult.Continue; });
        if (hotReload)
            foreach (var player in Utilities.GetPlayers()) Schedule(player);
    }

    private void StartInitialization()
    {
        var cancellation = _unloading.Token;
        _ready = Task.Run(() => _store.InitializeAsync(cancellation), cancellation);
        _ = ObserveInitializationAsync(_ready, cancellation);
    }

    private async Task ObserveInitializationAsync(Task initialization, CancellationToken cancellation)
    {
        // Force a yield even if initialization already failed before the observer was attached.
        try { await initialization.ConfigureAwait(ConfigureAwaitOptions.ForceYielding); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { Logger.LogError(ex, "VIP Test storage unavailable; trials are disabled until storage recovers."); }
    }

    private static bool IsHuman(CCSPlayerController? player) =>
        player is { IsValid: true, IsBot: false, IsHLTV: false };

    private Session? GetSession(CCSPlayerController player)
    {
        var slot = player.Slot;
        if ((uint)slot >= _sessions.Length || player.UserId is not int userId) return null;
        var session = _sessions[slot];
        if (session?.UserId == userId) return session;
        ForgetSession(slot);
        return _sessions[slot] = new Session(slot, userId);
    }

    private bool IsCurrent(Session session) =>
        _loaded && ReferenceEquals(_sessions[session.Slot], session);

    private static CCSPlayerController? ResolvePlayer(Session session)
    {
        var player = Utilities.GetPlayerFromSlot(session.Slot);
        return IsHuman(player) && player!.UserId == session.UserId ? player : null;
    }

    private void Schedule(CCSPlayerController? player)
    {
        if (!_loaded || !IsHuman(player) || GetSession(player!) is not { Checked: false, RetryScheduled: false } session) return;

        var due = Server.TickedTime + JoinDelay;
        if (session.Pending is not null)
        {
            session.DeferredDue = Math.Max(session.DeferredDue, due);
            return;
        }

        ScheduleAt(session, due);
    }

    private void ScheduleAt(Session session, double due)
    {
        if (!IsCurrent(session) || session.Checked) return;
        if (session.Timer is not null)
        {
            // Keep the first deadline and at most one later spawn opportunity.
            if (due >= session.TimerDue)
            {
                if (due > session.TimerDue)
                    session.DeferredDue = Math.Max(session.DeferredDue, due);
                return;
            }
            session.DeferredDue = Math.Max(session.DeferredDue, session.TimerDue);
            CancelTimer(session);
        }

        var delay = (float)Math.Max(due - Server.TickedTime, Server.TickInterval);
        session.TimerDue = due;
        session.Timer = AddTimer(delay, () => OnTimer(session));
    }

    private void OnTimer(Session session)
    {
        // CSS releases the native timer after this callback. Remove only the managed entry.
        if (session.Timer is { } timer) Timers.Remove(timer);
        session.Timer = null;
        session.RetryScheduled = false;
        if (!IsCurrent(session) || session.Checked || ResolvePlayer(session) is not { } player) return;
        RequestTrial(player, session, silent: true);
        ResumeDeferred(session);
    }

    private void ResumeDeferred(Session session)
    {
        if (!IsCurrent(session) || session.Checked || session.Pending is not null ||
            session.WaitingForCapacity || session.DeferredDue == 0) return;
        var due = session.DeferredDue;
        session.DeferredDue = 0;
        ScheduleAt(session, due);
    }

    private void CancelTimer(Session session)
    {
        if (session.Timer is not { } timer) return;
        session.Timer = null;
        Timers.Remove(timer);
        timer.Kill();
    }

    private void ForgetSession(int slot)
    {
        if ((uint)slot >= _sessions.Length || _sessions[slot] is not { } session) return;
        _sessions[slot] = null;
        CancelTimer(session);
    }

    private void ClearSessions()
    {
        for (var slot = 0; slot < _sessions.Length; slot++) ForgetSession(slot);
    }

    public override void Unload(bool hotReload)
    {
        _loaded = false;
        ClearSessions();
        _pending.Clear();
        // Keep the token source usable by operations still unwinding; no wait handle is used.
        _ = _unloading.CancelAsync();
    }

    [ConsoleCommand("css_viptest")]
    public void OnCommandVipTest(CCSPlayerController? controller, CommandInfo command)
    {
        if (_loaded && IsHuman(controller) && GetSession(controller!) is { } session)
            RequestTrial(controller!, session, silent: false);
    }

    private void RequestTrial(CCSPlayerController player, Session session, bool silent)
    {
        try
        {
            if (_api.IsClientVip(player))
            {
                if (!silent) _api.PrintToChat(player, _api.GetTranslatedText("vip.AlreadyVipPrivileges"));
                return;
            }

            var steam = player.AuthorizedSteamID;
            if (silent) session.WaitingForAuthorization = steam is null;
            if (steam is null || _config.VipTestDuration <= 0 ||
                (session.SteamId is { } previous && previous != steam.SteamId64)) return;

            var steamId = steam.SteamId64;
            session.SteamId = steamId;
            if (_pending.TryGetValue(steamId, out var existing))
            {
                if (silent && !ReferenceEquals(existing.Session, session))
                {
                    existing.WaitingSession = session;
                    session.Pending = existing;
                }
                else if (silent && !existing.Silent)
                {
                    // Preserve the auto opportunity if this manual request fails.
                    existing.WaitingSession = session;
                }
                return;
            }

            if (_pending.Count >= ClientSlotCount)
            {
                // Older connections may still be unwinding. Completion wakes current waiters.
                if (silent) session.WaitingForCapacity = true;
                return;
            }

            if (!_api.GetVipGroups().Contains(_config.VipTestGroup)) return;

            var usedCookie = _api.GetPlayerCookie<int>(steamId, Feature) > 0;
            var steamId2 = steam.SteamId2;
            var accountId = steam.AccountId;
            if (_ready.IsFaulted || _ready.IsCanceled) StartInitialization();
            var ready = _ready;
            var cancellation = _unloading.Token;

            var request = new Request(session, steamId, silent);
            _pending.Add(steamId, request);
            session.Pending = request;
            _ = ProcessAsync(request, ready, steamId2, accountId, usedCookie, cancellation);
        }
        catch (Exception ex) { Logger.LogError(ex, "VIP Test could not start a trial check."); }
    }

    private async Task ProcessAsync(Request request, Task ready, string steamId2, int accountId, bool usedCookie,
        CancellationToken cancellation)
    {
        TrialSession? trial = null;
        var failed = false;
        try
        {
            // Even a ready pool/cache can do synchronous work before the provider's first await.
            await ready.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            cancellation.ThrowIfCancellationRequested();
            trial = await _store.GetOrClaimAsync(steamId2, usedCookie, _config.VipTestDuration,
                _config.VipTestGroup, accountId, _serverId, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), cancellation)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            failed = true;
            Logger.LogError(ex, "Failed to reserve lifetime VIP Test for {SteamId}", steamId2);
        }

        if (!cancellation.IsCancellationRequested)
            Server.NextFrame(() => CompleteRequest(request, trial, failed));
    }

    private void CompleteRequest(Request request, TrialSession? trial, bool failed)
    {
        if (!_loaded || !_pending.TryGetValue(request.SteamId, out var owner) || owner != request) return;
        var wasFull = _pending.Count == ClientSlotCount;
        _pending.Remove(request.SteamId);

        var session = request.Session;
        session.Pending = null;
        try
        {
            if (IsCurrent(session) && ResolvePlayer(session) is { } player && player.SteamID == request.SteamId &&
                player.AuthorizedSteamID?.SteamId64 == request.SteamId)
            {
                if (failed)
                    HandleDatabaseFailure(request, player);
                else
                    ApplyResult(request, player, trial);
            }
        }
        catch (Exception ex) { Logger.LogError(ex, "VIP Test could not apply the trial check."); }
        finally
        {
            if (request.WaitingSession is { } waiting && IsCurrent(waiting))
            {
                if (waiting.Pending == request) waiting.Pending = null;
                if (!waiting.Checked) ScheduleAt(waiting, Server.TickedTime);
            }
            ResumeDeferred(session);
            if (wasFull) WakeCapacityWaiters();
        }
    }

    private void WakeCapacityWaiters()
    {
        foreach (var session in _sessions)
        {
            if (session is not { WaitingForCapacity: true }) continue;
            session.WaitingForCapacity = false;
            ScheduleAt(session, Server.TickedTime);
        }
    }

    private void HandleDatabaseFailure(Request request, CCSPlayerController player)
    {
        if (!_config.RetryOnDatabaseFailure) return;
        if (request.Silent)
        {
            // A queued spawn or a new spawn must not shorten the storage backoff.
            request.Session.DeferredDue = 0;
            request.Session.RetryScheduled = true;
            ScheduleAt(request.Session, Server.TickedTime + DatabaseRetryDelay);
        }
        else
            _api.PrintToChat(player, "Пробный VIP временно недоступен. Попробуйте позже.");
    }

    private void ApplyResult(Request request, CCSPlayerController player, TrialSession? trial)
    {
        var remaining = (trial?.Expires ?? 0) - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (remaining <= 0)
        {
            FinishAutomaticChecks(request.Session);
            if (!request.Silent) _api.PrintToChat(player, _api.GetTranslatedText("viptest.YouCanNoLongerTakeTheVip"));
            return;
        }

        if (_api.IsClientVip(player)) return;
        if (!_api.GetVipGroups().Contains(trial!.VipGroup))
        {
            Logger.LogError("VIP Test stored group is missing; session retained.");
            return;
        }

        var coreUnits = TrialTime.ToCoreUnits(remaining, _timeMode);
        _api.GiveClientTemporaryVip(player, trial.VipGroup, coreUnits);
        FinishAutomaticChecks(request.Session);

        // VIPCore raises player-loaded callbacks synchronously during the grant.
        if (!IsCurrent(request.Session)) return;
        _api.SetPlayerCookie(request.SteamId, Feature, 1);
        var duration = TimeSpan.FromSeconds(remaining);
        _api.PrintToChat(player, _api.GetTranslatedText("viptest.SuccessfullyPassed",
            duration.ToString(duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss")));
    }

    private void FinishAutomaticChecks(Session session)
    {
        session.Checked = true;
        session.DeferredDue = 0;
        session.WaitingForCapacity = false;
        CancelTimer(session);
    }

    private Config LoadConfig()
    {
        var path = Path.Combine(_api.ModulesConfigDirectory, "vip_test.json");
        if (File.Exists(path)) return JsonSerializer.Deserialize<Config>(File.ReadAllText(path))!;
        var config = new Config { AutoGrantOnJoin = true };
        File.WriteAllText(path, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
        return config;
    }
}

public class Config
{
    public bool VipTestEnabled { get; init; } = true;
    public int VipTestDuration { get; init; } = 3600;
    public string VipTestGroup { get; init; } = "group_name";
    public bool AutoGrantOnJoin { get; init; }
    public bool RetryOnDatabaseFailure { get; init; }
    // Legacy VipTestCount/VipTestCooldown JSON fields are ignored. Every trial is lifetime-only.
}
