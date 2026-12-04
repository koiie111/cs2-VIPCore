# Adds the ability to give healthshot to VIP players

# Config

### in vip.json
`"Healthshot": 2` // Number of syringes

# in lang (not necessarily)

RU: `"Healthshot": "Укол здоровья"`
EN: `"Healthshot": "Healthshot"`

## Updating from v1.0.1

Install the `VIP_Healthshot` directory from the matching release's `VIP_Modules.zip` during a full game server restart. The v1.0.1 module leaves its spawn callback attached to VIPCore when unloaded. A fresh server process clears that callback. Verify that `css_plugins list` shows one `[VIP] Healthshot` v1.0.2.
