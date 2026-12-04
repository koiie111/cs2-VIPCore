# Shows a tag on the scoreboard and a coloured tag in chat for the VIP player

# Config

### in vip.json

```json
"Tag": {
  "ScoreboardTag": "ADMIN",
  "ChatTag": "[ADMIN]",
  "ColorTag": "red",
  "NameColor": "red",
  "MessageColor": "grey"
}
```

`ScoreboardTag` - plain text shown on the scoreboard (clan tag)

`ChatTag` - prefix shown before the name in chat

`ColorTag` - colour of the chat tag prefix

`NameColor` - colour of the player name in chat

`MessageColor` - colour of the message body in chat

Supported colours: `default, white, darkred, green, lightyellow, lightblue, olive, lime, red, lightpurple, purple, grey, yellow, gold, silver, blue, darkblue, bluegrey, magenta, lightred, orange, teamcolor`

# Gag / Silence

The chat tag is rendered by this module, so it respects gag/silence. The admin plugin is detected
automatically at load (any/all of these):

- CS2-SimpleAdmin (via its `simpleadmin:api`),
- Iks_Admin (via its `iksadmin:core` capability),
- CS2-AdminPlus (via its `communication_data.json`).

On the 4ill SimpleAdmin build, Tag uses the provider's chat guard for session readiness and both
penalty time modes. With older SimpleAdmin builds, pending gag or silence records leave the
line to SimpleAdmin's normal chat handling. After live-loading or replacing a moderation
provider, reload Tag so it binds to the installed providers.

A gagged or silenced player sends nothing through the tag. If none of these admin plugins is
installed, a warning is logged and gag/silence is not enforced for the chat tag.

# Menu

The feature is a toggle in `!vip` - the player can Enable or Disable their tag.


# Premium color selection (4ill)

Keep `Tag` as the regular toggle. Add `TagColor` only to groups allowed to choose a color:

```json
"Tag": {
  "ScoreboardTag": "PREMIUM",
  "ChatTag": "[PREMIUM]",
  "ColorTag": "gold",
  "NameColor": "gold",
  "MessageColor": "default"
},
"TagColor": [
  "default", "darkred", "green", "yellow", "blue", "olive", "lime", "red",
  "lightpurple", "purple", "grey", "gold", "silver", "darkblue", "lightred", "teamcolor"
]
```

`TagColor` opens a palette in `!vip`. It changes the chat prefix and player name together;
message text retains `MessageColor`. The choice persists in VIPCore cookies and is revalidated
against the player's current palette on each message. A downgraded player immediately falls back
to their group's fixed colors. Scoreboard tags are plain text.

For VIP, omit `TagColor` and set `ScoreboardTag` to `VIP`, `ChatTag` to `[VIP]`,
and both `ColorTag` and `NameColor` to `blue`. The premium default is gold.
Add `"TagColor": "Р¦РІРµС‚ С‚РµРіР° Рё РЅРёРєР°"` to the VIPCore language files for the menu label.

The module registers once both at startup and on live load. Existing VIP players have their VIP
feature states refreshed when the module registers. Unloading detaches VIPCore feature events.
The package includes MySqlConnector because some deployed SimpleAdmin API types reference it
during CounterStrikeSharp type discovery. Do not copy or replace the CounterStrikeSharp runtime.

The deployment palette has 15 distinct fixed colors plus the dynamic team-color option.
Aliases such as blue/lightblue, yellow/lightyellow and gold/orange are not repeated in the menu.


# Independent PREMIUM message color

Add `TagMessageColor` to PREMIUM's `Values` using the same 15-color plus `teamcolor` palette
as `TagColor`. This opens a separate `Р¦РІРµС‚ СЃРѕРѕР±С‰РµРЅРёР№ РІ С‡Р°С‚Рµ` menu in `!vip`. It stores its own
VIPCore cookie and does not change the prefix/name color. Both menus offer `РџРѕ СѓРјРѕР»С‡Р°РЅРёСЋ`.

For VIP, omit `TagMessageColor` and set `Tag.MessageColor` to `blue` (fixed blue messages).
A former PREMIUM player's saved message color is ignored immediately after downgrade.
Add `"TagMessageColor": "Р¦РІРµС‚ СЃРѕРѕР±С‰РµРЅРёР№ РІ С‡Р°С‚Рµ"` to VIPCore's language files.


# Updating a live server

This release has a distinct assembly identity, `VIP_Tag_4ill_1_3_2`, for hosts whose .NET loader
retains the previous `VIP_Tag` assembly. The build emits both the conventional `VIP_Tag.dll`
auto-load entry point and the release-specific DLL. They contain the same module; only load one.

When updating live, use `css_plugins list` and unload the old Tag plugin by its numeric ID.
Install the files from this package's plugin directory. On legacy VIPCore, run `css_vip_reload`
before loading the new module to restore the values removed during unregister. Current VIPCore
preserves these values. Load `css_plugins load plugins/VIP_Tag/VIP_Tag_4ill_1_3_2.dll` and confirm
one `[VIP] Tag` at version `1.3.2-4ill` in the plugin list.
After a process restart, the usual `VIP_Tag/VIP_Tag.dll` entry point is auto-loaded; the extra
release DLL is not a second auto-load entry point. Future hot releases must use a new release identity.

An existing `UNREGISTERED`/null plugin context in CounterStrikeSharp can block its load command.
Stage the files and wait for the authorized process restart in that case; never restart an occupied server.
