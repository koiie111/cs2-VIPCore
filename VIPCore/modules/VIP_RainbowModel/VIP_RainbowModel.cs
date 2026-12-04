using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Timers;
using Microsoft.Extensions.Logging;
using System.Drawing;
using System.Reflection;
using System.Text.Json;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIP_RainbowModel;

public class VipRainbowModel : BasePlugin
{
    public override string ModuleAuthor => "WodiX";
    public override string ModuleName => "[VIP] RainbowModel";
    public override string ModuleVersion => "v1.0.6";

    private IVipCoreApi? _api;
    private RainbowModel? _rainbowModel;
    private bool _unloaded;
    private RainbowTimer? _providerRetry;

    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void Load(bool hotReload) => Server.NextWorldUpdate(Initialize);
    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_unloaded) return;
        if (_api == null)
        {
            try
            {
                _api = PluginCapability.Get();
            }
            catch (KeyNotFoundException)
            {
                // CounterStrikeSharp throws for a capability without a provider.
            }

            if (_api == null)
            {
                _providerRetry ??= new RainbowTimer(this, 5f, Initialize, TimerFlags.REPEAT);
                return;
            }

            _providerRetry?.Stop();
            _providerRetry = null;
            _api.OnCoreReady += RegisterFeature;
        }

        RegisterFeature();
    }

    private void RegisterFeature()
    {
        if (_unloaded || _api is not { } api || _rainbowModel != null) return;
        if (api.GetAllRegisteredFeatures().Any(entry => entry.feature == RainbowModel.FeatureName)) return;

        var feature = new RainbowModel(this, api);
        _rainbowModel = feature;
        try
        {
            api.RegisterFeature(feature);
            feature.RegisterListeners();
        }
        catch
        {
            _rainbowModel = null;
            feature.Shutdown();
            api.UnRegisterFeature(feature);
            throw;
        }

        Logger.LogInformation("RainbowModel registered; configured values: {Values}",
            string.Join(" | ", api.GetAllRegisteredFeatures()
                .Where(entry => entry.feature == RainbowModel.FeatureName)
                .Select(entry => entry.value?.ToString())));
    }

    public override void Unload(bool hotReload)
    {
        _unloaded = true;
        _providerRetry?.Stop();
        _providerRetry = null;
        if (_api is not { } api) return;
        _api = null;
        api.OnCoreReady -= RegisterFeature;

        if (_rainbowModel is not { } feature) return;
        _rainbowModel = null;
        feature.Shutdown();
        api.UnRegisterFeature(feature);
    }
}

// CSS keeps the timer in BasePlugin.Timers and the delegate in FunctionReference after Kill().
internal sealed class RainbowTimer
{
    private readonly BasePlugin _plugin;
    private readonly FunctionReference _callback;
    private readonly Timer _timer;

    public RainbowTimer(BasePlugin plugin, float interval, Action callback, TimerFlags flags)
    {
        _plugin = plugin;
        _callback = FunctionReference.Create(callback);
        try
        {
            _timer = plugin.AddTimer(interval, callback, flags);
        }
        catch
        {
            FunctionReference.Remove(_callback.Identifier);
            throw;
        }
    }

    public void Stop()
    {
        _timer.Kill();
        _plugin.Timers.Remove(_timer);
        FunctionReference.Remove(_callback.Identifier);
    }
}

public class RainbowModel : VipFeatureBase
{
    internal const string FeatureName = "RainbowModel";
    private const float ColorInterval = 1.4f;

    private readonly BasePlugin _plugin;
    private readonly Dictionary<int, Effect> _effects = new();
    private bool _stopped;
    private Dictionary<string, bool>? _groupValues;
    private EventInfo? _configReloaded;
    private Action? _clearGroupValues;

    public override string Feature => FeatureName;

    private sealed class Effect(CCSPlayerController player, CCSPlayerPawn pawn)
    {
        public readonly CCSPlayerController Player = player;
        public readonly CCSPlayerPawn Pawn = pawn;
        public readonly uint PawnHandle = pawn.EntityHandle.Raw;
        public RainbowTimer? Timer;
        public int LastArgb;
    }

    public RainbowModel(BasePlugin basePlugin, IVipCoreApi api) : base(api)
    {
        _plugin = basePlugin;
        api.PlayerLoaded -= OnPlayerLoaded;
    }

    internal void RegisterListeners()
    {
        // The bundled API reference predates IVipConfigReloadApi.
        var reload = Api.GetType().GetEvent("ConfigReloaded");
        if (reload?.EventHandlerType == typeof(Action))
        {
            _configReloaded = reload;
            _groupValues = new(StringComparer.Ordinal);
            _clearGroupValues = _groupValues.Clear;
            reload.AddEventHandler(Api, _clearGroupValues);
        }

        _plugin.RegisterListener<Listeners.OnClientDisconnectPost>(Stop);
        _plugin.RegisterListener<Listeners.OnMapEnd>(StopAll);
        _plugin.RegisterEventHandler<EventPlayerDeath>(OnDeath);
    }

    private HookResult OnDeath(EventPlayerDeath ev, GameEventInfo info)
    {
        if (_effects.Count != 0 && ev.Userid is { } player) Stop(player.Slot);
        return HookResult.Continue;
    }

    private void Stop(int slot)
    {
        if (_effects.Remove(slot, out var effect)) effect.Timer?.Stop();
    }

    private void StopAndReset(int slot)
    {
        if (!_effects.Remove(slot, out var effect)) return;
        effect.Timer?.Stop();
        // An opaque rainbow color is never zero. Preserve a later color set by another plugin.
        if (effect.LastArgb != 0 && effect.Pawn.IsValid && effect.Pawn.Render.ToArgb() == effect.LastArgb)
            SetColor(effect.Pawn, Color.White);
    }

    public void StopAll()
    {
        foreach (var effect in _effects.Values) effect.Timer?.Stop();
        _effects.Clear();
    }

    internal void Shutdown()
    {
        if (_stopped) return;
        _stopped = true;
        Api.OnPlayerSpawn -= OnPlayerSpawn;
        Api.PlayerRemoved -= OnPlayerRemoved;
        if (_clearGroupValues != null)
            _configReloaded!.RemoveEventHandler(Api, _clearGroupValues);

        _plugin.RemoveListener<Listeners.OnClientDisconnectPost>(Stop);
        _plugin.RemoveListener<Listeners.OnMapEnd>(StopAll);
        _plugin.DeregisterEventHandler<EventPlayerDeath>(OnDeath);
        foreach (var slot in _effects.Keys.ToArray()) StopAndReset(slot);
    }

    private bool Allowed(CCSPlayerController player) =>
        IsClientVip(player) && PlayerHasFeature(player)
        && GetPlayerFeatureState(player) == FeatureState.Enabled && GetGroupValue(player);

    private bool GetGroupValue(CCSPlayerController player)
    {
        if (_groupValues == null) return ReadGroupValue(player);
        var group = GetClientVipGroup(player);
        if (_groupValues.TryGetValue(group, out var cached)) return cached;
        var enabled = ReadGroupValue(player);
        _groupValues.Add(group, enabled);
        return enabled;
    }

    private bool ReadGroupValue(CCSPlayerController player)
    {
        try
        {
            return GetFeatureValue<bool>(player);
        }
        catch (JsonException)
        {
            // VIPCore logs the invalid setting. Treat it as disabled until the next config reload.
            return false;
        }
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        if (_stopped || !player.IsValid) return;
        var slot = player.Slot;
        StopAndReset(slot);
        if (!Allowed(player) || !player.PawnIsAlive || player.PlayerPawn.Value is not { IsValid: true } pawn) return;

        var effect = new Effect(player, pawn);
        Action recolor = () => UpdateColor(slot, effect);
        effect.Timer = new RainbowTimer(_plugin, ColorInterval, recolor, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        _effects.Add(slot, effect);
    }

    private void UpdateColor(int slot, Effect effect)
    {
        if (!_effects.TryGetValue(slot, out var current) || current != effect) return;
        var player = effect.Player;
        var pawn = effect.Pawn;
        if (!pawn.IsValid || !player.IsValid || !player.PawnIsAlive
            || player.PlayerPawn.Raw != effect.PawnHandle || !Allowed(player))
        {
            StopAndReset(slot);
            return;
        }

        var color = Color.FromArgb(255, Random.Shared.Next(256), Random.Shared.Next(256), Random.Shared.Next(256));
        SetColor(pawn, color);
        effect.LastArgb = color.ToArgb();
    }

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        if (state == FeatureState.Enabled) OnPlayerSpawn(player);
        else StopAndReset(player);
    }

    public override void OnPlayerRemoved(CCSPlayerController player, string group) => StopAndReset(player);

    private void StopAndReset(CCSPlayerController player)
    {
        if (!_stopped && player.IsValid) StopAndReset(player.Slot);
    }

    private static void SetColor(CCSPlayerPawn pawn, Color color)
    {
        pawn.Render = color;
        Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
    }
}
