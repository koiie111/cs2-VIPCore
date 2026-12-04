using CounterStrikeSharp.API.Core;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;
using CounterStrikeSharp.API.Modules.Timers;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CounterStrikeSharp.API.Modules.Timers
{
    public enum TimerFlags { REPEAT = 1 }

    public sealed class Timer(Action callback)
    {
        private bool _killed;
        public void Kill() => _killed = true;
        public void Tick() { if (!_killed) callback(); }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public abstract class BasePlugin
    {
        public abstract string ModuleAuthor { get; }
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
        public List<Timer> Timers { get; } = [];
        public Timer AddTimer(float interval, Action callback, TimerFlags flags)
        {
            if (interval <= 0 || flags != TimerFlags.REPEAT) throw new ArgumentException("Expected a periodic retry.");
            var timer = new Timer(callback);
            Timers.Add(timer);
            return timer;
        }
    }

    public sealed class CCSPlayerController : CEntityInstance
    {
        public PawnHandle PlayerPawn { get; } = new();
        public bool PawnIsAlive { get; set; } = true;

        public void GiveNamedItem(string name)
        {
            if (PlayerPawn.Value?.ItemServices is { } services)
                new CCSPlayer_ItemServices(services.Handle).GiveNamedItem<CEntityInstance>(name);
        }
    }

    public sealed class PawnHandle
    {
        public int Reads { get; private set; }
        public CCSPlayerPawn? Pawn { get; set; }
        public CCSPlayerPawn? Value
        {
            get
            {
                Reads++;
                return Pawn;
            }
        }
    }

    public class CEntityInstance
    {
        public bool IsValid { get; set; } = true;
    }

    public sealed class CCSPlayerPawn : CEntityInstance
    {
        public WeaponServices? WeaponServices { get; set; } = new();
        public int ItemServiceReads { get; private set; }
        public ItemServices? Services { get; set; }

        public CCSPlayerPawn() => Services = new ItemServices(this);

        public ItemServices? ItemServices
        {
            get
            {
                ItemServiceReads++;
                return Services;
            }
        }
    }

    public sealed class WeaponServices
    {
        public ushort[] Ammo { get; } = new ushort[32];
    }

    public sealed class ItemServices(CCSPlayerPawn pawn)
    {
        public ItemServices Handle => this;
        public int Gives { get; set; }
        public Action? OnGive { get; set; }
        public WeaponServices Weapons => pawn.WeaponServices!;
    }

    public sealed class CCSPlayer_ItemServices(ItemServices services)
    {
        public T GiveNamedItem<T>(string name) where T : CEntityInstance, new()
        {
            if (name != "weapon_healthshot") throw new ArgumentException("Expected a healthshot.", nameof(name));
            services.Gives++;
            services.Weapons.Ammo[20]++;
            services.OnGive?.Invoke();
            return new T();
        }
    }

}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name) where T : class
    {
        public static Dictionary<string, Func<T?>> Providers { get; } = [];
        public T? Get() => Providers[name]();
    }
}

namespace VipCoreApi
{
    public interface IVipCoreApi
    {
        enum FeatureState { NoAccess, Disabled, Enabled }
        enum FeatureType { Toggle }

        event Action<CCSPlayerController>? OnPlayerSpawn;
        event Action<CCSPlayerController, string>? PlayerLoaded;
        event Action<CCSPlayerController, string>? PlayerRemoved;
        void RegisterFeature(VipFeatureBase feature, FeatureType type = FeatureType.Toggle);
        void UnRegisterFeature(VipFeatureBase feature);
        IEnumerable<(string feature, object value)> GetAllRegisteredFeatures();
        bool IsClientVip(CCSPlayerController player);
        bool PlayerHasFeature(CCSPlayerController player, string feature);
        FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature);
        T GetFeatureValue<T>(CCSPlayerController player, string feature);
    }

    // Mirror the production base class's automatic subscriptions and API forwarding.
    public abstract class VipFeatureBase
    {
        protected VipFeatureBase(IVipCoreApi api)
        {
            Api = api;
            api.OnPlayerSpawn += OnPlayerSpawn;
            api.PlayerLoaded += OnPlayerLoaded;
            api.PlayerRemoved += OnPlayerRemoved;
        }

        public IVipCoreApi Api { get; set; }
        public abstract string Feature { get; }
        public virtual void OnPlayerSpawn(CCSPlayerController player) { }
        public virtual void OnPlayerLoaded(CCSPlayerController player, string group) { }
        public virtual void OnPlayerRemoved(CCSPlayerController player, string group) { }
        public bool IsClientVip(CCSPlayerController player) => Api.IsClientVip(player);
        public bool PlayerHasFeature(CCSPlayerController player) => Api.PlayerHasFeature(player, Feature);
        public FeatureState GetPlayerFeatureState(CCSPlayerController player) => Api.GetPlayerFeatureState(player, Feature);
        public T GetFeatureValue<T>(CCSPlayerController player) => Api.GetFeatureValue<T>(player, Feature);
    }
}

internal sealed class TestApi : IVipCoreApi
{
    public event Action<CCSPlayerController>? OnPlayerSpawn;
    public event Action<CCSPlayerController, string>? PlayerLoaded;
    public event Action<CCSPlayerController, string>? PlayerRemoved;

    public int SpawnSubscribers => OnPlayerSpawn?.GetInvocationList().Length ?? 0;
    public int LoadedSubscribers => PlayerLoaded?.GetInvocationList().Length ?? 0;
    public int RemovedSubscribers => PlayerRemoved?.GetInvocationList().Length ?? 0;
    public int Registrations { get; private set; }
    public int Removals { get; private set; }
    public int SpawnEntries { get; private set; }
    public int StateReads { get; private set; }
    public int ValueReads { get; private set; }
    public VipFeatureBase? Registered { get; private set; }
    public bool FailRegistration { get; set; }
    public bool HasAccess { get; set; } = true;
    public bool ActiveVip { get; set; } = true;
    public bool CoreEnabled { get; set; } = true;
    public bool GloballyDisabled { get; set; }
    public FeatureState State { get; set; } = FeatureState.Enabled;
    public int Value { get; set; } = 2;

    public void PlayerSpawn(CCSPlayerController player) => OnPlayerSpawn?.Invoke(player);

    public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
    {
        if (Registered != null) yield return (Registered.Feature, Value);
    }

    public bool IsClientVip(CCSPlayerController player) {
        SpawnEntries++;
        return ActiveVip && CoreEnabled;
    }

    public void RegisterFeature(VipFeatureBase feature, FeatureType type)
    {
        CheckKey(feature.Feature);
        if (type != FeatureType.Toggle) throw new InvalidOperationException("Healthshot must be a toggle.");
        Registrations++;
        Registered ??= feature;
        if (FailRegistration) throw new InvalidOperationException("Registration failed.");
    }

    public void UnRegisterFeature(VipFeatureBase feature)
    {
        if (!ReferenceEquals(feature, Registered)) return;
        Removals++;
        Registered = null;
    }

    public bool PlayerHasFeature(CCSPlayerController player, string feature)
    {
        CheckKey(feature);
        return HasAccess && !GloballyDisabled;
    }

    public FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature)
    {
        CheckKey(feature);
        StateReads++;
        return State;
    }

    public T GetFeatureValue<T>(CCSPlayerController player, string feature)
    {
        CheckKey(feature);
        ValueReads++;
        return (T)(object)Value;
    }

    private static void CheckKey(string feature)
    {
        if (feature != "Healthshot") throw new ArgumentException("Expected the Healthshot feature key.", nameof(feature));
    }
}
