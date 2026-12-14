using System.Collections.Concurrent;
using CounterStrikeSharp.API.Core;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;
using VipCoreApi;

namespace CounterStrikeSharp.API
{
    static class NativeAPI { public static nint GetConcreteEntityListPointer() => 0; }

    static class Utilities
    {
        public static readonly Dictionary<int, CCSPlayerController> Players = [];
        public static CCSPlayerController? GetPlayerFromSlot(int slot) => Players.GetValueOrDefault(slot);
        public static List<CCSPlayerController> GetPlayers() => [.. Players.Values];
    }

    static class Server
    {
        public static readonly int GameThread = Environment.CurrentManagedThreadId;
        public const float TickInterval = 1f / 64;
        public static double TickedTime { get; set; }
        private static readonly ConcurrentQueue<Action> Frames = new();
        public static void NextFrame(Action callback) => Frames.Enqueue(callback);
        public static void Drain()
        {
            while (Frames.TryDequeue(out var callback)) callback();
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public sealed class CCSPlayerController(int slot, int userId, ulong steam)
    {
        public int Slot { get; } = slot;
        public int? UserId { get; } = userId;
        public ulong SteamID { get; } = steam;
        public SteamID? AuthorizedSteamID { get; set; } = new(steam);
        public bool IsValid { get; set; } = true;
        public bool IsBot { get; init; }
        public bool IsHLTV { get; init; }
    }

    public sealed record SteamID(ulong SteamId64)
    {
        public string SteamId2 => SteamId64.ToString();
        public int AccountId => (int)SteamId64;
    }

    public interface IPlayerEvent { CCSPlayerController? Userid { get; init; } }
    public sealed record EventPlayerConnectFull : IPlayerEvent { public CCSPlayerController? Userid { get; init; } }
    public sealed record EventPlayerSpawn : IPlayerEvent { public CCSPlayerController? Userid { get; init; } }
    public sealed record EventPlayerDisconnect : IPlayerEvent { public CCSPlayerController? Userid { get; init; } }
    public enum HookResult { Continue }
    public static class Listeners
    {
        public delegate void OnClientDisconnect(int slot);
        public delegate void OnClientAuthorized(int slot, SteamID steam);
        public delegate void OnMapStart(string map);
        public delegate void OnMapEnd();
    }

    public abstract class BasePlugin
    {
        private readonly Dictionary<Type, List<Delegate>> _callbacks = [];
        public readonly List<Timer> Timers = [];
        public int TimersCreated { get; private set; }
        public Microsoft.Extensions.Logging.TestLogger Logger { get; } = new();
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        public abstract string ModuleAuthor { get; }
        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
        public void RegisterEventHandler<T>(Func<T, object?, HookResult> callback) => Register(typeof(T), callback);
        public void RegisterListener<T>(T callback) where T : Delegate => Register(typeof(T), callback);
        private void Register(Type type, Delegate callback)
        {
            if (!_callbacks.TryGetValue(type, out var callbacks)) _callbacks[type] = callbacks = [];
            callbacks.Add(callback);
        }
        public void Raise<T>(T ev)
        {
            if (_callbacks.TryGetValue(typeof(T), out var callbacks))
                foreach (Func<T, object?, HookResult> callback in callbacks) callback(ev, null);
        }
        public void Listen<T>(Action<T> invoke) where T : Delegate
        {
            if (_callbacks.TryGetValue(typeof(T), out var callbacks))
                foreach (T callback in callbacks) invoke(callback);
        }

        public Timer AddTimer(float delay, Action callback)
        {
            TimersCreated++;
            var timer = new Timer(CounterStrikeSharp.API.Server.TickedTime + delay, callback);
            Timers.Add(timer);
            return timer;
        }
    }
}
namespace CounterStrikeSharp.API.Core.Attributes.Registration
{
    public sealed class ConsoleCommandAttribute(string name) : Attribute { public string Name { get; } = name; }
}
namespace CounterStrikeSharp.API.Core.Capabilities
{
    sealed class PluginCapability<T>(string name) where T : class
    {
        public string Name { get; } = name;
        public static T? Provider { get; set; }
        public T? Get() => Provider;
    }
}
namespace CounterStrikeSharp.API.Modules.Commands { public sealed class CommandInfo; }
namespace CounterStrikeSharp.API.Modules.Entities { sealed class EntitySystem; }

namespace CounterStrikeSharp.API.Modules.Timers
{
    public sealed class Timer(double due, Action callback)
    {
        public double Due { get; } = due;
        public bool Active { get; private set; } = true;
        public void Kill()
        {
            if (!Active) throw new InvalidOperationException("Timer already released");
            Active = false;
        }
        public void Fire()
        {
            Kill();
            callback();
        }
    }
}

namespace Microsoft.Extensions.Logging
{
    public sealed class TestLogger
    {
        public void LogError(Exception error, string message, params object[] args) { }
        public void LogError(string message, params object[] args) { }
    }
}

namespace VipCoreApi
{
    interface IVipCoreApi
    {
        string CoreConfigDirectory { get; }
        string ModulesConfigDirectory { get; }
        string GetDatabaseConnectionString { get; }
        bool IsClientVip(CCSPlayerController player);
        void GiveClientTemporaryVip(CCSPlayerController player, string group, int time);
        string[] GetVipGroups();
        T GetPlayerCookie<T>(ulong steamId, string feature);
        void SetPlayerCookie<T>(ulong steamId, string feature, T value);
        string GetTranslatedText(string key, params object[] args);
        void PrintToChat(CCSPlayerController player, string text);
    }
}

namespace VIP_Test
{
    public sealed record TrialSession(long Expires, string VipGroup);
    public sealed class LifetimeTrialStore(string connection)
    {
        public static Func<Task> Initialize { get; set; } = () => Task.CompletedTask;
        public static Func<string, bool, Task<TrialSession?>> Claim { get; set; } = (_, _) => Task.FromResult<TrialSession?>(null);
        public static int InitThread;
        public static int ClaimThread;
        public string Connection { get; } = connection;
        public Task InitializeAsync(CancellationToken cancellation = default)
        {
            InitThread = Environment.CurrentManagedThreadId;
            return Initialize();
        }
        public Task<TrialSession?> GetOrClaimAsync(string steamId, bool usedCookie, int duration, string group,
            int accountId, int serverId, long now, CancellationToken cancellation = default)
        {
            ClaimThread = Environment.CurrentManagedThreadId;
            return Claim(steamId, usedCookie);
        }
    }
}
