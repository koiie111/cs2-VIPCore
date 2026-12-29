using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Modules.Menu;
using VipCoreApi;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Commands;
using CounterStrikeSharp.API.Modules.Commands;
using FourIll.UI.Contracts;
using VIP_MenuRouter;
using VIPCore;

static void Require(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
}

Require(!VipMenuRoute.TryOpen(null, 42), "no host");
var providerOnly = new Host(false, true);
Require(!VipMenuRoute.TryOpen(providerOnly, 42) && providerOnly.Calls == 0, "avoid missing screen");
var rejected = new Host(true, false);
Require(!VipMenuRoute.TryOpen(rejected, 42) && rejected.Calls == 1, "failed open falls back");
var ready = new Host(true, true);
Require(VipMenuRoute.TryOpen(ready, 42) && ready.Calls == 1, "native menu wins");
var manager = new Commands();
// BasePlugin registers native listeners in its constructor.
var owner = (Owner)RuntimeHelpers.GetUninitializedObject(typeof(Owner));
typeof(BasePlugin).GetField(nameof(BasePlugin.CommandDefinitions))!.SetValue(owner, new List<CommandDefinition>());
owner.CommandManager = manager;
int oldCalls = 0, newCalls = 0;
CommandInfo.CommandCallback old = (_, _) => oldCalls++;
owner.AddCommand("css_vip", "VIP", old);
owner.AddCommand("css_viptest", "unrelated", (_, _) => throw new InvalidOperationException());
var original = manager.Vip;
MenuRouter.Replace(owner, original, (_, _) => newCalls++);
manager.Vip.Callback(null, null!);
Require(newCalls == 1 && oldCalls == 0 && owner.CommandDefinitions.Count == 2, "one callback installed");
MenuRouter.Replace(owner, manager.Vip, original.Callback);
manager.Vip.Callback(null, null!);
Require(newCalls == 1 && oldCalls == 1 && owner.CommandDefinitions.Count == 2, "original restored");

var api = DispatchProxy.Create<IVipCoreApi, TestApi>();
var router = (MenuRouter)RuntimeHelpers.GetUninitializedObject(typeof(MenuRouter));
typeof(MenuRouter).GetField("_api", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(router, api);
var open = typeof(MenuRouter).GetMethod("Open", BindingFlags.NonPublic | BindingFlags.Instance)!;
var viewer = new Viewer(42, 3, 0);
VipOptions? permissions = null;
using var lease = Ui.RegisterVip(v => v == viewer ? permissions : null, (_, _, _, _) => throw new InvalidOperationException());
var fixture = (TestApi)api;
open.Invoke(router, [null, viewer]);
Require(fixture.Denials == 1 && fixture.LastMenu == null, "no permission");
permissions = new VipOptions("VIP", Guid.NewGuid(), [
    new VipOption("Test", "Test", true, false, Guid.NewGuid()),
    new VipOption("Locked", "Locked", false, true, Guid.NewGuid())
]);
open.Invoke(router, [null, viewer]);
Require(fixture.LastMenu is { Opened: true, MenuOptions: [{ Disabled: false }, { Disabled: true }] },
    "authorized user receives a menu with locked items disabled");
Console.WriteLine("VIP menu routing tests passed.");

sealed class Host(bool native, bool accepts) : IHost
{
    public int Calls;
    public bool HandlesNotices => native;
    public bool Open(ulong player, string route)
    {
        Calls++;
        if (player != 42 || route != "vipControls") throw new InvalidOperationException("wrong destination");
        return accepts;
    }
    public bool Notify(ulong player, Notice notice) => throw new NotSupportedException();
    public void Removed(Provider provider) => throw new NotSupportedException();
}

sealed class Owner : BasePlugin
{
    public override string ModuleName => "Test";
    public override string ModuleVersion => "1";
}

sealed class Commands : ICommandManager
{
    private readonly List<CommandDefinition> _commands = [];
    public CommandDefinition Vip => _commands.Single(x => x.Name == "css_vip");
    public void RegisterCommand(CommandDefinition definition) => _commands.Add(definition);
    public void RemoveCommand(CommandDefinition definition)
    {
        if (!_commands.Remove(definition) || !_commands.Any(x => x.Name == "css_vip"))
            throw new InvalidOperationException("lost native command");
    }
}

public class TestApi : DispatchProxy
{
    internal int Denials;
    internal TestMenu? LastMenu;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(IVipCoreApi.GetTranslatedText): return args![0];
            case nameof(IVipCoreApi.CreateMenu): return LastMenu = new TestMenu();
            case nameof(IVipCoreApi.PrintToChat) when (string)args![1]! == "vip.NoAccess": Denials++; return null;
            default: throw new InvalidOperationException(method?.Name);
        }
    }
}

sealed class TestMenu() : BaseMenu("VIP")
{
    internal bool Opened;
    public override void Open(CCSPlayerController player) => Opened = true;
}
