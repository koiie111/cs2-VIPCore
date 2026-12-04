using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Utils;
using VIP_RegenHealth;
using VipCoreApi;

static void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
}

var api = new IVipCoreApi();
PluginCapability<IVipCoreApi>.Provider = api;
var abandoned = new VipRegenHealth();
abandoned.Load(false);
abandoned.Unload(false);
Server.Flush();
Check(abandoned.Timers.Count == 0 && api.Registrations == 0, "Deferred initialization after unload");

var plugin = new VipRegenHealth();
plugin.Load(false);
plugin.OnAllPluginsLoaded(false);
Server.Flush();
api.Ready();
plugin.OnAllPluginsLoaded(false);
Check(api.Registrations == 1 && plugin.Timers.Count == 1 && api.Subscriptions == 0, "Duplicate registration or unused subscriptions");

void Poll(float time)
{
    Server.Now = time;
    Server.Reads = 0;
    Utilities.Lookups.Clear();
    plugin.Timers.Single().Run();
}

void Idle(float time)
{
    var queries = api.Queries;
    var writes = Utilities.Changes.Count;
    Poll(time);
    Check(Utilities.Lookups.Count == 0 && Server.Reads == 0 &&
        api.Queries == queries && Utilities.Changes.Count == writes, "Idle poll called native/VIP APIs");
}

void Hurt(CCSPlayerController player, float time, int damage = 1)
{
    Server.Now = time;
    plugin.Fire(new EventPlayerHurt(player, damage));
}

void MapStart() => plugin.Listener<Listeners.OnMapStart>()("de_mirage");

Idle(0);
for (var slot = 0; slot < 24; slot++)
    Utilities.Players.Add(slot, new CCSPlayerController(slot));
Idle(1);
var first = Utilities.Players[3];
var second = new CCSPlayerController(64);
Utilities.Players.Add(second.Slot, second);
var pawn = first.PlayerPawn.Pawn;
var other = second.PlayerPawn.Pawn;

Hurt(first, 10);
Hurt(second, 11);
Hurt(first, 12);
Hurt(first, 15, 0);
first.PlayerPawn.Reads = 0;
Poll(18);
Check(Utilities.Lookups.SequenceEqual([3, 64]) && first.PlayerPawn.Reads == 1 && Server.Reads == 1, "Active poll work");
Check(pawn.Health == 40 && other.Health == 40, "Early healing");
Poll(19);
Check(pawn.Health == 40 && other.Health == 41, "Independent deadlines");
Poll(20);
Poll(20.5f);
Check(pawn.Health == 41 && other.Health == 42, "Repeated damage or interval not preserved");
Poll(21);
Check(pawn.Health == 42 && other.Health == 43 && Utilities.Changes.Count == 5, "Schedule advance or networking");
Hurt(first, 22);
Poll(28);
Check(pawn.Health == 42 && other.Health == 44, "Delay after healing or catch-up burst");
Poll(30);
Check(pawn.Health == 43, "New deadline after healing");

MapStart();
foreach (var withdraw in new Action<bool>[]
{
    allowed => first.Vip = allowed,
    allowed => first.HasFeature = allowed,
    allowed => first.Enabled = allowed
})
{
    Hurt(first, 35);
    withdraw(false);
    var reads = api.ConfigReads;
    Hurt(second, 35);
    Poll(36);
    Check(Utilities.Lookups.SequenceEqual([3, 64]), "Removing first active slot skipped following slot");
    Hurt(first, 36);
    Check(api.ConfigReads == reads + 1, "Looked up config without access");
    withdraw(true);
    Poll(43);
    Check(pawn.Health == 43, "Healing resumed after re-enabling");
    MapStart();
}

Hurt(first, 46);
pawn.Health = pawn.MaxHealth;
Poll(47);
pawn.Health = 40;
Idle(55);

api.Config = new() { Health = int.MaxValue, Delay = -1, Interval = -1 };
pawn.MaxHealth = int.MaxValue;
Hurt(first, 60);
pawn.MaxHealth = 200;
Poll(60);
Check(pawn.Health == 200 && Utilities.Changes.Last() == pawn, "Overflow or dynamic MaxHealth");
Idle(61);

pawn.Health = 40;
api.Config = new() { Health = 3, Delay = .5f, Interval = .25f };
Hurt(first, 70);
Poll(70.25f);
Check(pawn.Health == 40, "Fractional delay rounded");
Poll(70.5f);
Poll(70.625f);
Check(pawn.Health == 43, "Fractional interval rounded");
Poll(70.75f);
Check(pawn.Health == 46, "Fractional interval lost");
api.Config = new() { Health = 1, Delay = 0, Interval = 0 };
Hurt(first, 71);
Poll(71);
Poll(71.0625f);
Check(pawn.Health == 47, "Minimum healing interval");
Poll(71.125f);
Check(pawn.Health == 48, "Minimum healing interval exceeded");

foreach (var bad in new[]
{
    new Regen { Health = 0 }, new Regen { Health = 1, Delay = float.NaN },
    new Regen { Health = 1, Interval = float.PositiveInfinity }
})
{
    api.Config = new() { Health = 1 };
    Hurt(first, 72);
    api.Config = bad;
    Hurt(first, 73);
    Idle(74);
}

api.Config = new() { Health = 1 };
Hurt(first, 75);
api.ThrowOnRead = true;
try
{
    Hurt(first, 76);
    throw new Exception("Expected config lookup to fail");
}
catch (InvalidOperationException) { }
api.ThrowOnRead = false;
Idle(77);

foreach (var clear in new Action[]
{
    () => plugin.Fire(new EventPlayerDeath(first)),
    () => plugin.Fire(new EventPlayerSpawn(first)),
    () => plugin.Listener<Listeners.OnClientDisconnectPost>()(first.Slot),
    () => plugin.Listener<Listeners.OnClientConnected>()(first.Slot),
    MapStart
})
{
    Hurt(first, 80);
    clear();
    clear();
    Idle(90);
}

foreach (var invalidate in new Action<bool>[]
{
    valid => first.IsValid = valid,
    valid => first.PawnIsAlive = valid,
    valid => pawn.IsValid = valid
})
{
    Hurt(first, 91);
    invalidate(false);
    Poll(91);
    invalidate(true);
    Idle(92);
}

Hurt(first, 91);
first.Connected = PlayerConnectedState.Disconnected;
Poll(91);
first.Connected = PlayerConnectedState.Connected;
Idle(92);
foreach (var slot in new[] { -1, 65 })
{
    var invalid = new CCSPlayerController(slot);
    Hurt(invalid, 93);
    plugin.Fire(new EventPlayerDeath(invalid));
    plugin.Listener<Listeners.OnClientConnected>()(slot);
}
Idle(94);

Hurt(first, 95);
plugin.Unload(false);
Idle(96);
Check(api.Registrations == 0 && plugin.Timers.Single().Killed, "Timer or feature remained after unload");
plugin = new VipRegenHealth();
plugin.Load(true);
Server.Flush();
Check(api.Registrations == 1 && plugin.Timers.Count == 1, "Late load");
Hurt(first, 97);
Poll(97);
Check(pawn.Health == 49, "Late load failed to heal exactly once");
plugin.Unload(true);
// The previous cases exercise a legacy provider without config reload notifications.
var reloadable = new ReloadableVipCore();
PluginCapability<IVipCoreApi>.Provider = reloadable;
plugin = new VipRegenHealth();
plugin.Load(true);
Server.Flush();
Check(reloadable.ReloadSubscribers == 1, "Missing reload subscription");
var peer = Utilities.Players[4];
first.Group = peer.Group = second.Group = "QA";
reloadable.GroupConfigs["QA"] = new() { Health = 2, Delay = 1 };
reloadable.GroupConfigs["Other"] = new() { Health = 7, Delay = 1 };
pawn.Health = peer.PlayerPawn.Pawn.Health = other.Health = 40;

Hurt(first, 100);
Hurt(peer, 100);
Check(reloadable.ConfigReads == 1, "Same-group config was not reused");
second.Group = "Other";
Hurt(second, 100);
Check(reloadable.ConfigReads == 2, "Different groups shared config");
Poll(101);
Check(pawn.Health == 42 && peer.PlayerPawn.Pawn.Health == 42 && other.Health == 47, "Group config mix-up");

Hurt(first, 102);
reloadable.GroupConfigs["QA"] = new() { Health = 5, Delay = 1 };
reloadable.Reload();
Hurt(peer, 102);
peer.Group = "Other";
Hurt(peer, 102);
Poll(103);
Check(pawn.Health == 44 && peer.PlayerPawn.Pawn.Health == 49, "Reload changed an active schedule or group change used stale config");

Hurt(first, 104);
Poll(105);
Check(pawn.Health == 49, "First hit after reload used old parameters");
first.HasFeature = false;
reloadable.GroupConfigs.Remove("QA");
reloadable.Reload();
Poll(105.5f);
Hurt(first, 106);
Poll(107);
Check(pawn.Health == 49, "Removed config left active healing");
plugin.Unload(true);
Check(reloadable.ReloadSubscribers == 0, "Reload subscription survived unload");

Console.WriteLine("All regeneration handler and timer assertions passed.");
