# Managed comparison: VIP_HitSound

## Identity and acceptance

Measured 2026-12-08 on Windows 10.0.26300 x64, SDK 10.0.400, .NET 10.0.11, workstation GC.

- Baseline revision supplied by integrator: `b1795c6`.
- Frozen baseline source SHA256: `0C3AD81A9410CF88B8A91D39210FA70103529C107EF16A277B8083963609EE2F`.
- Final candidate source SHA256: `E2B3DEAA891C073C47FCD415F010DBFE4D579FE9557726954AE17893BAF12A0B`.
- Source-linked shared suite: **22 passed / 0 failed** against baseline. Final candidate: **43 passed / 0 failed** (22 shared + 21 candidate-specific).
- This report supersedes the rejected earlier candidate with per-hit legacy index construction. Its allocation regression is not present in the final source measured here.

All measurements use real `JsonSerializer.Deserialize<T>` in the API stub. Fixed roster: 20 controllers/four dead observers. One registered hurt delegate, reusable event, no private-name reflection, no forced GC, output recording disabled but output counters asserted. Timing includes stopwatch sampling. This is a managed model, **not** engine/server/network latency.

## Controlled JIT comparison

Four sequential pairs, **AB / BA / AB / BA**, both sources with `DOTNET_TieredCompilation=0`. Each of 16 cases warms 10,000 callbacks and measures 50,000 callbacks: 6.4 million measured callbacks total. This controlled run predates the runner's added minimum wall-clock warmup; reproduce its warmup with `-WarmupMilliseconds 0` (not the current 1000 ms default). Other process settings are unchanged; `DOTNET_TieredPGO` was unset. Values below are ranges across all four paired processes, not pooled percentiles or confidence intervals.

All timings are **microseconds per callback**, `baseline → candidate`:

| API / scenario | Mean | p50 | p95 | p99 |
|---|---:|---:|---:|---:|
| Notifying / normal private | 1.650–1.681 → 0.220–0.229 | 1.5 → 0.2 | 2.1–2.3 → 0.2–0.3 | 2.5–2.9 → 1.9–2.1 |
| Notifying / normal + observers | 2.207–2.255 → 0.544–0.553 | 2.0 → 0.5 | 2.7–2.8 → 0.5 | 2.9–3.9 → 2.4 |
| Notifying / explicit headshot | 1.660–1.668 → 0.231–0.235 | 1.5 → 0.2 | 2.1 → 0.2 | 2.3–2.6 → 0.5 |
| Notifying / emit + observers | 1.475–1.507 → 0.477–0.489 | 1.3 → 0.4–0.5 | 1.9–2.0 → 0.5 | 2.1–2.3 → 0.8–0.9 |
| Legacy / normal private | 1.628–1.651 → 1.298–1.443 | 1.5 → 1.2–1.3 | 2.1–2.2 → 1.7–2.0 | 2.4–2.8 → 2.1–2.4 |
| Legacy / normal + observers | 2.164–2.234 → 1.637–1.760 | 2.0 → 1.5–1.6 | 2.7–2.8 → 2.1–2.3 | 2.9–3.8 → 2.4–2.9 |
| Legacy / explicit headshot | 1.626–1.664 → 1.302–1.400 | 1.5 → 1.2–1.3 | 2.1 → 1.7–1.9 | 2.3–2.6 → 2.0–2.3 |
| Legacy / emit + observers | 1.484–1.533 → 0.972–0.987 | 1.3 → 0.8–0.9 | 1.9–2.0 → 1.3–1.4 | 2.1–2.5 → 1.5–1.6 |

All allocation measurements are **bytes per callback**, identical across these pairs:

| Scenario | Baseline | Candidate notifying | Candidate legacy |
|---|---:|---:|---:|
| Non-VIP | 0 | 0 | 0 |
| Feature disabled | 0 | 0 | 0 |
| Teammate (FFA off) | 1152 | 0 | 0 |
| Normal off | 1408 | 0 | 0 |
| Normal private | 1600 | 104 | 1168 |
| Normal + observers | 2296 | 104 | 1168 |
| Explicit headshot | 1656 | 104 | 1168 |
| Emit + observers | 2048 | 200 | 944 |

Non-VIP/disabled paths are already cheap; no blanket CPU win is claimed for every gate. For example, controlled disabled means are 64–66 ns baseline vs 64–69 ns candidate (notifying). The timestamp resolution is 100 ns, so individual near-zero percentile values are not meaningful fine-grained native timings.

## Counters and unchanged workload

Counts below refer to **50,000 measured callbacks**, excluding warmup:

- Playback JSON deserializations: baseline **50,000**, notifying candidate **0** (warmed group cache), legacy candidate **50,000** (deliberate live fallback). Teammate/off candidate JSON count **0**.
- Cookie reads after warmup: **0** for both sources.
- Private normal/headshot: **50,000** client commands and **50,000** recipients for both sources.
- Normal + four observers: **250,000** client commands/recipients for both sources.
- Emit + four observers: **50,000** emits / **250,000** recipients for both sources.
- Observer scenarios: baseline **50,000** `GetPlayers` scans and **3,200,000** slot lookups; candidate **0** `GetPlayers` calls but **3,150,000** direct slot lookups. This optimization does **not** eliminate slot scanning; the model skips the attacker's slot and avoids collection allocation.
- Private scenarios: zero player scans/slot lookups. Early-out scenarios have no sound recipients.

## Runtime-default JIT follow-up

An initial default-JIT run with only 10,000-call warmup showed materially slower legacy playback timing despite lower allocations. Treating short call-count warmup as sufficient is unsafe: tiering/PGO transitions may differ between processes and between the cached first half and live-read second half. That explanation is a hypothesis, not an established cause. Controlled no-tiering results above are not a substitute for default-runtime acceptance.

The runner now warms **at least 10,000 callbacks AND at least 1000 ms per scenario**, reporting actual warmup iterations/time and tiering environment. The final follow-up used two sequential pairs **AB / BA**, tiering and PGO environment unset (runtime defaults), 50,000 measured samples/case: **3.2 million measured callbacks**. Across its 64 scenario warmups, actual counts ranged **608,000–216,396,000** callbacks and elapsed times **1000.0000–1001.0595 ms**. Source hashes match the controlled comparison.

All values below are **microseconds per callback**, range across the two pairs, `baseline → candidate`:

| API / scenario | Mean | p50 | p95 | p99 |
|---|---:|---:|---:|---:|
| Notifying / normal private | 0.870–0.977 → 0.115–0.119 | 0.8 → 0.1 | 1.1–1.5 → 0.1 | 1.5–2.0 → 0.2–0.4 |
| Notifying / normal + observers | 1.177–1.851 → 0.350–0.371 | 1.1–1.6 → 0.3 | 1.4–2.7 → 0.4–0.5 | 1.9–3.2 → 0.6–0.7 |
| Notifying / explicit headshot | 0.931–1.454 → 0.127–0.147 | 0.8–1.4 → 0.1 | 1.4–2.0 → 0.2 | 1.7–2.2 → 0.3–0.4 |
| Notifying / emit + observers | 0.821–0.825 → 0.324–0.360 | 0.7 → 0.3 | 1.1 → 0.3–0.6 | 1.3–1.4 → 0.7 |
| Legacy / normal private | 0.867–0.911 → 0.730–0.738 | 0.8 → 0.7 | 1.0–1.2 → 1.0–1.1 | 1.4–1.5 → 1.3 |
| Legacy / normal + observers | 1.181–1.249 → 0.984–1.031 | 1.1 → 0.9 | 1.6–1.7 → 1.4–1.6 | 2.0 → 1.6–1.9 |
| Legacy / explicit headshot | 0.919–0.955 → 0.749–0.754 | 0.8 → 0.7 | 1.2–1.4 → 1.0–1.1 | 1.4–1.7 → 1.3 |
| Legacy / emit + observers | 0.843–0.883 → 0.631–0.664 | 0.7–0.8 → 0.6 | 1.1–1.3 → 0.8–1.0 | 1.4–1.5 → 1.0–1.1 |

**The earlier legacy mean-time regression did not reproduce with sustained warmup.** Every measured final playback case improved mean time and allocations in both paired runs, including legacy/no-event fallback. All bytes/op and workload counters match the controlled table above. This does not establish a universal per-percentile win: legacy-private p95 in one pair was 1.0 → 1.1 µs, and baseline observer/headshot timing varied appreciably. Warmup sensitivity supports treating the earlier results as diagnostic rather than final acceptance; no particular runtime mechanism is asserted as the proven cause.

## Reproduction and limitations

Use the commands in [README](README.md). A/B requires an explicit baseline source path. Local ignored artifacts retain raw per-run JSON, source-hash manifests and comparison CSV; do not commit binaries/logs/raw artifacts. The report provides the essential portable evidence.

These are **steady-state, warmed-callback measurements**. First group catalog compilation and catalog rebuild after reload are **not timed**; no claim is made that the cold path or reload rebuild is faster.

No native candidate acceptance was obtained. Matching CS2/Metamod/CSS LAN testing remains required for native entity safety, game-thread ownership, actual sound delivery, recipient filters, maps, reconnect and hot unload/reload. The managed suite does not start or alter any server. Do not interpret these measurements as real-server tick p95/p99 or as permission to terminate a listener on an unrelated UDP port.
