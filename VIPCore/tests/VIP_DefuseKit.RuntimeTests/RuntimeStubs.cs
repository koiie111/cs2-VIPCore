using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static Action? Pending;
        public static void NextWorldUpdate(Action callback) => Pending = callback;
    }

    public static class Utilities
    {
        public static int Searches;
        public static CCSGameRulesProxy? Proxy;

        public static IEnumerable<T> FindAllEntitiesByDesignerName<T>(string name) where T : class
        {
            Searches++;
            if (Proxy is T proxy) yield return proxy;
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public class BasePlugin
    {
        public virtual string ModuleName => "";
        public virtual string ModuleVersion => "";
        public virtual string ModuleAuthor => "";
        public ILogger Logger => NullLogger.Instance;
        public Delegate? MapEnd;
        public List<Modules.Timers.Timer> Timers { get; } = new();
        public Modules.Timers.Timer AddTimer(float interval, Action callback, Modules.Timers.TimerFlags flags)
        {
            var timer = new Modules.Timers.Timer(callback);
            Timers.Add(timer);
            return timer;
        }
        public void RegisterListener<T>(T listener) where T : Delegate => MapEnd = listener;
        public virtual void Load(bool hotReload) { }
        public virtual void OnAllPluginsLoaded(bool hotReload) { }
        public virtual void Unload(bool hotReload) { }
    }

    public static class Listeners
    {
        public delegate void OnMapEnd();
    }

    public enum HookResult { Continue }

    public class CCSPlayerController
    {
        public bool IsValid = true;
        public Modules.Utils.CsTeam Team = Modules.Utils.CsTeam.CounterTerrorist;
        public bool PawnIsAlive = true;
        public (Pawn? Value, int Unused) PlayerPawn = (new Pawn(), 0);
    }

    public class Pawn
    {
        public bool IsValid = true;
        public int ItemReads;
        public CCSPlayer_ItemServices? Items = new(0);
        public CCSPlayer_ItemServices? ItemServices
        {
            get
            {
                ItemReads++;
                return Items;
            }
        }
    }

    public class CCSGameRulesProxy
    {
        public bool IsValid = true;
        public CCSGameRules? GameRules = new();
    }

    public class CCSGameRules
    {
        public bool WarmupPeriod;
    }

    public class CCSPlayer_ItemServices(nint handle)
    {
        public nint Handle => handle;
        public static bool Granted;
        public ref bool HasDefuser => ref Granted;
    }
}

namespace CounterStrikeSharp.API.Modules.Timers
{
    public enum TimerFlags { REPEAT }
    public sealed class Timer(Action callback)
    {
        public bool Active { get; private set; } = true;
        public void Kill() => Active = false;
        public void Fire() { if (Active) callback(); }
    }
}

namespace CounterStrikeSharp.API.Core.Capabilities
{
    public class PluginCapability<T>(string name) where T : class
    {
        public static T? Provider;
        public T Get() => Provider ?? throw new KeyNotFoundException(name);
    }
}

namespace CounterStrikeSharp.API.Modules.Utils
{
    public enum CsTeam { Spectator, Terrorist, CounterTerrorist }
}

namespace CounterStrikeSharp.API.Modules.Menu
{
    public interface IMenu;
}
