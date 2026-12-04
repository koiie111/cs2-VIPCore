# RainbowModel LAN regression probe

Build this project and the module in Release and install both DLLs in separate plugin directories on an isolated LAN server. Use VIPCore with its test database and a `QA` group in `vip.json`. Enable VIPCore and start six bots. Run the probe commands from the server console.

- `css_rainbow_status` initially reports one spawn subscriber and one removal subscriber. The fixed module has zero player-loaded subscribers.
- `css_rainbow_cycles` starts and stops the effect 100 times. The expected result is `refs=0 timers=0`.
- On a fresh load, `css_rainbow_stale` runs the old callback after replacing its effect. The expected result is `STALE FFFFFFFF refs=1 timers=1`. The probe stops the remaining timer before returning.
- `css_rainbow_start` sends the native spawn event via the core. Wait for VIPCore's spawn delay plus 1.4 seconds. Poll `css_rainbow_color` and check for at least two distinct opaque colors and exactly one timer. Run `css_rainbow_action false` and wait another interval. Expect opaque white and zero timers/references. This action edits the fixture in memory and issues VIPCore's configuration reload signal.
- Starting with a white pawn, use `css_rainbow_action toggle` to queue a timer and follow with `off`, `removed`, `disabled`, `noaccess`, `block` or `death`. They should all stop the timer by the next interval. Restore forced access after `block` via `css_rainbow_action unblock`.
- Unload the module via `css_plugins unload`. Expect zero module subscribers and references. Run `css_rainbow_after_unload` to verify that a VIP spawn creates no callback, then reload the module and repeat.
- Run `css_rainbow_bench death|deny|single|batch|cycle` in fresh processes using the same game and VIPCore settings. Timing comes from the game thread, and the single/batch samples directly invoke the registered timer delegates. The death sample includes native event creation and dispatch. The probe seeds test entries and uses reflection to examine subscriptions and registered callbacks.
