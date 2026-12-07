namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name) where T : class
    {
        internal static T? Provider { get; set; }
        internal static bool ProviderRegistered { get; set; }
        public T? Get() => ProviderRegistered && name == "vipcore:core"
            ? Provider
            : throw new KeyNotFoundException(name);
    }
}

namespace CounterStrikeSharp.API.Core
{
    using CounterStrikeSharp.API.Modules.Timers;
    public enum HookResult { Continue, Stop }
    public enum HookMode { Pre, Post }
    public sealed class GameEventInfo;

    public abstract class BasePlugin
    {
        public abstract string ModuleAuthor { get; }
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        internal List<Func<EventPlayerHurt, GameEventInfo, HookResult>> Handlers { get; } = [];
        public List<Timer> Timers { get; } = [];
        protected Timer AddTimer(float interval, Action callback, TimerFlags flags)
        {
            if (interval <= 0 || flags != TimerFlags.REPEAT) throw new InvalidOperationException();
            var timer = new Timer(callback);
            Timers.Add(timer);
            return timer;
        }

        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }

        protected internal void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode = HookMode.Post)
        {
            if (mode != HookMode.Post || handler is not Func<EventPlayerHurt, GameEventInfo, HookResult> hurt)
                throw new InvalidOperationException("Expected a post player_hurt handler");
            Handlers.Add(hurt);
        }

        internal void DisposeHandlers() => Handlers.Clear();
    }

    public sealed class EventPlayerHurt(CCSPlayerController? victim, CCSPlayerController? attacker, int damage)
    {
        public int UseridReads { get; private set; }
        public CCSPlayerController? Userid
        {
            get
            {
                UseridReads++;
                return victim;
            }
        }

        public int DamageReads { get; private set; }
        public int DmgHealth
        {
            get
            {
                DamageReads++;
                return damage;
            }
        }

        public int AttackerReads { get; private set; }
        public CCSPlayerController? Attacker
        {
            get
            {
                AttackerReads++;
                return attacker;
            }
        }
    }

    public sealed record EntityReference(CCSPlayerPawn? Value);

    public sealed class CCSPlayerController(uint entityHandle, CCSPlayerPawn? pawn = null)
        : IEquatable<CCSPlayerController>
    {
        public uint EntityHandle { get; } = entityHandle;
        public bool IsValid { get; init; } = true;
        public bool PawnIsAlive { get; init; } = true;
        public int Team { get; init; } = 2;
        public bool IsBot { get; init; }
        public int PawnReads { get; private set; }

        public EntityReference PlayerPawn
        {
            get
            {
                PawnReads++;
                return new(pawn);
            }
        }

        public bool Equals(CCSPlayerController? other) => other?.EntityHandle == EntityHandle;
        public override bool Equals(object? other) => Equals(other as CCSPlayerController);
        public override int GetHashCode() => EntityHandle.GetHashCode();
        public static bool operator ==(CCSPlayerController? left, CCSPlayerController? right) => Equals(left, right);
        public static bool operator !=(CCSPlayerController? left, CCSPlayerController? right) => !Equals(left, right);
    }

    public sealed class CCSPlayerPawn(int health, int maxHealth)
    {
        public int CurrentHealth { get; private set; } = health;
        public int HealthWrites { get; private set; }
        public int MaxHealthReads { get; private set; }
        public int StateChanges { get; private set; }

        public int Health
        {
            get => CurrentHealth;
            set
            {
                CurrentHealth = value;
                HealthWrites++;
            }
        }

        public int MaxHealth
        {
            get
            {
                MaxHealthReads++;
                return maxHealth;
            }
        }

        internal void MarkHealthChanged() => StateChanges++;
    }
}

namespace CounterStrikeSharp.API.Modules.Timers
{
    public enum TimerFlags { REPEAT }
    public sealed class Timer(Action callback)
    {
        public bool Stopped { get; private set; }
        public void Kill() => Stopped = true;
        internal void Fire() { if (!Stopped) callback(); }
    }
}

namespace CounterStrikeSharp.API.Modules.Menu
{
    public interface IMenu;
}

namespace CounterStrikeSharp.API
{
    internal static class Utilities
    {
        public static void SetStateChanged(Core.CCSPlayerPawn pawn, string className, string fieldName)
        {
            if (className != "CBaseEntity" || fieldName != "m_iHealth")
                throw new InvalidOperationException("Expected the networked health field");
            pawn.MarkHealthChanged();
        }
    }
}
