using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using VipCoreApi;
using Microsoft.Extensions.Logging;

namespace VIP_RegenHealth;

public class VipRegenHealth : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Health Regeneration";
    public override string ModuleVersion => "v1.0.3";

    private RegenHealth? _regenHealth;
    private IVipCoreApi? _api;
    private bool _stopped;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void Load(bool hotReload)
    {
        // Defer startup initialization until other plugins have loaded.
        Server.NextWorldUpdate(Initialize);
    }

    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_stopped || _regenHealth != null) return;
        _api = PluginCapability.Get();
        if (_api == null) return;
        _api.OnCoreReady += RegisterFeature;
        // The core-ready event has already fired when loading this module on a live server.
        RegisterFeature();
    }

    private void RegisterFeature()
    {
        if (_stopped || _api == null || _regenHealth != null) return;
        _regenHealth = new RegenHealth(this, _api);
        _api.RegisterFeature(_regenHealth);
        Logger.LogInformation("HealthRegen registered; configured values: {Values}",
            string.Join(" | ", _api.GetAllRegisteredFeatures()
                .Where(entry => entry.feature == "HealthRegen")
                .Select(entry => entry.value?.ToString())));
    }

    public override void Unload(bool hotReload)
    {
        _stopped = true;
        if (_api == null) return;
        _api.OnCoreReady -= RegisterFeature;
        if (_regenHealth == null) return;
        _regenHealth.Stop();
        _api.UnRegisterFeature(_regenHealth);
        _regenHealth = null;
    }
}

public class RegenHealth : VipFeatureBase
{
    public override string Feature => "HealthRegen";
    private readonly RegenSchedule?[] _regen = new RegenSchedule?[65];
    private readonly CounterStrikeSharp.API.Modules.Timers.Timer _timer;
    private int _activeCount;
    private readonly Dictionary<string, Regen>? _configByGroup;
    private readonly System.Reflection.EventInfo? _configReloaded;
    private readonly Action? _clearConfig;

    public RegenHealth(VipRegenHealth plugin, IVipCoreApi api) : base(api)
    {
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;

        // The bundled VIPCore reference predates IVipConfigReloadApi.
        _configReloaded = api.GetType().GetEvent("ConfigReloaded");
        if (_configReloaded?.EventHandlerType == typeof(Action))
        {
            _configByGroup = new(StringComparer.Ordinal);
            _clearConfig = _configByGroup.Clear;
            _configReloaded.AddEventHandler(api, _clearConfig);
        }

        // Keep the same polling cadence through map changes and periods without injuries.
        _timer = plugin.AddTimer(0.1f, Timer_HealthRegen, TimerFlags.REPEAT);
        plugin.RegisterListener<Listeners.OnMapStart>(_ => ClearSchedules());
        plugin.RegisterListener<Listeners.OnClientConnected>(ClearSlot);
        plugin.RegisterListener<Listeners.OnClientDisconnectPost>(ClearSlot);
        plugin.RegisterEventHandler<EventPlayerSpawn>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } player) ClearSlot(player.Slot);
            return HookResult.Continue;
        });
        plugin.RegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } player) ClearSlot(player.Slot);
            return HookResult.Continue;
        });
        plugin.RegisterEventHandler<EventPlayerHurt>(OnHurt);
    }

    private HookResult OnHurt(EventPlayerHurt ev, GameEventInfo _)
    {
        if (ev.DmgHealth <= 0 || ev.Userid is not { IsValid: true } player)
            return HookResult.Continue;

        var slot = player.Slot;
        if ((uint)slot >= (uint)_regen.Length) return HookResult.Continue;

        RegenSchedule? replacement = null;
        try
        {
            if (GetEligiblePawn(player) == null) return HookResult.Continue;

            var config = ReadConfig(player);
            if (config.Health > 0 && float.IsFinite(config.Delay) && float.IsFinite(config.Interval))
                replacement = new RegenSchedule(Server.CurrentTime, config.Health, config.Delay, config.Interval);
            return HookResult.Continue;
        }
        finally
        {
            // A failed lookup must cancel any previous schedule for this hit.
            SetSchedule(slot, replacement);
        }
    }

    private CCSPlayerPawn? GetEligiblePawn(CCSPlayerController player)
    {
        if (!player.PawnIsAlive || player.PlayerPawn.Value is not { IsValid: true } pawn ||
            !IsClientVip(player) || !PlayerHasFeature(player) ||
            GetPlayerFeatureState(player) != IVipCoreApi.FeatureState.Enabled)
            return null;

        return pawn;
    }

    private void Timer_HealthRegen()
    {
        if (_activeCount == 0) return;

        var now = Server.CurrentTime;
        for (var slot = 0; slot < _regen.Length; slot++)
        {
            if (_regen[slot] is not { } schedule) continue;

            var player = Utilities.GetPlayerFromSlot(slot);
            var pawn = player is { IsValid: true, Connected: PlayerConnectedState.Connected }
                ? GetEligiblePawn(player)
                : null;
            if (pawn == null)
            {
                SetSchedule(slot, null);
                continue;
            }

            var health = pawn.Health;
            var maxHealth = pawn.MaxHealth;
            if (health >= maxHealth)
            {
                SetSchedule(slot, null);
                continue;
            }

            if (!schedule.IsDue(now)) continue;

            var healed = (int)Math.Min((long)health + schedule.Health, maxHealth);
            pawn.Health = healed;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
            if (healed >= maxHealth)
            {
                SetSchedule(slot, null);
                continue;
            }

            schedule.Advance(now);
            _regen[slot] = schedule;
        }
    }

    private void SetSchedule(int slot, RegenSchedule? schedule)
    {
        _activeCount += (schedule.HasValue ? 1 : 0) - (_regen[slot].HasValue ? 1 : 0);
        _regen[slot] = schedule;
    }

    private void ClearSlot(int slot)
    {
        if ((uint)slot < (uint)_regen.Length) SetSchedule(slot, null);
    }

    private void ClearSchedules()
    {
        Array.Clear(_regen);
        _activeCount = 0;
    }

    private Regen ReadConfig(CCSPlayerController player)
    {
        if (_configByGroup == null) return GetFeatureValue<Regen>(player);

        var group = GetClientVipGroup(player);
        if (_configByGroup.TryGetValue(group, out var cached)) return cached;

        var config = GetFeatureValue<Regen>(player);
        if (config != null) _configByGroup.Add(group, config);
        return config!;
    }

    public void Stop()
    {
        _timer.Kill();
        if (_clearConfig != null) _configReloaded!.RemoveEventHandler(Api, _clearConfig);
        ClearSchedules();
    }
}

public class Regen
{
    public int Health { get; set; }
    public float Delay { get; set; }
    public float Interval { get; set; }
}
