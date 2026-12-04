using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Timers;
using Microsoft.Extensions.Logging;
using System.Drawing;
using System.Reflection;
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
                return;
            }

            if (_api == null) return;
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
        if (_api is not { } api) return;
        _api = null;
        api.OnCoreReady -= RegisterFeature;

        if (_rainbowModel is not { } feature) return;
        _rainbowModel = null;
        feature.Shutdown();
        api.UnRegisterFeature(feature);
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
        public Timer? Timer;
        public FunctionReference? Callback;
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
        if (_effects.Remove(slot, out var effect)) ReleaseTimer(effect);
    }

    private void ReleaseTimer(Effect effect)
    {
        if (effect.Timer is { } timer)
        {
            timer.Kill();
            _plugin.Timers.Remove(timer);
            effect.Timer = null;
        }

        if (effect.Callback is { } callback)
        {
            // Killing from the timer itself marks it for removal as soon as this invocation returns.
            // There are no further native invocations of this delegate.
            FunctionReference.Remove(callback.Identifier);
            effect.Callback = null;
        }
    }

    public void StopAll()
    {
        foreach (var effect in _effects.Values) ReleaseTimer(effect);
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
        StopAll();
    }

    private bool Allowed(CCSPlayerController player) =>
        IsClientVip(player) && PlayerHasFeature(player)
        && GetPlayerFeatureState(player) == FeatureState.Enabled && GetGroupValue(player);

    private bool GetGroupValue(CCSPlayerController player)
    {
        if (_groupValues == null) return GetFeatureValue<bool>(player);
        var group = GetClientVipGroup(player);
        if (_groupValues.TryGetValue(group, out var cached)) return cached;
        var enabled = GetFeatureValue<bool>(player);
        _groupValues.Add(group, enabled);
        return enabled;
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        if (_stopped || !player.IsValid) return;
        var slot = player.Slot;
        Stop(slot);
        if (!Allowed(player) || !player.PawnIsAlive || player.PlayerPawn.Value is not { IsValid: true } pawn) return;

        var effect = new Effect(player, pawn);
        Action recolor = () => UpdateColor(slot, effect);
        _effects.Add(slot, effect);
        try
        {
            // AddTimer uses the same permanent reference for this unique delegate.
            effect.Callback = FunctionReference.Create(recolor);
            effect.Timer = _plugin.AddTimer(ColorInterval, recolor, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        }
        catch
        {
            Stop(slot);
            throw;
        }
    }

    private void UpdateColor(int slot, Effect effect)
    {
        if (!_effects.TryGetValue(slot, out var current) || current != effect) return;
        var player = effect.Player;
        var pawn = effect.Pawn;
        var pawnValid = pawn.IsValid;
        if (!pawnValid || !player.IsValid || !player.PawnIsAlive
            || player.PlayerPawn.Raw != effect.PawnHandle || !Allowed(player))
        {
            Stop(slot);
            if (pawnValid) SetColor(pawn, Color.White);
            return;
        }

        SetColor(pawn, Color.FromArgb(255, Random.Shared.Next(256), Random.Shared.Next(256), Random.Shared.Next(256)));
    }

    public override void OnSelectItem(CCSPlayerController player, FeatureState state)
    {
        if (state == FeatureState.Enabled) OnPlayerSpawn(player);
        else StopAndReset(player);
    }

    public override void OnPlayerRemoved(CCSPlayerController player, string group) => StopAndReset(player);

    private void StopAndReset(CCSPlayerController player)
    {
        if (_stopped) return;
        Stop(player.Slot);
        if (player.IsValid && player.PlayerPawn.Value is { IsValid: true } pawn) SetColor(pawn, Color.White);
    }

    private static void SetColor(CCSPlayerPawn pawn, Color color)
    {
        pawn.Render = color;
        Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
    }
}
