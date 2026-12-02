namespace CounterStrikeSharp.API
{
    internal static class Server
    {
        private static readonly Queue<Action> Pending = new();
        public static void NextWorldUpdate(Action callback) => Pending.Enqueue(callback);

        public static void RunWorldUpdate()
        {
            while (Pending.TryDequeue(out var callback))
                callback();
        }
    }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name) where T : class
    {
        internal static T? Provider { get; set; }
        public T? Get() => name == "vipcore:core" ? Provider : null;
    }
}

namespace CounterStrikeSharp.API.Core
{
    public enum HookResult { Continue, Stop }
    public enum HookMode { Pre, Post }
    public enum LifeState_t { LIFE_ALIVE, LIFE_DEAD }
    public sealed class GameEventInfo;

    public abstract class BasePlugin
    {
        public abstract string ModuleAuthor { get; }
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        protected object Logger { get; } = new();
        internal List<Func<EventPlayerBlind, GameEventInfo, HookResult>> Handlers { get; } = [];

        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }

        protected internal void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode)
        {
            if (mode != HookMode.Post || handler is not Func<EventPlayerBlind, GameEventInfo, HookResult> blind)
                throw new InvalidOperationException("Expected a post player_blind handler");
            Handlers.Add(blind);
        }

        internal void DisposeHandlers() => Handlers.Clear();
    }

    public sealed class EventPlayerBlind(CCSPlayerController? victim, CCSPlayerController? attacker)
    {
        public CCSPlayerController? Userid => victim;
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

    public sealed class CCSPlayerController(uint entityHandle, int team, CCSPlayerPawn? pawn = null)
        : IEquatable<CCSPlayerController>
    {
        public uint EntityHandle { get; } = entityHandle;
        public bool IsValid { get; init; } = true;
        public int TeamReads { get; private set; }
        public int PawnReads { get; private set; }

        public int Team
        {
            get
            {
                TeamReads++;
                return team;
            }
        }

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

    public sealed class CCSPlayerPawn
    {
        public bool IsValid { get; init; } = true;
        public byte LifeState { get; init; }
        public float FlashDuration { get; set; } = 4;
    }
}

namespace CounterStrikeSharp.API.Modules.Menu
{
    public interface IMenu;
}

namespace Microsoft.Extensions.Logging
{
    internal static class LoggerExtensions
    {
        public static void LogInformation(this object logger, string message, object? value) { }
    }
}
