# VIP Smoke Color

Open the VIP menu with `!vip` and select **Smoke Color**. Pick a preset, use your VIP group's color, or disable coloring. To enter a custom color, select **Custom color** and use the chat command shown in the prompt (for example, `/smokecolor #FF5014`). The command uses the server's CounterStrikeSharp silent chat prefix. The selection applies to smokes thrown after the save confirmation.

## Server setup

Keep `"SmokeColor": [255, 255, 255]` under the VIP group's `Values` in `vip.json`. A channel set to `-1` is randomized on each throw. Players who have never saved a selection keep their existing behavior.

Install the published module with its dependencies and `lang` directory on each participating server. Point those servers at the same VIPCore MySQL database. The module creates `vip_smoke_colors` on first use, so the configured MySQL account needs `CREATE`, `SELECT`, `INSERT` and `UPDATE` privileges for the table. Choices are keyed by SteamID64 and are restored on connection wherever the player's VIP group grants access.
