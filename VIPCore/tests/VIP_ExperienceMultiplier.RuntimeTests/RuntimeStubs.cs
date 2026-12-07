using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using Microsoft.Extensions.Logging;
using static VipCoreApi.IVipCoreApi;

namespace CounterStrikeSharp.API
{
    public static class Server
    {
        private static readonly Queue<Action> Pending = new();
        public static void NextWorldUpdate(Action callback) => Pending.Enqueue(callback);

        public static void RunWorldUpdate()
        {
            while (Pending.TryDequeue(out var callback)) callback();
        }
    }

    public static class Utilities
    {
        public static CCSPlayerController[] Players = [];
        public static int Enumerations;

        public static CCSPlayerController[] GetPlayers()
        {
            Enumerations++;
            return Players;
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public class BasePlugin
    {
        private Listeners.OnClientDisconnect? _disconnect;

        public Logger Logger { get; } = new();
        public virtual string ModuleAuthor => "";
        public virtual string ModuleName => "";
        public virtual string ModuleVersion => "";
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
        public void RegisterEventHandler<T>(Func<T, object, HookResult> callback) { }
        public bool FailListenerRegistration;
        public void RegisterListener(Listeners.OnClientDisconnect callback)
        {
            if (FailListenerRegistration) throw new InvalidOperationException("Listener registration failed");
            _disconnect += callback;
        }
        public void RemoveListener(Listeners.OnClientDisconnect callback) => _disconnect -= callback;
        public void Disconnect(int slot) => _disconnect?.Invoke(slot);
        public int DisconnectSubscribers => _disconnect?.GetInvocationList().Length ?? 0;
    }

    public class CCSPlayerController(int slot)
    {
        public int SlotReads;
        public int Slot
        {
            get
            {
                SlotReads++;
                return slot;
            }
        }

        public bool IsValid { get; set; } = true;
        public bool IsBot { get; set; }
        public bool IsHLTV { get; set; }
        public bool IsVip { get; set; }
        public float? Multiplier { get; set; }
        public FeatureState State { get; set; }
    }

    public static class Listeners
    {
        public delegate void OnClientDisconnect(int slot);
    }

    public enum HookResult { Continue }
    public class EventPlayerDisconnect { public CCSPlayerController? Userid; }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public class PluginCapability<T>(string name) where T : class
    {
        public static T? Provider { get; set; }
        public static bool ThrowWhenMissing { get; set; }

        public T? Get() => Provider ?? (ThrowWhenMissing ? throw new KeyNotFoundException(name) : null);
    }
}

namespace Microsoft.Extensions.Logging
{
    public class Logger
    {
        public int Warnings;
        public void LogWarning(string message, params object[] args) => Warnings++;
        public void LogWarning(Exception exception, string message, params object[] args) => Warnings++;
    }
}

namespace RanksApi
{
    public interface IRanksApi
    {
        static PluginCapability<IRanksApi> Capability { get; } = new("ranks:core");
        event Func<CCSPlayerController, int, int?>? PlayerExperienceChanged;
    }

    public class Ranks : IRanksApi
    {
        public event Func<CCSPlayerController, int, int?>? PlayerExperienceChanged;
        public int Subscribers => PlayerExperienceChanged?.GetInvocationList().Length ?? 0;
        public int Apply(CCSPlayerController player, int xp) => PlayerExperienceChanged?.Invoke(player, xp) ?? xp;
    }
}

namespace VipCoreApi
{
    public interface IVipCoreApi
    {
        enum FeatureState { Enabled, Disabled, NoAccess }
        enum FeatureType { Toggle }

        event Action<CCSPlayerController>? OnPlayerSpawn;
        event Action<CCSPlayerController, string>? PlayerLoaded;
        event Action<CCSPlayerController, string>? PlayerRemoved;
        IEnumerable<(string feature, object value)> GetAllRegisteredFeatures();
        void RegisterFeature(VipFeatureBase feature, FeatureType type = FeatureType.Toggle);
        void UnRegisterFeature(VipFeatureBase feature);
        bool IsClientVip(CCSPlayerController player);
        bool PlayerHasFeature(CCSPlayerController player, string feature);
        FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature);
        T GetFeatureValue<T>(CCSPlayerController player, string feature);
    }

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
        public virtual void OnSelectItem(CCSPlayerController player, FeatureState state) { }
        public virtual void OnPlayerSpawn(CCSPlayerController player) { }
        public virtual void OnPlayerLoaded(CCSPlayerController player, string group) { }
        public virtual void OnPlayerRemoved(CCSPlayerController player, string group) { }
        public bool IsClientVip(CCSPlayerController player) => Api.IsClientVip(player);
        public bool PlayerHasFeature(CCSPlayerController player) => Api.PlayerHasFeature(player, Feature);
        public FeatureState GetPlayerFeatureState(CCSPlayerController player) => Api.GetPlayerFeatureState(player, Feature);
        public T GetFeatureValue<T>(CCSPlayerController player) => Api.GetFeatureValue<T>(player, Feature);
    }

    public class LegacyVip : IVipCoreApi
    {
        public event Action<CCSPlayerController>? OnPlayerSpawn;
        public event Action<CCSPlayerController, string>? PlayerLoaded;
        public event Action<CCSPlayerController, string>? PlayerRemoved;
        public VipFeatureBase? Registered { get; private set; }
        public int SpawnSubscribers => OnPlayerSpawn?.GetInvocationList().Length ?? 0;
        public int Subscribers => SpawnSubscribers + (PlayerLoaded?.GetInvocationList().Length ?? 0) +
            (PlayerRemoved?.GetInvocationList().Length ?? 0);
        public int ValueReads;
        public int ApiReads;
        public bool CoreEnabled = true;
        public bool Available = true;
        public bool FailRegistration;
        public bool BadValue;

        // Old VIPCore returned all configured keys, including those with no registered owner.
        public virtual IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
        {
            yield return ("exp_multiplier", 2f);
        }

        public void RegisterFeature(VipFeatureBase feature, FeatureType type)
        {
            if (Registered != null) return;
            Registered = feature;
            if (FailRegistration) throw new InvalidOperationException("Registration failed");
        }

        public void UnRegisterFeature(VipFeatureBase feature)
        {
            if (ReferenceEquals(Registered, feature)) Registered = null;
        }

        public void Spawn(CCSPlayerController player) => OnPlayerSpawn?.Invoke(player);
        public void LoadPlayer(CCSPlayerController player) => PlayerLoaded?.Invoke(player, "VIP");
        public void RemovePlayer(CCSPlayerController player) => PlayerRemoved?.Invoke(player, "VIP");

        public void Select(CCSPlayerController player, FeatureState state)
        {
            player.State = state;
            Registered!.OnSelectItem(player, state);
        }

        public bool IsClientVip(CCSPlayerController player)
        {
            ApiReads++;
            return CoreEnabled && player.IsVip;
        }

        public bool PlayerHasFeature(CCSPlayerController player, string feature)
        {
            ApiReads++;
            return Available && player.IsVip && player.Multiplier.HasValue;
        }

        public FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature)
        {
            ApiReads++;
            return player.State;
        }

        public T GetFeatureValue<T>(CCSPlayerController player, string feature)
        {
            ApiReads++;
            ValueReads++;
            if (BadValue) throw new System.Text.Json.JsonException("Bad multiplier");
            return (T)(object)player.Multiplier!.Value;
        }
    }

    public class ReloadVip : LegacyVip
    {
        public event Action? ConfigReloaded;
        public int ReloadSubscribers => ConfigReloaded?.GetInvocationList().Length ?? 0;
        public void Reload() => ConfigReloaded?.Invoke();
    }

    public class CurrentVip : ReloadVip
    {
        public override IEnumerable<(string feature, object value)> GetAllRegisteredFeatures()
        {
            if (Registered != null) yield return (Registered.Feature, 2f);
        }

        public event Action<CCSPlayerController, string, FeatureState>? PlayerFeatureStateSet;
        public event Action? FeatureAvailabilityChanged;
        public int OptionalSubscribers => ReloadSubscribers + (PlayerFeatureStateSet?.GetInvocationList().Length ?? 0) +
            (FeatureAvailabilityChanged?.GetInvocationList().Length ?? 0);

        public void SetState(CCSPlayerController player, string key, FeatureState state)
        {
            if (key == "exp_multiplier") player.State = state;
            PlayerFeatureStateSet?.Invoke(player, key, state);
        }

        public void NotifyAvailability() => FeatureAvailabilityChanged?.Invoke();
    }
}
