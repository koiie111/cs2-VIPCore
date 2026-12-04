using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using VipCoreApi;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace VIP_SmokeColor;

public class VipSmokeColor : BasePlugin
{
    public override string ModuleAuthor => "thesamefabius";
    public override string ModuleName => "[VIP] Smoke Color";
    public override string ModuleVersion => "v1.0.1";

    private readonly PluginCapability<IVipCoreApi> _capability = new("vipcore:core");
    private SmokeColor? _feature;
    private Timer? _providerRetry;
    private bool _stopped;

    public override void Load(bool hotReload) => Server.NextWorldUpdate(Initialize);

    public override void OnAllPluginsLoaded(bool hotReload) => Initialize();

    private void Initialize()
    {
        if (_stopped || _feature is not null) return;

        IVipCoreApi? api = null;
        try
        {
            api = _capability.Get();
        }
        catch (KeyNotFoundException)
        {
            // CounterStrikeSharp 1.0.376 throws when a capability has no provider.
        }

        if (api is null)
        {
            _providerRetry ??= AddTimer(5f, Initialize, TimerFlags.REPEAT);
            return;
        }

        StopProviderRetry();
        if (api.GetAllRegisteredFeatures().Any(entry => entry.feature == SmokeColor.FeatureName))
        {
            Logger.LogWarning("Skipping SmokeColor registration because VIPCore already lists the feature");
            return;
        }

        var feature = new SmokeColor(this, api);
        try
        {
            api.RegisterFeature(feature);
            feature.Start();
            _feature = feature;
        }
        catch
        {
            feature.Stop();
            api.UnRegisterFeature(feature);
            throw;
        }
    }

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
        if (_feature is not { } feature) return;

        _feature = null;
        feature.Stop();
        feature.Api.UnRegisterFeature(feature);
    }
}

public class SmokeColor : VipFeatureBase
{
    internal const string FeatureName = "SmokeColor";
    private readonly VipSmokeColor _plugin;
    private bool _active;
    private EventInfo? _configReloaded;
    private Dictionary<string, (int Red, int Green, int Blue)?>? _groupColors;

    public override string Feature => FeatureName;

    public SmokeColor(VipSmokeColor plugin, IVipCoreApi api) : base(api)
    {
        _plugin = plugin;
        api.OnPlayerSpawn -= OnPlayerSpawn;
        api.PlayerLoaded -= OnPlayerLoaded;
        api.PlayerRemoved -= OnPlayerRemoved;
    }

    internal void Start()
    {
        _plugin.RegisterListener<Listeners.OnEntitySpawned>(OnEntitySpawned);
        _active = true;

        // The bundled VIP API reference predates IVipConfigReloadApi.
        var reload = Api.GetType().GetEvent("ConfigReloaded");
        if (reload?.EventHandlerType != typeof(Action)) return;

        reload.AddEventHandler(Api, ClearGroupColors);
        _configReloaded = reload;
        _groupColors = new(StringComparer.Ordinal);
    }

    internal void Stop()
    {
        if (!_active) return;

        _active = false;
        _configReloaded?.RemoveEventHandler(Api, ClearGroupColors);
        _configReloaded = null;
        _groupColors = null;
        _plugin.RemoveListener<Listeners.OnEntitySpawned>(OnEntitySpawned);
    }

    private void OnEntitySpawned(CEntityInstance entity)
    {
        if (entity.DesignerName != "smokegrenade_projectile") return;

        QueueColorUpdate(entity.EntityHandle);
    }

    // Keep the capturing delegate out of the path taken by every other entity.
    private void QueueColorUpdate(CEntityHandle handle) => Server.NextFrame(() => ApplyColor(handle));

    private void ApplyColor(CEntityHandle handle)
    {
        if (!_active || EntitySystem.GetEntityByHandle(handle) is not { } projectilePointer ||
            projectilePointer == IntPtr.Zero)
            return;

        var projectile = new CSmokeGrenadeProjectile(projectilePointer);
        if (projectile.Thrower.Value is not { } thrower ||
            EntitySystem.GetEntityByHandle(thrower.Controller) is not { } controllerPointer ||
            controllerPointer == IntPtr.Zero)
            return;

        var controller = new CCSPlayerController(controllerPointer);
        if (!IsClientVip(controller) || !PlayerHasFeature(controller) ||
            GetPlayerFeatureState(controller) != IVipCoreApi.FeatureState.Enabled)
            return;

        if (GetColor(controller) is not { } rgb) return;

        var color = projectile.SmokeColor;
        color.X = ResolveChannel(rgb.Red);
        color.Y = ResolveChannel(rgb.Green);
        color.Z = ResolveChannel(rgb.Blue);
    }

    private void ClearGroupColors() => _groupColors?.Clear();

    private (int Red, int Green, int Blue)? GetColor(CCSPlayerController controller)
    {
        if (_groupColors is not { } colors) return ReadColor(controller);

        var group = GetClientVipGroup(controller);
        if (colors.TryGetValue(group, out var rgb)) return rgb;

        rgb = ReadColor(controller);
        colors.Add(group, rgb);
        return rgb;
    }

    private (int Red, int Green, int Blue)? ReadColor(CCSPlayerController controller)
    {
        try
        {
            var values = GetFeatureValue<int[]>(controller);
            return values is { Length: >= 3 } ? (values[0], values[1], values[2]) : null;
        }
        catch (JsonException)
        {
            // VIPCore reports malformed JSON. Leave all channels at their engine defaults.
            return null;
        }
        catch (InvalidCastException)
        {
            // Some cores can expose a non-JSON placeholder as a feature value.
            return null;
        }
    }

    private static float ResolveChannel(int value) => value == -1 ? Random.Shared.NextSingle() * 255f : value;
}
