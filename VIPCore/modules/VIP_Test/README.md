# VIP Test: one lifetime redemption

VIP Test can be redeemed once per Steam ID in the configured VIP database. A row in
`vipcore_test` permanently blocks another redemption, even when its old `end_time`
has expired. Existing rows are retained. An existing `vip_test_count > 0` cookie is
also imported as a permanent database record when that player requests a trial.
Servers sharing a VIP database share this limit; separate VIP databases keep their
existing independent scopes.

The database primary key reserves a single session before granting privileges.
Concurrent requests share its original expiry. Reconnects and plugin reloads resume
only the remaining time using temporary VIP privileges; they never extend the expiry.
Existing deployed `vipcore_test_sessions` records remain valid and are never reset.
Database failures never grant a trial. Paid privileges are checked in storage before
reserving a trial. Do not delete redemption/session rows when expiring VIP privileges.

```json
{
  "VipTestEnabled": true,
  "VipTestDuration": 3600,
  "VipTestGroup": "PREMIUM",
  "AutoGrantOnJoin": true,
  "RetryOnDatabaseFailure": false
}
```

`css_viptest` and automatic grants use the same permanent check. `AutoGrantOnJoin`
waits five seconds after a full connection to allow VIP Core to load existing
privileges. If authorization is still pending at the last deadline, the Steam
authorization callback schedules a single follow-up check. Missing
`AutoGrantOnJoin` retains manual-only behavior for old configs.
Legacy `VipTestCooldown` and `VipTestCount` fields are ignored; there is no reset
interval or configurable repeat count. VIP duration remains independent of the
permanent redemption marker.

Enable `RetryOnDatabaseFailure` when replacing the 2.0.2 installation on
server 33. Automatic checks retry after 15 game seconds while the player
is connected on the same map. Spawns do not shorten this delay.
Manual failures show the existing temporary
unavailability message. With the default `false`, a storage failure has no
scheduled retry. A later spawn or command can still retry.
Existing 2.0.2 session rows keep their original group and expiry.

Publish with `dotnet publish VIPCore/modules/VIP_Test/VIP_Test.csproj -c Release -o out/VIP_Test`.
The internal assembly identity stays `VIP_Test_Lifetime_2_2_0` for live replacement.
Publish emits the standard filenames for CounterStrikeSharp discovery. Deploy
only `VIP_Test.dll`, `VIP_Test.deps.json`, `VIP_Test.pdb`, `Dapper.dll` and
`MySqlConnector.dll` from that output under `addons/counterstrikesharp/plugins/VIP_Test/`.
Use the server's shared VipCoreApi. The tracked binaries in `build/` are 2.1.0.
Back up the plugin directory and config together. Restore both on rollback
and preserve all redemption and session rows.

The managed runtime harness exercises game callbacks with simulated timers,
players and storage. Pass `-- --benchmark` for repeated-spawn measurements.

```sh
dotnet run --project VIPCore/tests/VIP_Test.RuntimeTests -c Release
```
Integration tests require an **empty disposable MySQL database**:

```sh
VIP_TEST_TEST_CONNECTION='Server=localhost;Database=vip_test_disposable;User ID=...;Password=...' \
  dotnet run --project VIPCore/tests/VIP_Test.LifetimeTests
```

Tests cover first redemption, reconnect without extension, expired legacy records,
cookie migration, concurrent claims, restart persistence, deployed session migration,
paid VIP protection, and database failure without a grant. The test refuses
nonempty databases and removes its own table afterward.
