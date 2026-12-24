![GitHub all releases](https://img.shields.io/github/downloads/partiusfabaa/cs2-VIPCore/total?style=social)

# cs2-VIPCore

#### If you find an error or anything else. Please message me in discord: thesamefabius

## Installation
1. Install [CounterStrike Sharp](https://github.com/roflmuffin/CounterStrikeSharp), [Metamod:Source](https://www.sourcemm.net/downloads.php/?branch=master)
3. Download [VIPCore](https://github.com/partiusfabaa/cs2-VIPCore/releases)
4. Unpack the archive and upload it to the game server **(example path: `addons/counterstrikesharp/plugins`)**

### Put the modules in this path `addons/counterstrikesharp/plugins`

## Commands 

| **Command**                             | **Description**                                               |
|-------------------------------------|-----------------------------------------------------------|
| **`css_vip_reload` or `!vip_reload`**    | Reloads the configuration **(`@css/root`)** |
| **`css_vip_adduser <steamid or accountid> <vipgroup> <time or 0 permanently>`** | Adds a VIP player **(for server console only)** |
| **`css_vip_updateuser <steamid or accountid> <group or -s> <time or -s>`** | Updates the player's VIP **(for server console only)** |
| **`css_vip_deleteuser <steamid or accountid>`** | Allows you to delete a player by SteamID identifier **(for server console only)** |
| **`css_vip`** or **`!vip`** | Opens the VIP menu |

For FourIll.UI servers, build VIPCore with `FOURILL_VIP` via `Vip/Owner.targets` and the matching `FourIll.UI.Contracts.dll`. Both the chat shortcut and `css_vip` open the VIP page in FourIll.UI. If the UI is unavailable, the command reports it in chat. The standalone build uses the built-in menu.

## Configs
Located in the folder `addons/counterstrikesharp/configs/plugins/VIPCore`

### Core.json
```json
{
  "TimeMode": 0,		   // 0 - seconds | 1 - minutes | 2 - hours | 3 - days)
  "ServerId": 0,		   // SERVER ID
  "UseCenterHtmlMenu": true,	   //If `true`, the menu will be in the center, if `false`, it will be in the chat. Note that if you have another plugin that uses `CenterHtml`, server crashes may occur
  "ServerIP": "0.0.0.0", 	   // default ip
  "ServerPort": 27015, 		   // default port
  "ReOpenMenuAfterItemClick": true,//Whether to reopen the menu after selecting an item | true - yes | false - no
  "VipLogging": true,	   	   //Whether to log VIPCore | true - yes | false - no
  "Connection": {
	"Host": 	"host",
	"Database": "database",
	"User": 	"user",
	"Password": "password",
	"Port": 3306
  }
}
```
### vip.json
```json
{
  "Delay": 2.0
  "Groups": {
    "VIP1": {
      "Values": {
        "feature1": value1,
	"feature2": value2
      }
    }
  }
}
```

## Example Module
```csharp
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using VipCoreApi;

namespace VIPMyModule;

public class VIPMyModule : BasePlugin
{
    public override string ModuleAuthor => "Author";
    public override string ModuleName => "[VIP] My Module";
    public override string ModuleVersion => "1.0.0";

    private MyPlugin _myPlugin;

    private IVipCoreApi? _api;
    private PluginCapability<IVipCoreApi> PluginCapability { get; } = new("vipcore:core");

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        _api = PluginCapability.Get();
        if (_api == null) return;

        _api.OnCoreReady += () =>
        {
            _myPlugin = new MyPlugin(this, _api);
            _api.RegisterFeature(_myPlugin);
        };
    }

    public override void Unload(bool hotReload)
    {
        _api?.UnRegisterFeature(_myPlugin);
    }
}

public class MyPlugin : VipFeatureBase
{
    public override string Feature => "MyFeature";
    private TestConfig _config;

    public MyPlugin(VIPMyModule vipMyModule, IVipCoreApi api) : base(api)
    {
        vipMyModule.AddCommand("css_viptestcommand", "", OnCmdVipCommand);
        _config = LoadConfig<TestConfig>("VIPMyModule");
    }

    public override void OnPlayerSpawn(CCSPlayerController player)
    {
        if (PlayerHasFeature(player))
        {
            PrintToChat(player, $"VIP player - {player.PlayerName} has spawned");
        }
    }

    public override void OnSelectItem(CCSPlayerController player, IVipCoreApi.FeatureState state)
    {
        if (state == IVipCoreApi.FeatureState.Enabled)
        {
            PrintToChat(player, "Enabled");
        }
        else
        {
            PrintToChat(player, "Disabled");
        }
    }
    
    public void OnCmdVipCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null) return;

        if (IsClientVip(player) && PlayerHasFeature(player))
        {
            PrintToChat(player, $"{player.PlayerName} is a VIP player");
            return;
        }

        PrintToChat(player, $"{player.PlayerName} not a VIP player");
    }
}

public class TestConfig
{
    public int Test1 { get; set; } = 50;
    public bool Test2 { get; set; } = true;
    public string Test3 { get; set; } = "TEST";
    public float Test4 { get; set; } = 30.0f;
}
```
## License

This project is licensed under the MIT License. See the LICENSE file for details.

## Modules

- [VIP_KillIcon](VIPCore/modules/VIP_KillIcon/README.md) — custom kill feed icons for VIP killers (headshot, noscope, jumpkill, etc.)
- [VIP_PlayerTrail](VIPCore/modules/VIP_PlayerTrail/README.md) — beam or particle trail behind VIP players, selectable in the VIP menu
- [VIP_HitSound](VIPCore/modules/VIP_HitSound/README.md) — selectable hit and headshot sounds for VIP players, chosen in the VIP menu
- [VIP_HitMarker](VIPCore/modules/VIP_HitMarker/README.md) — selectable particle hit marker at the crosshair, fully configurable by the player in the VIP menu
- [VIP_PlayerParticle](VIPCore/modules/VIP_PlayerParticle/README.md) — selectable particle effect attached to VIP players, fully configurable by the player in the VIP menu
- [VIP_Postprocessing](VIPCore/modules/VIP_Postprocessing/README.md) — selectable screen post-processing (color grading) for VIP players, fully configurable by the player in the VIP menu
- [VIP_C4Effect](VIPCore/modules/VIP_C4Effect/README.md) — selectable particle effects for planting and defusing the bomb, fully configurable by the player in the VIP menu
- [VIP_JoinMessage](VIPCore/modules/VIP_JoinMessage/README.md) — selectable VIP join and leave chat announcements, fully configurable by the player in the VIP menu
- [VIP_Chat](VIPCore/modules/VIP_Chat/README.md) — private chat for VIP players (message prefix), fully configurable by the player in the VIP menu
- [VIP_Pet](VIPCore/modules/VIP_Pet/README.md) — selectable companion pet that follows the player, fully configurable by the player in the VIP menu
- [VIP_Outfit](VIPCore/modules/VIP_Outfit/README.md) — selectable wearable models (hats, glasses, backpacks) by category, fully configurable by the player in the VIP menu
