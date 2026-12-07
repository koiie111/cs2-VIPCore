using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CounterStrikeSharp.API
{
    static class Server
    {
        public static float Now;
        public static int Reads;
        public static Action? Pending;
        public static float CurrentTime { get { Reads++; return Now; } }
        public static void NextWorldUpdate(Action callback) => Pending += callback;
        public static void Flush()
        {
            var pending = Pending;
            Pending = null;
            pending?.Invoke();
        }
    }

    static class Utilities
    {
        public static readonly Dictionary<int, CCSPlayerController> Players = [];
        public static readonly List<int> Lookups = [];
        public static readonly List<CCSPlayerPawn> Changes = [];
        public static CCSPlayerController? GetPlayerFromSlot(int slot)
        {
            Lookups.Add(slot);
            return Players.GetValueOrDefault(slot);
        }

        public static void SetStateChanged(CCSPlayerPawn pawn, string @class, string field)
        {
            if (@class != "CBaseEntity" || field != "m_iHealth") throw new Exception("Wrong networked property");
            Changes.Add(pawn);
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public enum HookResult { Continue }
    public sealed class GameEventInfo;
    public record EventPlayerHurt(CCSPlayerController? Userid, int DmgHealth);
    public record EventPlayerSpawn(CCSPlayerController? Userid);
    public record EventPlayerDeath(CCSPlayerController? Userid);
    public static class Listeners
    {
        public delegate void OnMapStart(string map);
        public delegate void OnClientConnected(int slot);
        public delegate void OnClientDisconnectPost(int slot);
    }

    public sealed class CCSPlayerPawn
    {
        public bool IsValid = true;
        public int Health = 40;
        public int MaxHealth = 100;
    }

    public sealed class CCSPlayerController(int slot)
    {
        public int Slot { get; } = slot;
        public bool IsValid = true;
        public bool PawnIsAlive = true;
        public string Group = "QA";
        public bool Vip = true;
        public bool HasFeature = true;
        public bool Enabled = true;
        public PlayerConnectedState Connected = PlayerConnectedState.Connected;
        public PawnHandle PlayerPawn { get; } = new();
    }

    public sealed class PawnHandle
    {
        public CCSPlayerPawn Pawn = new();
        public int Reads;
        public CCSPlayerPawn Value { get { Reads++; return Pawn; } }
    }

    public abstract class BasePlugin
    {
        public abstract string ModuleName { get; }
        public abstract string ModuleAuthor { get; }
        public abstract string ModuleVersion { get; }
        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
        public object Logger { get; } = new();
        public readonly List<Timer> Timers = [];
        private readonly Dictionary<Type, Delegate> _callbacks = [];
        public delegate HookResult GameHandler<in T>(T ev, GameEventInfo info);

        public Timer AddTimer(float interval, Action callback, Modules.Timers.TimerFlags flags)
        {
            if (interval != 0.1f || flags != Modules.Timers.TimerFlags.REPEAT)
                throw new Exception("Polling cadence changed");
            var timer = new Timer(callback);
            Timers.Add(timer);
            return timer;
        }

        public void RegisterListener<T>(T listener) where T : Delegate => _callbacks.Add(typeof(T), listener);
        public void RegisterEventHandler<T>(GameHandler<T> handler) => _callbacks.Add(typeof(T), handler);
        public void Fire<T>(T ev) => ((GameHandler<T>)_callbacks[typeof(T)])(ev, new GameEventInfo());
        public T Listener<T>() where T : Delegate => (T)_callbacks[typeof(T)];
    }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name) where T : class
    {
        public static T? Provider;
        public T? Get() => name == "vipcore:core" ? Provider : null;
    }
}

namespace CounterStrikeSharp.API.Modules.Utils
{
    public enum PlayerConnectedState { Connected, Disconnected }
}

namespace CounterStrikeSharp.API.Modules.Timers
{
    public enum TimerFlags { REPEAT }
    public sealed class Timer(Action callback)
    {
        public bool Killed { get; private set; }
        public void Kill() => Killed = true;
        public void Run() { if (!Killed) callback(); }
    }
}

namespace CounterStrikeSharp.API.Modules.Menu
{
    public interface IMenu;
}

namespace Microsoft.Extensions.Logging
{
    static class LoggerExtensions
    {
        public static void LogInformation(this object logger, string message, object values) { }
    }
}
