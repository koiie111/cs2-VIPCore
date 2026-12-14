# VIP_HitMarker managed runtime tests

The console runner compiles the module source directly against deterministic CounterStrikeSharp and VIPCore stubs. It does not load a server, native libraries, or the real VIPCore plugin. Run from the repository root with the .NET 10 SDK:

```powershell
dotnet run --project VIPCore/tests/VIP_HitMarker.RuntimeTests -c Release
```

To run the shared contract tests against a pinned baseline checkout, supply the absolute path to its module source (not a compiled assembly):

```powershell
$baseline = 'C:/path/to/baseline/VIPCore/modules/VIP_HitMarker/VIP_HitMarker.cs'
dotnet run --project VIPCore/tests/VIP_HitMarker.RuntimeTests -c Release "-p:HitMarkerSource=$baseline" -- --baseline
```

`--baseline` runs the shared cases, including the baseline's retained managed timers. The default suite additionally asserts candidate behavior such as listener teardown, deferred-removal filtering, serial/session reuse, and the off-path counters. Neither mode uses wall-clock time for fixture expiration.

For an opt-in managed comparison, append `--bench` after `--` (combine it with `--baseline` for the baseline source). The benchmark warms each hit path, measures 4,000 dispatches per scenario, and reports counts, allocated bytes, and latency percentiles. The idle case dispatches 4,000 Tick/CheckTransmit pairs after the last marker settles; its registration/removal counts include the transition into idle. Hit cases measure repeated hits on one shooter, not native snapshot delivery. Treat timing and allocation figures as fixture measurements only: fake native operations, event dispatch, recording, JSON deserialization, and fake rosters all contribute. Actual expiry cadence, engine removal, snapshot visibility (including HLTV/Replay), reload and in-game performance still require LAN verification.
