using CounterStrikeSharp.API.Core;
using VIP_RegenHealth;

namespace VipCoreApi;

public class IVipCoreApi
{
    public enum FeatureState { Enabled, Disabled }
    public event Action? OnCoreReady;
    public event Action<CCSPlayerController>? OnPlayerSpawn;
    public event Action<CCSPlayerController, string>? PlayerLoaded;
    public event Action<CCSPlayerController, string>? PlayerRemoved;
    public int Subscriptions => (OnPlayerSpawn?.GetInvocationList().Length ?? 0) +
        (PlayerLoaded?.GetInvocationList().Length ?? 0) + (PlayerRemoved?.GetInvocationList().Length ?? 0);
    public int Registrations;
    public int Queries;
    public int ConfigReads;
    public bool ThrowOnRead;
    public readonly Dictionary<string, Regen> GroupConfigs = new(StringComparer.Ordinal);
    public Regen Config = new() { Health = 1, Delay = 8, Interval = 1 };
    public void Ready() => OnCoreReady?.Invoke();
    public void RegisterFeature(VipFeatureBase feature) => Registrations++;
    public void UnRegisterFeature(VipFeatureBase feature) => Registrations--;
    public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures() => [];
    public T Read<T>(CCSPlayerController player)
    {
        ConfigReads++;
        if (ThrowOnRead) throw new InvalidOperationException("Bad config");
        return (T)(object)GroupConfigs.GetValueOrDefault(player.Group, Config);
    }
}

public abstract class VipFeatureBase
{
    public abstract string Feature { get; }
    protected IVipCoreApi Api { get; }

    protected VipFeatureBase(IVipCoreApi api)
    {
        Api = api;
        api.OnPlayerSpawn += OnPlayerSpawn;
        api.PlayerLoaded += OnPlayerLoaded;
        api.PlayerRemoved += OnPlayerRemoved;
    }

    protected void OnPlayerSpawn(CCSPlayerController player) { }
    protected void OnPlayerLoaded(CCSPlayerController player, string group) { }
    protected void OnPlayerRemoved(CCSPlayerController player, string group) { }
    protected bool IsClientVip(CCSPlayerController player) { Api.Queries++; return player.Vip; }
    protected bool PlayerHasFeature(CCSPlayerController player) { Api.Queries++; return player.HasFeature; }
    protected IVipCoreApi.FeatureState GetPlayerFeatureState(CCSPlayerController player)
    {
        Api.Queries++;
        return player.Enabled ? IVipCoreApi.FeatureState.Enabled : IVipCoreApi.FeatureState.Disabled;
    }
    protected T GetFeatureValue<T>(CCSPlayerController player) => Api.Read<T>(player);
    protected string GetClientVipGroup(CCSPlayerController player) => player.Group;
}

public sealed class ReloadableVipCore : IVipCoreApi
{
    public event Action? ConfigReloaded;
    public int ReloadSubscribers => ConfigReloaded?.GetInvocationList().Length ?? 0;
    public void Reload() => ConfigReloaded?.Invoke();
}
