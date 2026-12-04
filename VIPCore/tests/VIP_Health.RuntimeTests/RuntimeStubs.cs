using CounterStrikeSharp.API.Core;
using VipCoreApi;
using static VipCoreApi.IVipCoreApi;

namespace CounterStrikeSharp.API.Core
{
    public abstract class BasePlugin
    {
        public abstract string ModuleAuthor { get; }
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
    }

    public sealed class CCSPlayerController
    {
        public PawnHandle PlayerPawn { get; } = new();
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

    public sealed class CCSPlayerPawn
    {
        private int _health = 100;
        private int _maxHealth = 100;
        public bool IsValid { get; set; } = true;
        public int HealthWrites { get; private set; }
        public int MaxHealthWrites { get; private set; }
        public int Notifications { get; set; }
        public int Health
        {
            get => _health;
            set { HealthWrites++; _health = value; }
        }

        public int MaxHealth
        {
            get => _maxHealth;
            set { MaxHealthWrites++; _maxHealth = value; }
        }
    }
}

namespace CounterStrikeSharp.API
{
    public static class Utilities
    {
        public static void SetStateChanged(CCSPlayerPawn pawn, string className, string fieldName)
        {
            if (!pawn.IsValid || className != "CBaseEntity" || fieldName != "m_iHealth")
                throw new InvalidOperationException("Unexpected network update.");
            pawn.Notifications++;
        }
    }
}

namespace CounterStrikeSharp.API.Modules.Memory { }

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
    public bool EmptyGroups { get; set; }
    public bool GloballyDisabled { get; set; }
    public FeatureState State { get; set; } = FeatureState.Enabled;
    public int Value { get; set; } = 100;

    public void PlayerSpawn(CCSPlayerController player) => OnPlayerSpawn?.Invoke(player);

    public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
    {
        if (Registered != null) yield return (Registered.Feature, EmptyGroups ? (object)string.Empty : Value);
    }

    public bool IsClientVip(CCSPlayerController player) => ActiveVip && CoreEnabled;

    public void RegisterFeature(VipFeatureBase feature, FeatureType type)
    {
        CheckKey(feature.Feature);
        if (type != FeatureType.Toggle) throw new InvalidOperationException("Health must be a toggle.");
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
        SpawnEntries++;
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
        if (feature != "Health") throw new ArgumentException("Expected the Health feature key.", nameof(feature));
    }
}
