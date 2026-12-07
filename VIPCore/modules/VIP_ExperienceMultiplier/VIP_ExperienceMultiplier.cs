using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using Microsoft.Extensions.Logging;
using RanksApi;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace VIP_ExperienceMultiplier;

public class VipExperienceMultiplier : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Experience Multiplier";
    public override string ModuleVersion => "v1.0.1";

    private readonly PluginCapability<IVipCoreApi> _vipCapability = new("vipcore:core");
    private ExperienceMultiplier? _feature;
    private bool _missingDependencyLogged;

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (_feature != null) return;

        var vipApi = GetProvider(_vipCapability);
        var ranksApi = GetProvider(IRanksApi.Capability);
        if (vipApi == null || ranksApi == null)
        {
            if (!_missingDependencyLogged)
            {
                Logger.LogWarning("Experience Multiplier is inactive. Missing providers: {Providers}",
                    vipApi == null && ranksApi == null ? "VIPCore, Ranks" : vipApi == null ? "VIPCore" : "Ranks");
                _missingDependencyLogged = true;
            }

            return;
        }

        // Earlier cores list configured keys even before a module registers them.
        // Cores with state notifications list registered features and ignore a second owner.
        if (vipApi.GetType().GetEvent("PlayerFeatureStateSet") != null &&
            vipApi.GetAllRegisteredFeatures().Any(entry => entry.feature == ExperienceMultiplier.FeatureName))
        {
            Logger.LogWarning("Experience Multiplier is inactive. {Feature} is already registered.", ExperienceMultiplier.FeatureName);
            return;
        }

        var feature = new ExperienceMultiplier(this, vipApi, ranksApi);
        try
        {
            vipApi.RegisterFeature(feature, FeatureType.Toggle);
            feature.Start(hotReload);
            _feature = feature;
        }
        catch
        {
            feature.Stop();
            vipApi.UnRegisterFeature(feature);
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        if (_feature is not { } feature) return;

        _feature = null;
        feature.Stop();
        feature.Api.UnRegisterFeature(feature);
    }

    private static T? GetProvider<T>(PluginCapability<T> capability) where T : class
    {
        try
        {
            return capability.Get();
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }
}

public class ExperienceMultiplier : VipFeatureBase
{
    internal const string FeatureName = "exp_multiplier";
    public override string Feature => FeatureName;

    private readonly BasePlugin _plugin;
    private readonly IRanksApi _ranksApi;
    private readonly float[] _multipliers = new float[70];
    private readonly Listeners.OnClientDisconnect _onDisconnect;
    private readonly Action<CCSPlayerController, string, FeatureState> _onStateSet;
    private EventInfo? _stateSetEvent;
    private EventInfo? _refreshEvent;
    private bool _disconnectRegistered;
    private bool _stopped;

    public ExperienceMultiplier(BasePlugin basePlugin, IVipCoreApi api, IRanksApi ranksApi) : base(api)
    {
        _plugin = basePlugin;
        _ranksApi = ranksApi;
        _onDisconnect = ResetSlot;
        _onStateSet = OnFeatureStateSet;
        Array.Fill(_multipliers, 1f);
    }

    internal void Start(bool hotReload)
    {
        // Older shared VIPCore assemblies may not expose these optional events.
        var apiType = Api.GetType();
        var stateSet = apiType.GetEvent("PlayerFeatureStateSet");
        var availability = apiType.GetEvent("FeatureAvailabilityChanged");
        var refresh = availability ?? apiType.GetEvent("ConfigReloaded");
        stateSet?.AddEventHandler(Api, _onStateSet);
        _stateSetEvent = stateSet;
        refresh?.AddEventHandler(Api, (Action)RestorePlayers);
        _refreshEvent = refresh;
        if (stateSet != null && availability != null)
            Api.OnPlayerSpawn -= OnPlayerSpawn;

        _plugin.RegisterListener(_onDisconnect);
        _disconnectRegistered = true;
        _ranksApi.PlayerExperienceChanged += ApplyMultiplier;
        if (hotReload)
            RestorePlayers();
        else
            Server.NextWorldUpdate(RestorePlayers);
    }

    internal void Stop()
    {
        if (_stopped) return;

        _stopped = true;
        _ranksApi.PlayerExperienceChanged -= ApplyMultiplier;
        Api.OnPlayerSpawn -= OnPlayerSpawn;
        Api.PlayerLoaded -= OnPlayerLoaded;
        Api.PlayerRemoved -= OnPlayerRemoved;
        _stateSetEvent?.RemoveEventHandler(Api, _onStateSet);
        _refreshEvent?.RemoveEventHandler(Api, (Action)RestorePlayers);
        if (_disconnectRegistered)
            _plugin.RemoveListener(_onDisconnect);
    }

    private int? ApplyMultiplier(CCSPlayerController player, int exp)
    {
        if (exp == 0) return 0;

        var slot = player.Slot;
        return IsValidSlot(slot) ? (int)(exp * _multipliers[slot]) : exp;
    }

    public override void OnPlayerLoaded(CCSPlayerController player, string group) => RefreshPlayer(player);

    public override void OnPlayerSpawn(CCSPlayerController player) => RefreshPlayer(player);

    public override void OnPlayerRemoved(CCSPlayerController player, string group) => ResetSlot(player.Slot);

    public override void OnSelectItem(CCSPlayerController player, FeatureState state) => RefreshPlayer(player, state);

    private void OnFeatureStateSet(CCSPlayerController player, string feature, FeatureState state)
    {
        if (feature == Feature) OnSelectItem(player, state);
    }

    private void RestorePlayers()
    {
        if (_stopped) return;

        Array.Fill(_multipliers, 1f);
        foreach (var player in Utilities.GetPlayers())
            RefreshPlayer(player);
    }

    private void RefreshPlayer(CCSPlayerController player, FeatureState? selectedState = null)
    {
        if (_stopped || !player.IsValid) return;

        var slot = player.Slot;
        if (!IsValidSlot(slot)) return;

        _multipliers[slot] = 1f;
        if ((selectedState is not null and not FeatureState.Enabled) ||
            player.IsBot || player.IsHLTV || !IsClientVip(player) || !PlayerHasFeature(player) ||
            (selectedState ?? GetPlayerFeatureState(player)) != FeatureState.Enabled)
            return;

        try
        {
            var multiplier = GetFeatureValue<float>(player);
            if (float.IsFinite(multiplier))
            {
                _multipliers[slot] = multiplier;
                return;
            }

            _plugin.Logger.LogWarning("Ignoring non-finite {Feature}. Slot {Slot} will receive base XP.", Feature, slot);
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException or KeyNotFoundException)
        {
            // An invalid group value must not interrupt other VIPCore subscribers.
            _plugin.Logger.LogWarning(ex, "Invalid {Feature}. Slot {Slot} will receive base XP.", Feature, slot);
        }
    }

    private void ResetSlot(int slot)
    {
        if (IsValidSlot(slot)) _multipliers[slot] = 1f;
    }

    private bool IsValidSlot(int slot) => (uint)slot < (uint)_multipliers.Length;
}
