# 1.2 Economy Assistant scope

Approved by the owner on 2026-09-04, including Scrap value balancing. Replaces the detailed analytics dashboard proposal. The 1.1 candidate remains parked.

Help streamers choose collecting pace and duplicate payouts through explained suggestions and optional automatic adjustments. Retain manual Economy and Rate Lab controls.

- Goals: relaxed, balanced, longer collection journey. Bounded heuristics, never a promise of completion time or engagement.
- Explicit target Scrap per salvaged duplicate. Wallet accumulation is not evidence of inflation: there is no spending operation yet.
- Preview current/suggested permanent collection weights, normalized base probabilities, and salvage values with reasons.
- Automatic off by default; at least 100 new tracked pulls and 24-hour cooldown; gradual adjustments anchored to the streamer's baseline. Preserve zero-weight and event collections, tiers, variants, achievement rewards.
- Settings, bounded history and changes commit in one backed-up atomic catalog write. Pin profile identity; reject stale proposals and stale editor saves.
- Undo latest applicable adjustment without overwriting intervening edits, and pause automation.
- Preserve earned wallet balances, items, badges. New salvage payouts apply when salvaging, including duplicates already held; explain this in UI.

Use current snapshots and existing 1.1 tracked-pull counters. Do not invent historical activity. Label estimates and limitations involving featured boosts/events/tiers/duplicate protection. Only successful new pulls satisfy the sample gate. Skip automatic tuning when active modifiers invalidate the estimate. An assistant failure after inventory commit must never cause a refund or repeated pull.

## Algorithm

Capture baseline weights when settings are configured or catalog is manually saved. Compute tier-aware missing-item probability per permanent collection. Relaxed and balanced tilt toward missing coverage using centered factors .5 and .25; long mildly reinforces authored rarity using centered .25 factors. Center factors by baseline share to preserve total permanent weight; clamp targets within baseline +/-50%, approach by at most10% per change. Payouts approach the explicit target gradually. This is a local deterministic heuristic, with no telemetry or external AI service.

## Verification

Test bounds, zero/event collections, small samples, cooldowns, profile isolation, stale tokens, safe undo, malformed state, backups, inventory preservation and failed adjustment after successful redemption. Verify real UI with synthetic data including dirty editors and request races. Run runtime/admin/Twitch/cloud regressions. No publication authorized.
