extern alias RealCss;

using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using VIP_BuyTeamWeapon;
using VipCoreApi;
using JsonStringLocalizer = RealCss::CounterStrikeSharp.API.Core.Translations.JsonStringLocalizer;

CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");

(string Command, string Entity, CsTeam Team, int Price)[] catalog =
[
    ("glock", "weapon_glock", CsTeam.Terrorist, 200),
    ("tec9", "weapon_tec9", CsTeam.Terrorist, 500),
    ("mac10", "weapon_mac10", CsTeam.Terrorist, 1050),
    ("sawedoff", "weapon_sawedoff", CsTeam.Terrorist, 1100),
    ("galil", "weapon_galilar", CsTeam.Terrorist, 1800),
    ("ak47", "weapon_ak47", CsTeam.Terrorist, 2700),
    ("sg553", "weapon_sg556", CsTeam.Terrorist, 3000),
    ("g3sg1", "weapon_g3sg1", CsTeam.Terrorist, 5000),
    ("usp", "weapon_usp_silencer", CsTeam.CounterTerrorist, 200),
    ("p2000", "weapon_hkp2000", CsTeam.CounterTerrorist, 200),
    ("fiveseven", "weapon_fiveseven", CsTeam.CounterTerrorist, 500),
    ("mp9", "weapon_mp9", CsTeam.CounterTerrorist, 1250),
    ("mag7", "weapon_mag7", CsTeam.CounterTerrorist, 1300),
    ("famas", "weapon_famas", CsTeam.CounterTerrorist, 1950),
    ("m4a1", "weapon_m4a1_silencer", CsTeam.CounterTerrorist, 2900),
    ("m4a4", "weapon_m4a1", CsTeam.CounterTerrorist, 2900),
    ("aug", "weapon_aug", CsTeam.CounterTerrorist, 3300),
    ("scar20", "weapon_scar20", CsTeam.CounterTerrorist, 5000),
];

var checks = 0;
void Check(bool condition, string scenario)
{
    checks++;
    if (!condition) throw new Exception($"Check {checks} failed: {scenario}");
}

Utilities.FailGetPlayers = true;
var startupPlugin = new BasePlugin();
var startupFeature = new BuyTeamWeapon(startupPlugin, new FakeApi(), false);
Check(startupPlugin.Commands.Keys.ToHashSet().SetEquals(
    catalog.Select(weapon => $"css_{weapon.Command}").Append("css_buyteamweapon_status")), "command registration");
startupFeature.Stop();
Utilities.FailGetPlayers = false;

foreach (var moneyFirst in new[] { true, false })
foreach (var team in new[] { CsTeam.Terrorist, CsTeam.CounterTerrorist })
foreach (var (command, entity, _, price) in catalog)
{
    var api = new FakeApi();
    var plugin = new BasePlugin();
    var player = new CCSPlayerController { Team = team };
    var moneyPlugin = new VIP_Money.VipMoney();
    CounterStrikeSharp.API.Core.Capabilities.PluginCapability<IVipCoreApi>.Provider = api;
    if (moneyFirst) moneyPlugin.OnAllPluginsLoaded(false);
    var feature = new BuyTeamWeapon(plugin, api, false);
    if (!moneyFirst) moneyPlugin.OnAllPluginsLoaded(false);
    var rules = new CCSGameRules();
    Utilities.GameRulesProxy = new() { GameRules = rules };
    var money = player.InGameMoneyServices!;
    var pawn = player.PlayerPawn.Value!;
    string scenario = $"{team} !{command} MoneyFirst={moneyFirst}";

    void Buy() => plugin.Commands[$"css_{command}"](player, new());
    void NoPurchase(int balance, int given, string reason)
    {
        money.Account = balance;
        Utilities.LastSchema = "";
        Buy();
        Check(player.Given == given && money.Account == balance && Utilities.LastSchema == "",
            $"{scenario}, {reason}");
    }

    plugin.Spawn(new() { Userid = player });
    NoPurchase(10000, 0, "before VIP spawn");
    // Start at a different balance so either order exercises the Money reset.
    money.Account = 800;
    api.Spawn(player);
    Check(money.Account == 10000, $"synchronous Money award: {scenario}");
    NoPurchase(10000, 0, "waiting for next frame");

    Server.Drain();
    Buy();
    Check(player.Given == 1 && player.LastWeapon == entity && money.Account == 10000 - price, scenario);
    Check(Utilities.LastSchema == "CCSPlayerController.m_pInGameMoneyServices", "HUD sync");

    NoPurchase(price - 1, 1, "insufficient funds");
    Check(player.Chat.Last() == "Недостаточно денег для покупки.", $"insufficient funds message: {scenario}");
    money.Account = price;
    Buy();
    Check(player.Given == 2 && money.Account == 0, $"{scenario}, exact funds");

    rules.BuyTimeEnded = true;
    NoPurchase(10000, 2, "buy time ended inside buy zone");
    Check(player.Chat.Last() == "Время закупки закончилось.", "buy time ended message");

    Utilities.GameRulesProxy!.IsValid = false;
    Utilities.GameRulesProxy = null;
    NoPurchase(10000, 2, "game rules proxy absent");
    Utilities.GameRulesProxy = new();
    NoPurchase(10000, 2, "game rules absent");
    Utilities.GameRulesProxy.IsValid = false;
    Utilities.GameRulesProxy = new() { IsValid = false, GameRules = new() };
    NoPurchase(10000, 2, "game rules proxy invalid");

    Utilities.GameRulesProxy = new() { GameRules = new() };
    plugin.RoundStart(new());
    Buy();
    Check(player.Given == 3 && money.Account == 10000 - price, $"{scenario}, buy window open in next round");

    player.RejectWeapon = true;
    NoPurchase(price, 3, "engine rejected weapon");
    Check(player.Chat.Last() == "Оружие не выдано. Деньги не списаны.", "failure message");
    player.RejectWeapon = false;
    pawn.InBuyZone = false;
    NoPurchase(10000, 3, "outside buy zone");
    pawn.InBuyZone = true;
    player.PawnIsAlive = false;
    NoPurchase(10000, 3, "dead");
    player.PawnIsAlive = true;
    player.IsVip = false;
    NoPurchase(10000, 3, "no VIP status");
    player.IsVip = true;
    player.HasFeature = false;
    NoPurchase(10000, 3, "feature absent");
    player.HasFeature = true;
    player.FeatureEnabled = false;
    NoPurchase(10000, 3, "feature disabled");
    player.FeatureEnabled = true;

    plugin.Spawn(new() { Userid = player });
    NoPurchase(10000, 3, "repeat spawn");
    api.Spawn(player);
    feature.Stop();
    moneyPlugin.Unload(false);
    Server.Drain();
    NoPurchase(10000, 3, "module unloaded");
    Check(api.Subscribers == 0, "API subscriptions removed");
}

const string ClosedMessage = "Время закупки закончилось.";
const string FailedMessage = "Оружие не выдано. Деньги не списаны.";
Utilities.GameRulesProxy = null;
Utilities.GameRulesSearches = 0;
var cacheApi = new FakeApi();
var cachePlugin = new BasePlugin();
var cacheFeature = new BuyTeamWeapon(cachePlugin, cacheApi, false);
Check(Utilities.GameRulesSearches == 0, "initialization performs no search");
var buyers = new[] { new CCSPlayerController(), new CCSPlayerController { Slot = 2 } };
Utilities.Players = [..buyers];

void BuyMp9(BasePlugin plugin, CCSPlayerController buyer, int searches, string scenario, string? message = null)
{
    var balance = buyer.InGameMoneyServices!.Account;
    var given = buyer.Given;
    var chatCount = buyer.Chat.Count;
    Utilities.LastSchema = "";
    plugin.Commands["css_mp9"](buyer, new());

    Check(Utilities.GameRulesSearches == searches, $"{scenario}: search count");
    Check(buyer.Given == given + (message is null ? 1 : 0), $"{scenario}: inventory");
    Check(buyer.InGameMoneyServices.Account == balance - (message is null ? 1250 : 0), $"{scenario}: balance");
    Check(Utilities.LastSchema == (message is null ? "CCSPlayerController.m_pInGameMoneyServices" : ""),
        $"{scenario}: HUD synchronization");
    Check(message is null ? buyer.Chat.Count == chatCount : buyer.Chat.Count == chatCount + 1 && buyer.Chat.Last() == message,
        $"{scenario}: purchase message");
}

cachePlugin.RoundStart(new());
Check(Utilities.GameRulesSearches == 0, "round start performs no search");
var first = buyers[0];
first.IsVip = false;
BuyMp9(cachePlugin, first, 0, "denied VIP", "vip.NoAccess");
first.IsVip = true;
BuyMp9(cachePlugin, first, 0, "spawn pending", "Дождитесь стартовых VIP-бонусов и повторите покупку.");
foreach (var buyer in buyers)
{
    cachePlugin.Spawn(new() { Userid = buyer });
    cacheApi.Spawn(buyer);
}
Server.Drain();

first.PlayerPawn.Value!.InBuyZone = false;
BuyMp9(cachePlugin, first, 0, "outside zone", "Вы должны находиться в зоне покупки.");
first.PlayerPawn.Value.InBuyZone = true;
BuyMp9(cachePlugin, first, 1, "no proxy on first attempt", FailedMessage);

var proxy = new CCSGameRulesProxy();
Utilities.GameRulesProxy = proxy;
BuyMp9(cachePlugin, first, 2, "proxy without rules", FailedMessage);
BuyMp9(cachePlugin, buyers[1], 2, "same proxy still without rules", FailedMessage);
var liveRules = new CCSGameRules();
proxy.GameRules = liveRules;
BuyMp9(cachePlugin, first, 2, "rules initialized");
BuyMp9(cachePlugin, buyers[1], 2, "different player shares the proxy");
liveRules.BuyTimeEnded = true;
first.InGameMoneyServices!.Account = 0;
BuyMp9(cachePlugin, first, 2, "closed window takes precedence over insufficient funds", ClosedMessage);
liveRules.BuyTimeEnded = false;
cachePlugin.RoundStart(new());
BuyMp9(cachePlugin, buyers[1], 2, "same proxy and rules in next round");
proxy.GameRules = new() { BuyTimeEnded = true };
BuyMp9(cachePlugin, buyers[1], 2, "rules replaced at the same proxy", ClosedMessage);

proxy.IsValid = false;
var replacement = new CCSGameRulesProxy { GameRules = new() };
Utilities.GameRulesProxy = replacement;
BuyMp9(cachePlugin, buyers[1], 3, "invalid proxy replaced");

Utilities.GameRulesProxy = new() { GameRules = new() { BuyTimeEnded = true } };
cachePlugin.MapStart("de_mirage");
Check(Utilities.GameRulesSearches == 3, "map start performs no search");
BuyMp9(cachePlugin, buyers[1], 4, "new map resolves its own proxy", ClosedMessage);
cacheFeature.Stop();
var stoppedBuyer = buyers[1];
var oldBalance = stoppedBuyer.InGameMoneyServices!.Account;
var oldGiven = stoppedBuyer.Given;
cachePlugin.Commands["css_mp9"](stoppedBuyer, new());
Check(Utilities.GameRulesSearches == 4 && stoppedBuyer.Given == oldGiven &&
    stoppedBuyer.InGameMoneyServices.Account == oldBalance, "stopped instance cannot buy");

var reloadPlugin = new BasePlugin();
var reloadFeature = new BuyTeamWeapon(reloadPlugin, new FakeApi(), true);
Check(Utilities.GameRulesSearches == 4, "hot reload performs no search");
Utilities.GameRulesProxy = new() { GameRules = new() };
BuyMp9(reloadPlugin, stoppedBuyer, 5, "hot reload resolves the current proxy");
reloadFeature.Stop();

var roundPlugin = new BasePlugin();
var roundFeature = new BuyTeamWeapon(roundPlugin, new FakeApi(), false);
var terrorist = new CCSPlayerController { Team = CsTeam.Terrorist };
var counterTerrorist = new CCSPlayerController { Team = CsTeam.CounterTerrorist };
var excluded = new CCSPlayerController[]
{
    new() { Team = CsTeam.Spectator },
    new() { PawnIsAlive = false },
    new() { FeatureEnabled = false },
    new() { IsValid = false },
};
Utilities.Players = [terrorist, counterTerrorist, ..excluded];

foreach (var (locale, heading) in new[]
{
    ("en", "Оружие противника: "),
    ("ru", "Оружие противника: "),
    ("de", "Waffen des Gegners: "),
    ("pt-BR", "Armas do time adversário: "),
    ("ro", "Armele echipei adverse: "),
    ("uk", "Зброя супротивника: "),
})
{
    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
    terrorist.Chat.Clear();
    counterTerrorist.Chat.Clear();
    roundPlugin.RoundStart(new());

    foreach (var player in new[] { terrorist, counterTerrorist })
    {
        var commands = catalog.Where(weapon => weapon.Team != player.Team).Select(weapon => $"!{weapon.Command}");
        Check(player.Chat.Single() == "[VIP] " + heading + string.Join(", ", commands), $"{locale} hint for {player.Team}");
        Check(player.VipMessages.Count == 0, $"{locale} hint bypasses VIP notifications for {player.Team}");
    }
    Check(excluded.All(player => player.Chat.Count == 0 && player.VipMessages.Count == 0), $"{locale} hint eligibility");
}
roundFeature.Stop();
CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru");
var bindPlugin = new BasePlugin();
var bindApi = new FakeApi();
var bindFeature = new BuyTeamWeapon(bindPlugin, bindApi, false);
var bindPlayer = new CCSPlayerController { Team = CsTeam.CounterTerrorist };
var bindMoney = bindPlayer.InGameMoneyServices!;
Utilities.GameRulesProxy = new() { GameRules = new() };
CoreConfig.PublicChatTrigger = ["!"];
bindApi.Spawn(bindPlayer);
Server.Drain();

void Say(string text, string? raw = null, bool dispatchNormally = false, bool publish = true, int argCount = 2)
{
    var say = new CommandInfo { ArgCount = argCount, ArgString = raw ?? text, Argument = text };
    bindPlugin.SayPre(bindPlayer, say);
    if (dispatchNormally)
        bindPlugin.Commands["css_ak47"](bindPlayer, new() { CallingContext = CommandCallingContext.Chat });
    if (publish)
        bindPlugin.PlayerChat(bindPlayer, text, false);
    bindPlugin.SayPost(bindPlayer, say);
}

Say("!ak47");
Check(bindPlayer.Given == 1 && bindMoney.Account == 7300, "unquoted chat bind buys once");
Say("!ak47", "\"!ak47\"", dispatchNormally: true);
Check(bindPlayer.Given == 2 && bindMoney.Account == 4600, "quoted chat uses native dispatch once");
Say("!ak47", dispatchNormally: true);
Check(bindPlayer.Given == 3 && bindMoney.Account == 1900, "native dispatch on unquoted chat takes precedence");
var messageCount = bindPlayer.Chat.Count;
Say("!ak47");
Check(bindPlayer.Given == 3 && bindMoney.Account == 1900 && bindPlayer.Chat.Count == messageCount + 1 &&
    bindPlayer.Chat.Last() == "Недостаточно денег для покупки.", "unquoted buy gives one insufficient funds message");

bindMoney.Account = 10000;
Say("!ak47", publish: false);
bindPlugin.PlayerChat(bindPlayer, "!ak47", false);
Say("!ak47", "!ak47 extra", argCount: 3);
Say("!not_a_weapon");
Say("/ak47");
Check(bindPlayer.Given == 3 && bindMoney.Account == 10000, "blocked chat, extra arguments, unknown and silent commands are ignored");

CoreConfig.PublicChatTrigger = ["#"];
Say("!ak47");
Check(bindPlayer.Given == 3, "disabled public prefix is ignored");
Say("#ak47");
Check(bindPlayer.Given == 4 && bindMoney.Account == 7300, "configured public prefix works");
bindFeature.Stop();

Console.WriteLine($"PASS: {checks} checks for purchases, chat binds, spawn gating and localization.");

namespace CounterStrikeSharp.API.Modules.Commands
{
    public enum CommandCallingContext { Console, Chat }
    public class CommandInfo
    {
        public CommandCallingContext CallingContext { get; init; }
        public string ArgString { get; init; } = "";
        public string Argument { get; init; } = "";
        public int ArgCount { get; init; }
        public string GetArg(int index) => index == 1 ? Argument : "";
        public void ReplyToCommand(string s) {}
    }
}
namespace CounterStrikeSharp.API.Modules.Utils { public enum CsTeam{Spectator,Terrorist,CounterTerrorist} }
namespace CounterStrikeSharp.API.Core.Capabilities { public class PluginCapability<T>(string name) {public static T? Provider { get; set; } public T? Get() => name == "vipcore:core" ? Provider : default;} }
namespace CounterStrikeSharp.API.Core {
 using CounterStrikeSharp.API.Modules.Commands;
 using CounterStrikeSharp.API.Modules.Utils;
 public enum HookResult{Continue} public enum HookMode{Pre,Post}
 public class GameEventInfo{}
 public class EventRoundStart{}
 public class CCSGameRules {public bool BuyTimeEnded {get;set;} public int TotalRoundsPlayed => 1; public bool GameRestart => false;}
 public class CCSGameRulesProxy {public bool IsValid {get;set;} = true; public CCSGameRules? GameRules {get;set;}}
 public class EventPlayerSpawn{public CCSPlayerController? Userid{get;set;}}
 public static class CoreConfig
 {
     public static IEnumerable<string> PublicChatTrigger { get; set; } = ["!"];
     public static IEnumerable<string> SilentChatTrigger => ["/"];
 }
 public static class Listeners {public delegate void OnPlayerChat(CCSPlayerController player, string message, bool teamChat); public delegate void OnClientDisconnectPost(int slot); public delegate void OnMapStart(string map); public delegate void OnMapEnd();}
 public class BasePlugin {
 public virtual string ModuleAuthor=>"";public virtual string ModuleName=>"";public virtual string ModuleVersion=>"";
 public virtual void Load(bool b){} public virtual void OnAllPluginsLoaded(bool b){} public virtual void Unload(bool b){}
 public Dictionary<string,Action<CCSPlayerController?,CommandInfo>> Commands=new();
 public Action<EventPlayerSpawn> Spawn=_=>{};
 public Action<EventRoundStart> RoundStart=_=>{};
 public Action<string> MapStart = _ => {};
 public Action<CCSPlayerController, string, bool> PlayerChat = (_, _, _) => {};
 public Action<CCSPlayerController, CommandInfo> SayPre = (_, _) => {};
 public Action<CCSPlayerController, CommandInfo> SayPost = (_, _) => {};
 public void AddCommandListener(string name, Func<CCSPlayerController?, CommandInfo, HookResult> listener, HookMode mode)
 {
     if (name != "say") return;
     if (mode == HookMode.Pre) SayPre = (player, info) => listener(player, info);
     else SayPost = (player, info) => listener(player, info);
 }
 public JsonStringLocalizer Localizer = new(Path.Combine(AppContext.BaseDirectory, "lang"));
 public void AddCommand(string name,string desc,Action<CCSPlayerController?,CommandInfo> f)=>Commands[name]=f;
 public void RegisterEventHandler<T>(Func<T,GameEventInfo,HookResult> f,HookMode mode=HookMode.Post)
 {
     if (typeof(T)==typeof(EventPlayerSpawn)) Spawn=e=>f((T)(object)e,new());
     if (typeof(T)==typeof(EventRoundStart)) RoundStart=e=>f((T)(object)e,new());
 }
 public void RegisterListener<T>(T f) where T : Delegate
 {
     if (f is Listeners.OnMapStart listener) MapStart = map => listener(map);
     if (f is Listeners.OnPlayerChat chatListener) PlayerChat = (player, message, teamChat) => chatListener(player, message, teamChat);
 }
 }
 public class Pawn {public IntPtr Handle=new(123); public bool InBuyZone=true;public bool IsValid=true;}
 public class PawnRef{public Pawn? Value=new();}
 public class Money {public int Account=10000;}
 public class CCSPlayerController {
 public bool IsValid=true,PawnIsAlive=true,IsBot,IsHLTV;public int Slot=1,Given; public CsTeam Team=CsTeam.Terrorist;
 public PawnRef PlayerPawn=new();public Money? InGameMoneyServices=new();
 public bool IsVip = true, HasFeature = true, FeatureEnabled = true, RejectWeapon;
 public string? LastWeapon;
 public List<string> Chat = new();
 public List<string> VipMessages = new();
 public IntPtr GiveNamedItem(string name)
 {
     if (RejectWeapon) return IntPtr.Zero;
     LastWeapon = name;
     Given++;
     return new IntPtr(1);
 }
 public void PrintToChat(string s) => Chat.Add(s);
 }
}
namespace CounterStrikeSharp.API {
 using CounterStrikeSharp.API.Core;
 public static class Utilities {
 public static CCSGameRulesProxy? GameRulesProxy;
 public static int GameRulesSearches;
 public static IEnumerable<T> FindAllEntitiesByDesignerName<T>(string designerName)
 {
     if (designerName != "cs_gamerules") yield break;
     GameRulesSearches++;
     if (GameRulesProxy is T proxy) yield return proxy;
 }
 public static string LastSchema="";public static bool FailGetPlayers; public static List<CCSPlayerController> Players = new(); public static List<CCSPlayerController> GetPlayers()=>FailGetPlayers ? throw new Exception("Global Variables not initialized yet") : Players;public static void SetStateChanged(CCSPlayerController p,string c,string f)=>LastSchema=c+"."+f;}
 public static class Server {static Queue<Action> q=new();public static void NextFrame(Action f)=>q.Enqueue(f); public static void Drain(){while(q.TryDequeue(out var f))f();}}
}
namespace CounterStrikeSharp.API.Modules.Cvars
{
    public sealed class ConVar
    {
        public static ConVar? Find(string name) => name is "mp_halftime" or "mp_maxmoney" ? new() : null;
        public T GetPrimitiveValue<T>() => typeof(T) == typeof(bool) ? (T)(object)false : (T)(object)16000;
    }
}
namespace VipCoreApi {
 using CounterStrikeSharp.API.Core;
 public interface IVipCoreApi {
 public enum FeatureType{Toggle,Hide}
 public enum FeatureState{Enabled,Disabled,NoAccess}
 event Action<CCSPlayerController>? OnPlayerSpawn;
 event Action<CCSPlayerController,string>? PlayerLoaded;
 event Action<CCSPlayerController,string>? PlayerRemoved;
 void RegisterFeature(VipFeatureBase f,FeatureType t = FeatureType.Toggle);void UnRegisterFeature(VipFeatureBase f);
 IEnumerable<(string feature, object value)> GetAllRegisteredFeatures();
 }
 public class FakeApi:IVipCoreApi {
 public event Action<CCSPlayerController>? OnPlayerSpawn;
 public event Action<CCSPlayerController,string>? PlayerLoaded;
 public event Action<CCSPlayerController,string>? PlayerRemoved;
 public int Subscribers=>(OnPlayerSpawn?.GetInvocationList().Length??0)+(PlayerLoaded?.GetInvocationList().Length??0)+(PlayerRemoved?.GetInvocationList().Length??0);
 public void Spawn(CCSPlayerController p)=>OnPlayerSpawn?.Invoke(p);
 public void RegisterFeature(VipFeatureBase f,IVipCoreApi.FeatureType t){} public void UnRegisterFeature(VipFeatureBase f){}
 public IEnumerable<(string feature, object value)> GetAllRegisteredFeatures() => [];
 }
 public abstract class VipFeatureBase {
 public IVipCoreApi Api;public abstract string Feature{get;}
 protected VipFeatureBase(IVipCoreApi api){Api=api;api.OnPlayerSpawn+=OnPlayerSpawn;api.PlayerLoaded+=OnPlayerLoaded;api.PlayerRemoved+=OnPlayerRemoved;}
 public virtual void OnPlayerSpawn(CCSPlayerController p){}public virtual void OnPlayerLoaded(CCSPlayerController p,string s){}public virtual void OnPlayerRemoved(CCSPlayerController p,string s){}
 public bool IsClientVip(CCSPlayerController p)=>p.IsVip;public bool PlayerHasFeature(CCSPlayerController p)=>p.HasFeature;
 public IVipCoreApi.FeatureState GetPlayerFeatureState(CCSPlayerController p) =>
     p.FeatureEnabled ? IVipCoreApi.FeatureState.Enabled : IVipCoreApi.FeatureState.Disabled;
 public T GetFeatureValue<T>(CCSPlayerController p) => Feature == "Money" ? (T)(object)"10000" : (T)(object)p.FeatureEnabled;
 public string GetTranslatedText(string s,params object[] x) => s == "vip.Prefix" ? "[VIP]" : s;
 public void PrintToChat(CCSPlayerController p,string s)
 {
     p.VipMessages.Add(s);
     p.PrintToChat(s);
 }
 }
}
