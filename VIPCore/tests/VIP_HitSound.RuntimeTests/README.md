# VIP_HitSound managed runtime runner

Package-free **net10.0 executable**, source-linked against the real module. It does not load CounterStrikeSharp/native engine or contact a server/DB. Default source is the worktree module; `HitSoundSource` can select the frozen baseline or another candidate. No production file is changed by this runner.

Run commands from the repository root (PowerShell, .NET SDK 10):

```powershell
# Shared behavior, candidate source by default
dotnet run --project VIPCore/tests/VIP_HitSound.RuntimeTests -c Release

# Shared + candidate-only cache/lifecycle invariants
dotnet run --project VIPCore/tests/VIP_HitSound.RuntimeTests -c Release -- --candidate

# Frozen source from a separate baseline checkout (replace with your absolute path)
$baseline = 'E:/baseline-worktree/VIPCore/modules/VIP_HitSound/VIP_HitSound.cs'

# Identical shared tests linked to original baseline
dotnet run --project VIPCore/tests/VIP_HitSound.RuntimeTests -c Release `
  "-p:HitSoundSource=$baseline"

# Repeated paired A/B; four sequential pairs, alternating AB / BA / AB / BA
& VIPCore/tests/VIP_HitSound.RuntimeTests/Run-AB.ps1 -BaselineSource $baseline -Iterations 50000 -Pairs 4

# Stable-JIT comparison (identical setting for BOTH sources; restored afterwards)
$previousTiered = $env:DOTNET_TieredCompilation
try {
  $env:DOTNET_TieredCompilation = '0'
  & VIPCore/tests/VIP_HitSound.RuntimeTests/Run-AB.ps1 -BaselineSource $baseline -Iterations 50000 -Pairs 4 `
    -OutputDirectory VIPCore/tests/VIP_HitSound.RuntimeTests/artifacts/no-tiering
} finally { $env:DOTNET_TieredCompilation = $previousTiered }

# Single managed measurement (same command supports -p:HitSoundSource=...)
dotnet run --project VIPCore/tests/VIP_HitSound.RuntimeTests -c Release -- `
  --benchmark --iterations 50000 --label candidate --output candidate.json
```

This is not a VSTest/MTP test project: use `dotnet run`, not `dotnet test`. A failed assertion returns exit 1. Do not use `--no-build` when changing `HitSoundSource`. Do not run two builds of this project concurrently (shared bin/obj). The A/B script stops on any build or runtime failure, and accepts `-BaselineSource` / `-OutputDirectory`. Artifacts, logs and build outputs are ignored locally.

## Stub contract

- Production target: net10.0, CounterStrikeSharp.API NuGet **1.0.376**. Runner verified on SDK **10.0.400**, runtime **10.0.11**, Windows x64. Stubs model only the consumed managed surface, not native ownership/threading.
- `BasePlugin` stores registered event delegates; hurt is dispatched through the registered `Func<EventPlayerHurt, GameEventInfo, HookResult>`. Tests never invoke private members by reflection or rely on private field/method names. A stopped old registered delegate is also tested after deregistration.
- Listener maps model map start/end, disconnect-post and command pre/post callbacks. `Server.NextWorldUpdate`/`NextFrame` enqueue; `Advance` executes only the current batch, making reload ordering deterministic. `RemoveListener`, `DeregisterEventHandler` and `RemoveCommandListener` are observable.
- Fake VIP base subscribes spawn/loaded/removed exactly as the real `VipFeatureBase` constructor does. Unregister does **not** silently remove those subscriptions, so missing candidate cleanup fails tests. `FakeApi` has no reload event; `NotifyingApi` adds public `event Action? ConfigReloaded` for production's optional reflection discovery.
- Every `GetFeatureValue<T>` actually calls `JsonSerializer.Deserialize<T>` on the current group JSON. No cached typed-object shortcut. Counters include deserialization attempts (including failures), cookie reads, group/VIP/access/state reads.
- Group, feature access, state and cookies are mutable independently. Cookies are keyed by SteamID + cookie key. Player sessions, slot replacement and same-SteamID reconnect are explicit scenarios.
- Menu options capture callbacks, text and disabled state. Translation is deterministic `key:args`. Clicking a disabled item fails; duplicate labels can be selected by position to check original duplicate-name behavior.
- Commands, emits, recipient slots and volume are recorded. Player pawn/observer handles permit same-tick changes. `Utilities.GetPlayers` models connected/valid players via a 64-slot scan; `GetPlayerFromSlot` counts direct lookups. `PlayerScans == 0` alone does **not** prove no spectator scan: inspect `SlotLookups` too.

## Coverage

**22 shared tests** cover normal/headshot defaults and fallback, explicit off/missing choice, hurt validation, teams/FFA, live VIP/access/state, malformed/empty JSON, entry filtering, duplicate names (clicked preview vs first-name hurt), recipient eligibility/disconnected players/same-tick observer changes, private previews, cookie defaults, all volume steps, path volume/clamp/invariant formatting, emit precedence and non-clamped emit volume, menu persistence and player lifecycle invalidation, idempotent initialization and quiet stopped behavior.

**21 candidate-only tests** cover one catalog per group (shared by players), optional successful reload event, no-event live fallback, pre-command invalidation and pending live reads, partial/no-final-event and unauthorized attempts, repeated pending command coalescing, failures not cached, early-outs with counters, live authorization with a warm cache, map/disconnect invalidation, SteamID/slot/session identity, stale-menu refresh on generation/group changes, structural-equality fallback, old callback access guards, all subscription cleanup, queued callback after unload, unload-before-deferred-initialize, duplicate registration and disconnected recipients.

## Benchmark and interpretation

Each process measures 16 scenarios: notifying/legacy API × non-VIP, disabled, teammate, off, normal-private, normal-with-spectators, explicit headshot, emit. Fixed roster: 20 controllers, four dead observers. Each case warms at least 10,000 callbacks **and** at least 1000 ms, then measures 50,000 callbacks by default. Raw rows record actual warmup counts/time. Set `--warmup-ms` on the runner or `-WarmupMilliseconds` on the A/B script to override the time minimum (0 reproduces the earlier call-count-only diagnostic runs). A reusable event and the registered delegate are used; output recording is disabled but recipients/command/emit counters still validate the workload. No forced GC.

The script records SDK, source paths and SHA256 in `manifest.json` and rejects a source change during an individual run. Per-run JSON records runtime/OS/architecture, tiering/PGO environment, sample count, mean ns/op, **p50/p95/p99**, current-thread bytes/op, GC collection counts and API/player/output counters. Timing includes timestamp sampling overhead and managed stubs. Sample array allocation and warmup are outside measured allocations. CSV compares each paired run without hiding run-to-run variability. Sequential AB/BA limits order bias but is not a statistical proof; inspect all pairs. Legacy/no-notification mode intentionally does live JSON reads and can have a different allocation tradeoff than the cached API path.

Measured source hashes, test results, controlled/default-runtime comparisons and limitations are in [PERFORMANCE](PERFORMANCE.md).

These numbers cannot establish native entity safety, game-thread correctness, actual sound delivery, native recipient-filter cost, server tick latency or network p95/p99. Acceptance still requires a real matching CS2/Metamod/CSS LAN session: enemy/team/FFA hit, observer switch, map change, reconnect, menu after reload, partial/unauthorized reload, hot unload/reload. No external server is started or modified here.
