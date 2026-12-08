using Vector3 = System.Numerics.Vector3;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Utils;
using static VipCoreApi.IVipCoreApi;

namespace CounterStrikeSharp.API
{
    internal static class Server
    {
        private static readonly Queue<Action> WorldUpdates = new();
        public static double TickedTime { get; set; }
        public static int MaxPlayers { get; set; } = 128;
        internal static int PendingWorldUpdates => WorldUpdates.Count;
        public static void NextWorldUpdate(Action callback) => WorldUpdates.Enqueue(callback);

        internal static void RunWorldUpdate()
        {
            var count = WorldUpdates.Count;
            for (var i = 0; i < count; i++) WorldUpdates.Dequeue()();
        }

        internal static void Reset()
        {
            WorldUpdates.Clear();
            TickedTime = 0;
            MaxPlayers = 128;
        }
    }

    internal static class Application
    {
        public static string RootDirectory { get; set; } = "";
    }

    internal static class Utilities
    {
        public const int MaxEdicts = 1 << 14;
        internal static readonly List<CCSPlayerController> Players = new();
        internal static readonly List<CParticleSystem> Particles = new();
        internal static uint NextParticleIndex = 1000;
        internal static uint NextSerial = 1;
        internal static int CreateAttempts;
        internal static int PlayerWalks;
        internal static bool FailCreate;
        internal static Action<CParticleSystem>? OnSpawn;
        internal static Action<CParticleSystem>? OnStart;
        internal static Action<CParticleSystem>? OnDestroy;
        internal static bool DeferRemove;
        internal static uint Raw(uint index) => (NextSerial++ << 15) | index;
        public static CCSPlayerController? GetPlayerFromSlot(int slot) =>
            Players.Find(player => player.Slot == slot && player.IsValid);

        public static List<CCSPlayerController> GetPlayers()
        {
            PlayerWalks++;
            return new(Players);
        }

        public static T? CreateEntityByName<T>(string name) where T : CEntityInstance, new()
        {
            CreateAttempts++;
            if (FailCreate) return null;
            var entity = new T { EntityHandle = new(Raw(NextParticleIndex++)), DesignerName = name };
            if (entity is CParticleSystem particle) Particles.Add(particle);
            return entity;
        }

        internal static void Reset()
        {
            Players.Clear();
            Particles.Clear();
            CEntityInstance.Entities.Clear();
            NextParticleIndex = 1000;
            NextSerial = 1;
            CreateAttempts = PlayerWalks = 0;
            FailCreate = DeferRemove = false;
            OnSpawn = OnStart = OnDestroy = null;
        }
    }
}

namespace CounterStrikeSharp.API.Modules.Utils
{
    public sealed class CHandle<T>(uint raw = uint.MaxValue) where T : CEntityInstance
    {
        public uint Raw { get; } = raw;
        public uint Index => Raw & 0x7fff;
        public bool IsValid => Raw != uint.MaxValue;
        public T? Value => CEntityInstance.Entities.GetValueOrDefault(Index) is T entity && entity.EntityHandle.Raw == Raw
            ? entity : null;
    }

    public sealed record Vector(float X = 0, float Y = 0, float Z = 0);
    public sealed record QAngle(float X = 0, float Y = 0, float Z = 0);
    public enum CsTeam { None, Spectator, Terrorist, CounterTerrorist }
}

namespace CounterStrikeSharp.API.Modules.Cvars
{
    public sealed class ConVar
    {
        internal static readonly ConVar Ffa = new();
        internal bool Value;
        public static ConVar? Find(string name) => name == "mp_teammates_are_enemies" ? Ffa : null;
        public T GetPrimitiveValue<T>() => (T)(object)Value;
    }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public sealed class PluginCapability<T>(string name) where T : class
    {
        internal static Func<T?>? Provider;
        public T? Get() => Provider is { } provider ? provider() : throw new KeyNotFoundException(name);
    }
}

namespace CounterStrikeSharp.API.Core
{
    public enum HookResult { Continue }
    public enum HookMode { Pre, Post }
    public enum HitGroup_t { HITGROUP_GENERIC, HITGROUP_HEAD }

    public class CEntityInstance
    {
        internal static readonly Dictionary<uint, CEntityInstance> Entities = new();
        private CHandle<CEntityInstance> _handle = new();
        public CHandle<CEntityInstance> EntityHandle
        {
            get => _handle;
            init
            {
                _handle = value;
                Entities[value.Index] = this;
            }
        }
        public uint Index => EntityHandle.Index;
        public bool IsValid => ReferenceEquals(EntityHandle.Value, this);
        public string DesignerName { get; init; } = "";
        public void Remove()
        {
            if (!IsValid) throw new InvalidOperationException("Tried to remove an invalid/stale entity");
            if (this is CParticleSystem particle)
            {
                particle.Calls.Add("Remove");
                if (Utilities.DeferRemove) return;
            }
            Invalidate();
        }
        internal void Invalidate()
        {
            if (IsValid) Entities.Remove(Index);
        }
    }

    public class CBaseEntity : CEntityInstance
    {
        public Vector? AbsOrigin { get; set; } = new();
    }

    public class CBasePlayerPawn : CBaseEntity
    {
        public CPlayer_ObserverServices? ObserverServices { get; set; }
    }

    public sealed class CCSPlayerPawn : CBasePlayerPawn
    {
        public Vector ViewOffset { get; set; } = new();
        public QAngle EyeAngles { get; set; } = new();
    }

    public sealed class CPlayer_ObserverServices
    {
        public CHandle<CBaseEntity> ObserverTarget { get; set; } = new();
    }

    public sealed class CCSPlayerController : CBaseEntity
    {
        public int Slot { get; init; }
        public ulong SteamID { get; init; }
        public bool IsBot { get; set; }
        public bool IsHLTV { get; set; }
        public bool PawnIsAlive { get; set; } = true;
        public CsTeam Team { get; set; } = CsTeam.Terrorist;
        public CHandle<CCSPlayerPawn> PlayerPawn { get; set; } = new();
        public CHandle<CBasePlayerPawn> Pawn { get; set; } = new();
    }

    public sealed class CParticleSystem : CBaseEntity
    {
        internal readonly List<string> Calls = new();
        internal readonly List<(Vector3? Position, Vector3? Angles, Vector3? Velocity)> Poses = new();
        public string EffectName { get; set; } = "";
        public bool StartActive { get; set; }
        public void Teleport(Vector position, QAngle angles, Vector velocity) => Teleport(
            new Vector3(position.X, position.Y, position.Z), new Vector3(angles.X, angles.Y, angles.Z),
            new Vector3(velocity.X, velocity.Y, velocity.Z));
        public void Teleport(Vector3? position, Vector3? angles, Vector3? velocity)
        {
            RequireValid();
            Calls.Add("Teleport");
            Poses.Add((position, angles, velocity));
        }
        public void DispatchSpawn()
        {
            RequireValid();
            Calls.Add("Spawn");
            Utilities.OnSpawn?.Invoke(this);
        }
        public void AcceptInput(string input)
        {
            RequireValid();
            Calls.Add(input);
            if (input == "Start") Utilities.OnStart?.Invoke(this);
            if (input == "DestroyImmediately") Utilities.OnDestroy?.Invoke(this);
        }
        private void RequireValid()
        {
            if (!IsValid) throw new InvalidOperationException("Native call on an invalid/stale particle");
        }
    }

    // Like the CSS 1.0.376 ABI this optional bit vector is one pointer, zero for ordinary clients.
    public readonly struct CFixedBitVecBase(nint storage)
    {
        public void Remove(int index) => ((HashSet<int>)System.Runtime.InteropServices.GCHandle.FromIntPtr(storage).Target!).Remove(index);
    }

    public sealed class CCheckTransmitInfo
    {
        public HashSet<int> TransmitEntities { get; } = new();
        public CFixedBitVecBase TransmitAlways;
    }

    public sealed class CCheckTransmitInfoList(params (CCheckTransmitInfo info, CCSPlayerController? player)[] entries)
        : IEnumerable<(CCheckTransmitInfo info, CCSPlayerController? player)>
    {
        public int Count => entries.Length;
        public (CCheckTransmitInfo info, CCSPlayerController? player) this[int index] => entries[index];
        public IEnumerator<(CCheckTransmitInfo, CCSPlayerController?)> GetEnumerator() =>
            ((IEnumerable<(CCheckTransmitInfo, CCSPlayerController?)>)entries).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class ResourceManifest
    {
        internal readonly List<string> Resources = new();
        public void AddResource(string path) => Resources.Add(path);
    }

    public sealed class GameEventInfo;
    public abstract class GameEvent;
    public sealed class EventPlayerHurt(CCSPlayerController? attacker, CCSPlayerController? victim,
        string weapon = "ak47", int hitgroup = 0) : GameEvent
    {
        public CCSPlayerController? Attacker => attacker;
        public CCSPlayerController? Userid => victim;
        public string Weapon => weapon;
        public int Hitgroup => hitgroup;
    }
    public sealed class EventPlayerDeath(CCSPlayerController? player) : GameEvent
    {
        public CCSPlayerController? Userid => player;
    }
    public sealed class EventRoundEnd : GameEvent;

    public static class Listeners
    {
        public delegate void OnTick();
        public delegate void CheckTransmit(CCheckTransmitInfoList list);
        public delegate void OnMapStart(string map);
        public delegate void OnMapEnd();
        public delegate void OnClientPutInServer(int slot);
        public delegate void OnClientDisconnectPost(int slot);
        public delegate void OnServerPrecacheResources(ResourceManifest manifest);
    }

    public abstract class BasePlugin
    {
        private readonly Dictionary<Type, List<Delegate>> _listeners = new();
        private readonly Dictionary<Type, int> _dispatchDepth = new();
        private readonly Dictionary<(Type, HookMode), Delegate> _events = new();
        internal readonly List<Modules.Timers.Timer> Timers = new();
        internal readonly List<string> Logs = new();
        internal int HotRegistrations;
        internal int HotRemovals;

        public object Logger => Logs;
        public abstract string ModuleAuthor { get; }
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        public abstract string ModuleDescription { get; }
        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }

        public delegate HookResult GameEventHandler<T>(T ev, GameEventInfo info) where T : GameEvent;
        public void RegisterEventHandler<T>(GameEventHandler<T> handler, HookMode mode = HookMode.Post)
            where T : GameEvent => _events.Add((typeof(T), mode), handler);
        public void DeregisterEventHandler<T>(GameEventHandler<T> handler, HookMode mode = HookMode.Post)
            where T : GameEvent
        {
            var key = (typeof(T), mode);
            if (Equals(handler, _events.GetValueOrDefault(key))) _events.Remove(key);
        }
        internal int EventCount => _events.Count;
        internal HookResult? Fire<T>(T ev, HookMode mode = HookMode.Post) where T : GameEvent =>
            (_events.GetValueOrDefault((typeof(T), mode)) as GameEventHandler<T>)?.Invoke(ev, new());

        public void RegisterListener<T>(T listener) where T : Delegate
        {
            GuardDispatch<T>();
            if (!_listeners.TryGetValue(typeof(T), out var list)) _listeners.Add(typeof(T), list = new());
            if (list.Contains(listener)) throw new InvalidOperationException($"Duplicate {typeof(T).Name} listener");
            list.Add(listener);
            if (IsHot<T>()) HotRegistrations++;
        }
        public void RemoveListener<T>(T listener) where T : Delegate
        {
            GuardDispatch<T>();
            if (_listeners.TryGetValue(typeof(T), out var list) && list.Remove(listener) && IsHot<T>()) HotRemovals++;
        }
        private static bool IsHot<T>() => typeof(T) == typeof(Listeners.OnTick) || typeof(T) == typeof(Listeners.CheckTransmit);
        internal int ListenerCount<T>() where T : Delegate => _listeners.GetValueOrDefault(typeof(T))?.Count ?? 0;
        internal int ListenerCount() => _listeners.Values.Sum(list => list.Count);
        private void GuardDispatch<T>() where T : Delegate
        {
            if (_dispatchDepth.GetValueOrDefault(typeof(T)) != 0)
                throw new InvalidOperationException($"Mutated {typeof(T).Name} listeners in their dispatch");
        }
        internal void Invoke<T>(Action<T> call) where T : Delegate
        {
            if (!_listeners.TryGetValue(typeof(T), out var list)) return;
            _dispatchDepth[typeof(T)] = _dispatchDepth.GetValueOrDefault(typeof(T)) + 1;
            try
            {
                foreach (var callback in list) call((T)callback);
            }
            finally
            {
                _dispatchDepth[typeof(T)]--;
            }
        }

        public Modules.Timers.Timer AddTimer(float interval, Action callback,
            Modules.Timers.TimerFlags flags = 0)
        {
            var timer = new Modules.Timers.Timer(API.Server.TickedTime + interval, callback, flags);
            Timers.Add(timer);
            return timer;
        }
        internal void RunTimers()
        {
            foreach (var timer in Timers.ToArray()) timer.RunDue();
        }
        internal void StopMapTimers()
        {
            foreach (var timer in Timers)
                if (timer.StopOnMapChange) timer.Kill();
        }
    }
}

namespace CounterStrikeSharp.API.Modules.Menu
{
    public sealed class ChatMenuOption;
    public interface IMenu
    {
        ChatMenuOption AddMenuOption(string name, Action<CCSPlayerController, ChatMenuOption> callback, bool disabled = false);
        void Open(CCSPlayerController player);
    }
}

namespace CounterStrikeSharp.API.Modules.Timers
{
    [Flags]
    public enum TimerFlags { REPEAT = 1, STOP_ON_MAPCHANGE = 2 }
    public sealed class Timer(double deadline, Action callback, TimerFlags flags)
    {
        private bool _active = true;
        internal bool StopOnMapChange => flags.HasFlag(TimerFlags.STOP_ON_MAPCHANGE);
        public void Kill() => _active = false;
        internal void RunDue()
        {
            if (!_active || Server.TickedTime < deadline) return;
            _active = false;
            callback();
        }
    }
}

namespace Microsoft.Extensions.Logging
{
    internal static class LoggerExtensions
    {
        public static void LogError(this object logger, string message, params object[] args) =>
            ((List<string>)logger).Add(message);
        public static void LogError(this object logger, Exception exception, string message, params object[] args) =>
            ((List<string>)logger).Add($"{message} ({exception.GetType().Name})");
    }
}

namespace VipCoreApi
{
    public interface IVipCoreApi
    {
        enum FeatureType { Toggle, Selectable, Hide }
        enum FeatureState { Enabled, Disabled, NoAccess }
        event Action? OnCoreReady;
        event Action<CCSPlayerController>? OnPlayerSpawn;
        event Action<CCSPlayerController, string>? PlayerLoaded;
        event Action<CCSPlayerController, string>? PlayerRemoved;
        string CoreConfigDirectory { get; }
        void RegisterFeature(VipFeatureBase feature, FeatureType type);
        void UnRegisterFeature(VipFeatureBase feature);
    }

    public abstract class VipFeatureBase
    {
        public IVipCoreApi Api { get; set; }
        private FakeCore Core => (FakeCore)Api;
        public abstract string Feature { get; }

        protected VipFeatureBase(IVipCoreApi api)
        {
            Api = api;
            api.OnPlayerSpawn += OnPlayerSpawn;
            api.PlayerLoaded += OnPlayerLoaded;
            api.PlayerRemoved += OnPlayerRemoved;
        }

        public virtual void OnPlayerSpawn(CCSPlayerController player) { }
        public virtual void OnPlayerLoaded(CCSPlayerController player, string group) { }
        public virtual void OnPlayerRemoved(CCSPlayerController player, string group) { }
        public virtual void OnSelectItem(CCSPlayerController player, FeatureState state) { }
        public bool IsClientVip(CCSPlayerController player)
        {
            Core.VipReads++;
            return Core.Groups.ContainsKey(player.SteamID);
        }
        public bool PlayerHasFeature(CCSPlayerController player)
        {
            Core.AccessReads++;
            return Core.Available && Core.Groups.TryGetValue(player.SteamID, out var group) && Core.Entries.ContainsKey(group);
        }
        public FeatureState GetPlayerFeatureState(CCSPlayerController player)
        {
            Core.StateReads++;
            return Core.States.GetValueOrDefault(player.SteamID, FeatureState.Enabled);
        }
        public string GetClientVipGroup(CCSPlayerController player) => Core.Groups[player.SteamID];
        public T GetFeatureValue<T>(CCSPlayerController player)
        {
            Core.ValueReads++;
            return JsonSerializer.Deserialize<T>(Core.Entries[Core.Groups[player.SteamID]])!;
        }
        public T GetPlayerCookie<T>(ulong steamId, string key)
        {
            Core.CookieReads++;
            return Core.Cookies.TryGetValue((steamId, key), out var value) ? (T)value : default!;
        }
        public void SetPlayerCookie<T>(ulong steamId, string key, T value)
        {
            Core.CookieWrites++;
            Core.Cookies[(steamId, key)] = value!;
        }
        public string GetTranslatedText(string key, params object[] args) =>
            args.Length == 0 ? key : $"{key}: {string.Join(", ", args)}";
        public IMenu CreateMenu(string title) => new TestMenu(Core, title);
        public void PrintToChat(CCSPlayerController player, string message) { }
    }

    internal sealed class FakeCore(string configDirectory) : IVipCoreApi
    {
        public event Action? OnCoreReady;
        public event Action<CCSPlayerController>? OnPlayerSpawn;
        public event Action<CCSPlayerController, string>? PlayerLoaded;
        public event Action<CCSPlayerController, string>? PlayerRemoved;
        public string CoreConfigDirectory => configDirectory;
        internal VipFeatureBase? Feature;
        internal FeatureType RegisteredType;
        internal TestMenu? Menu;
        internal bool Available = true;
        internal bool FailRegistration;
        internal int Registrations, Unregistrations, VipReads, AccessReads, StateReads, ValueReads, CookieReads, CookieWrites;
        internal readonly Dictionary<ulong, FeatureState> States = new();
        internal readonly Dictionary<ulong, string> Groups = new();
        internal readonly Dictionary<string, string> Entries = new();
        internal readonly Dictionary<(ulong, string), object> Cookies = new();
        internal int SubscriberCount => (OnCoreReady?.GetInvocationList().Length ?? 0) +
                                        (OnPlayerSpawn?.GetInvocationList().Length ?? 0) +
                                        (PlayerLoaded?.GetInvocationList().Length ?? 0) +
                                        (PlayerRemoved?.GetInvocationList().Length ?? 0);

        public void RegisterFeature(VipFeatureBase feature, FeatureType type)
        {
            Registrations++;
            if (Feature != null) throw new InvalidOperationException("Feature already registered");
            Feature = feature;
            RegisteredType = type;
            if (FailRegistration) throw new InvalidOperationException("Injected partial Core registration failure");
        }
        public void UnRegisterFeature(VipFeatureBase feature)
        {
            if (!ReferenceEquals(Feature, feature)) return;
            Unregistrations++;
            Feature = null;
        }
        internal void Ready() => OnCoreReady?.Invoke();
        internal void Spawn(CCSPlayerController player) => OnPlayerSpawn?.Invoke(player);
        internal void LoadPlayer(CCSPlayerController player, string group)
        {
            Groups[player.SteamID] = group;
            PlayerLoaded?.Invoke(player, group);
        }
        internal void RemovePlayer(CCSPlayerController player)
        {
            if (Groups.Remove(player.SteamID, out var group)) PlayerRemoved?.Invoke(player, group);
        }
    }

    public sealed class TestMenu : IMenu
    {
        private readonly FakeCore _core;
        private readonly List<(string Name, Action<CCSPlayerController, ChatMenuOption> Call, ChatMenuOption Option, bool Disabled)> _options = new();
        internal string Title { get; }
        internal IEnumerable<string> Names => _options.Select(option => option.Name);
        internal TestMenu(FakeCore core, string title) => (_core, Title) = (core, title);
        public ChatMenuOption AddMenuOption(string name, Action<CCSPlayerController, ChatMenuOption> callback, bool disabled = false)
        {
            var option = new ChatMenuOption();
            _options.Add((name, callback, option, disabled));
            return option;
        }
        public void Open(CCSPlayerController player) => _core.Menu = this;
        internal void Click(CCSPlayerController player, string key)
        {
            var entry = _options.First(option => option.Name == key || option.Name.StartsWith(key + ": ", StringComparison.Ordinal));
            CheckEnabled(entry.Disabled, key);
            entry.Call(player, entry.Option);
        }
        private static void CheckEnabled(bool disabled, string key)
        {
            if (disabled) throw new InvalidOperationException($"Menu option {key} is disabled");
        }
    }
}
