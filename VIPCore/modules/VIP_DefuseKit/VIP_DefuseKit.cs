using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIPCore;

public class VIP_DefuseKit : BasePlugin
{
    private const string FeatureName = "DefuseKit";
    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private IVipCoreApi? _api;
    private DefuseKit? _feature;
    private Timer? _providerRetry;
    private bool _stopped;

    public override string ModuleAuthor => "T3Marius";
    public override string ModuleName => "[VIP] DefuseKit";
    public override string ModuleVersion => "1.0.2";

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
        Server.NextWorldUpdate(Initialize);
    }

    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_stopped || _feature is not null) return;

        if (_api is null)
        {
            try
            {
                _api = _capability.Get();
            }
            catch (KeyNotFoundException)
            {
                // CounterStrikeSharp 1.0.376 throws when the capability has no provider yet.
            }

            if (_api is null)
            {
                _providerRetry ??= AddTimer(5f, Initialize, TimerFlags.REPEAT);
                return;
            }

            StopProviderRetry();
            _api.OnCoreReady += RegisterFeature;
        }

        RegisterFeature();
    }

    private void RegisterFeature()
    {
        if (_stopped || _api is not { } api || _feature is not null) return;
        if (api.GetAllRegisteredFeatures().Any(entry => entry.feature == FeatureName)) return;

        var feature = new DefuseKit(this, api);
        _feature = feature;
        try
        {
            api.RegisterFeature(feature);
        }
        catch (Exception ex)
        {
            StopFeature(api);
            Logger.LogError(ex, "Failed to register {Feature}", FeatureName);
            return;
        }

        Logger.LogInformation("DefuseKit registered; configured values: {Values}",
            string.Join(" | ", api.GetAllRegisteredFeatures()
                .Where(entry => entry.feature == FeatureName)
                .Select(entry => entry.value?.ToString())));
    }

    private void OnMapEnd() => _feature?.ClearMap();

    private void StopProviderRetry()
    {
        if (_providerRetry is null) return;
        _providerRetry.Kill();
        Timers.Remove(_providerRetry);
        _providerRetry = null;
    }

    public override void Unload(bool hotReload)
    {
        _stopped = true;
        StopProviderRetry();
        if (_api is not { } api) return;

        _api = null;
        api.OnCoreReady -= RegisterFeature;
        StopFeature(api);
    }

    private void StopFeature(IVipCoreApi api)
    {
        if (_feature is not { } feature) return;

        _feature = null;
        api.OnPlayerSpawn -= feature.OnPlayerSpawn;
        feature.ClearMap();
        api.UnRegisterFeature(feature);
    }

    public class DefuseKit : VipFeatureBase
    {
        private CCSGameRulesProxy? _rulesProxy;
        public override string Feature => FeatureName;

        public DefuseKit(VIP_DefuseKit defuseKit, IVipCoreApi api) : base(api)
        {
            api.PlayerLoaded -= OnPlayerLoaded;
            api.PlayerRemoved -= OnPlayerRemoved;
        }

        internal void ClearMap() => _rulesProxy = null;

        public override void OnPlayerSpawn(CCSPlayerController player)
        {
            if (!player.IsValid || player.Team != CsTeam.CounterTerrorist || !player.PawnIsAlive)
                return;

            if (!IsClientVip(player) ||
                !PlayerHasFeature(player) ||
                GetPlayerFeatureState(player) is not IVipCoreApi.FeatureState.Enabled) return;

            if (_rulesProxy is not { IsValid: true })
            {
                _rulesProxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                    .FirstOrDefault(proxy => proxy.IsValid);
            }

            var gameRules = _rulesProxy?.GameRules;
            if (gameRules is null || gameRules.WarmupPeriod) return;

            var pawn = player.PlayerPawn.Value;
            if (pawn is not { IsValid: true }) return;

            var itemServices = pawn.ItemServices;
            if (itemServices is null) return;

            new CCSPlayer_ItemServices(itemServices.Handle).HasDefuser = true;
        }
    }
}
