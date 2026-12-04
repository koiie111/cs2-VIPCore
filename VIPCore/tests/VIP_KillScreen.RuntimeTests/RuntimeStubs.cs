using CounterStrikeSharp.API.Core;
using VipCoreApi;
using CounterStrikeSharp.API.Modules.Timers;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CounterStrikeSharp.API.Modules.Timers
{
    public enum TimerFlags { REPEAT }

    public class Timer(Action callback)
    {
        public bool Killed { get; private set; }
        public void Kill() => Killed = true;
        public void Tick() { if (!Killed) callback(); }
    }
}

namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static float CurrentTime { get; set; }
    }

    public static class Utilities
    {
        public static void SetStateChanged(Pawn pawn, string className, string field)
        {
            if (className != "CCSPlayerPawn" || field != "m_flHealthShotBoostExpirationTime")
                throw new InvalidOperationException("Unexpected network field");
            pawn.Notifications++;
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public enum HookResult { Continue, Stop }
    public enum HookMode { Pre, Post }
    public class GameEventInfo;

    public class BasePlugin
    {
        public virtual string ModuleName => "";
        public virtual string ModuleAuthor => "";
        public virtual string ModuleVersion => "";
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }

        public Delegate? Hook { get; private set; }
        public bool FailHook { get; set; }
        public List<Timer> Timers { get; } = [];

        public Timer AddTimer(float interval, Action callback, TimerFlags flags)
        {
            if (interval <= 0 || flags != TimerFlags.REPEAT) throw new InvalidOperationException("Unexpected retry");
            var timer = new Timer(callback);
            Timers.Add(timer);
            return timer;
        }

        public void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode)
        {
            if (mode != HookMode.Post || Hook != null) throw new InvalidOperationException("Unexpected hook");
            Hook = handler;
            if (FailHook) throw new InvalidOperationException("Hook registration failed");
        }

        public void DeregisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode)
        {
            if (mode == HookMode.Post && Equals(Hook, handler)) Hook = null;
        }
    }

    public sealed class EventPlayerDeath(CCSPlayerController? attacker, CCSPlayerController? victim)
    {
        public int AttackerReads { get; private set; }
        public int VictimReads { get; private set; }
        public CCSPlayerController? Attacker { get { AttackerReads++; return attacker; } }
        public CCSPlayerController? Userid { get { VictimReads++; return victim; } }
    }

    public sealed record CCSPlayerController(int EntityId)
    {
        public bool IsValid { get; set; } = true;
        public Pawn? Pawn { get; set; } = new();
        public int PawnReads { get; private set; }
        public int NameReads { get; private set; }
        public string PlayerName { get { NameReads++; return "same name"; } }
        public (Pawn? Value, bool IsSet) PlayerPawn { get { PawnReads++; return (Pawn, Pawn != null); } }

        public bool Equals(CCSPlayerController? other) => EntityId == other?.EntityId;
        public override int GetHashCode() => EntityId;
    }

    public sealed class Pawn
    {
        private float _expiration;
        public bool IsValid { get; set; } = true;
        public int Writes { get; private set; }
        public int Notifications { get; set; }
        public float HealthShotBoostExpirationTime { get => _expiration; set { Writes++; _expiration = value; } }
    }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public class PluginCapability<T>(string name) where T : class
    {
        public static Func<T?>? Provider { get; set; }
        public T? Get() => (Provider ?? throw new KeyNotFoundException(name))();
    }
}

namespace VipCoreApi
{
    public interface IVipCoreApi
    {
        public enum FeatureState { Enabled, Disabled }
        event Action<CCSPlayerController>? OnPlayerSpawn;
        event Action<CCSPlayerController, string>? PlayerLoaded;
        event Action<CCSPlayerController, string>? PlayerRemoved;
        IEnumerable<(string feature, object value)> GetAllRegisteredFeatures();
        void RegisterFeature(VipFeatureBase feature);
        void UnRegisterFeature(VipFeatureBase feature);
        bool IsClientVip(CCSPlayerController player);
        bool PlayerHasFeature(CCSPlayerController player, string feature);
        FeatureState GetPlayerFeatureState(CCSPlayerController player, string feature);
        T GetFeatureValue<T>(CCSPlayerController player, string feature);
    }
}

namespace VipCoreApi
{
    public abstract class VipFeatureBase
    {
        protected VipFeatureBase(IVipCoreApi api)
        {
            Api = api;
            api.OnPlayerSpawn += OnPlayerSpawn;
            api.PlayerLoaded += OnPlayerLoaded;
            api.PlayerRemoved += OnPlayerRemoved;
        }

        public IVipCoreApi Api { get; }
        public abstract string Feature { get; }
        public virtual void OnPlayerSpawn(CCSPlayerController player) { }
        public virtual void OnPlayerLoaded(CCSPlayerController player, string group) { }
        public virtual void OnPlayerRemoved(CCSPlayerController player, string group) { }
        protected bool IsClientVip(CCSPlayerController player) => Api.IsClientVip(player);
        protected bool PlayerHasFeature(CCSPlayerController player) => Api.PlayerHasFeature(player, Feature);
        protected IVipCoreApi.FeatureState GetPlayerFeatureState(CCSPlayerController player) => Api.GetPlayerFeatureState(player, Feature);
        protected T GetFeatureValue<T>(CCSPlayerController player) => Api.GetFeatureValue<T>(player, Feature);
    }
}
