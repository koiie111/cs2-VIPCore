# BuyTeamWeapon 1.0.8

Before upgrading, check the installed directory name. Some installations load this module from VIP_BuyTeamWeapon104. Stop the process and keep one directory only. If retaining the legacy directory, deploy the published DLL, deps.json and PDB with the VIP_BuyTeamWeapon104 basename and preserve its lang directory. Verify one loaded module and version 1.0.8 with css_buyteamweapon_status after startup.

Enable the module for a VIP group with `"BuyTeamWeapon": true` in `vip.json`. Eligible players on either team can buy all 18 team-exclusive firearms in a buy zone at standard CS2 prices while the server's buy window is open. For example, `!mp9` costs $1250, and `!m4a1` buys an M4A1-S for $2900.

At round start, each eligible player receives the opposing team's commands directly in their chat. With FourIll.UI enabled, verify that the list appears once in chat and stays off the HUD. Keep the module's bundled `lang` directory alongside its DLL. CounterStrikeSharp loads those files using the server locale.

With the default public chat trigger, both `bind ] "say !ak47"` and `bind ] "css_ak47"` buy an AK-47 for $2700. If the player cannot afford the weapon, they receive a private chat message and keep their balance.

Purchases wait for VIPCore's spawn bonuses, including VIP_Money. The plugin deducts and replicates the price after the game hands out the weapon.

Run `dotnet run --project VIPCore/tests/BuyTeamWeapon.Tests -c Release` to check the commands, purchase conditions and localized hints. In CS2, join T with the feature enabled and confirm that the round hint contains `!mp9`. In the buy zone, buy it with $1250 and confirm that you receive an MP9 and the HUD shows $0. Stay in the buy zone after the buy window closes and confirm that the command gives no weapon and leaves your balance unchanged. Confirm that the command works again in the next round. Repeat on CT and confirm that the round hint lists T weapons.
