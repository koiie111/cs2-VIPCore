# Adds the ability to give healthshot to VIP players

# Config

### in vip.json
`"Healthshot": 2` // Number of syringes

# in lang (not necessarily)

RU: `"Healthshot": "Укол здоровья"`
EN: `"Healthshot": "Healthshot"`

## Updating from v1.0.1

Install `VIPCore.zip` and the `VIP_Healthshot` directory from the same release's `VIP_Modules.zip` during a full game server restart. VIPCore cancels delayed grants from the previous connection when a client reconnects to the same slot. A fresh server process clears the callback left by Healthshot v1.0.1 on unload. Verify that `css_plugins list` shows one `[VIP] Healthshot` v1.0.2.
