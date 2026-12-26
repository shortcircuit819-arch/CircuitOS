# Economy Assistant Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** Ship a local 1.2 development build with collecting and Scrap suggestions, optional auto balancing and safe undo.

**Architecture:** Pure evaluator plus profile-pinned service; assistant state/history stored atomically with catalog changes. Compact controls atop existing Economy page, with revision guards against stale editor writes.

**Tech Stack:** .NET9, existing IDataStore, vanilla JS/CSS, no new dependencies.

**Spec:** docs/analytics-1.2-scope.md

## Global Constraints

Work only in analytics-1.2 worktree. No live data, OAuth, pushes or publication. Preserve earned balances/items/badges; atomic backed-up catalog writes; auto opt-in,100 new pulls,24h cooldown; explicit payout target and honest estimate labels.

### Task1: Runtime evaluator and service

Files: new EconomyAssistantEngine.cs and CircuitService.EconomyAssistant.cs; Core.cs, Program.cs and runtime tests. GET /api/economy-assistant supplies settings/summary/recommendations/previewToken/automatic/history. POST settings/apply/undo carry profileId and token; save config carries expectedRevision.

- [x] Implement pure finite validated recommendations, stable baseline bounds and tier-aware snapshot coverage.
- [x] Implement settings/apply/undo with strict reads, profile pinning, stale409 rejection, one catalog commit and bounded history.
- [x] Protect general saves and integrate best-effort automatic changes after saved redemptions.
- [x] Test zero/event collections, bounds,100 new pulls,24h cooldown, stale actions, malformed state, safe undo and unchanged inventory.

Run: dotnet run --project tools/runtime.tests/CircuitOS.Runtime.SmokeTests.csproj -- data

### Task2: Admin UI

Files: tools/admin/app.js,index.html,styles.css; tools/admin.tests/editor-state.test.cjs.

- [x] Add compact goals/payout/auto controls, preview/apply and collapsible history/undo.
- [x] Explain payout timing and estimate limitations; retain existing manual economy information.
- [x] Preserve dirty editors, pin profiles, guard pending requests and reject stale saves.
- [x] Add focused state tests; run node --test tools/admin.tests/editor-state.test.cjs.

### Task3: Review and dev build

- [x] Inventory-safety/security review all writes and failure boundaries.
- [x] Run runtime/admin/Twitch/cloud regression suites.
- [x] Synchronize four product version locations to1.2.0 development; no dependency version edits.
- [x] Build Debug and visually verify isolated synthetic data at8805: preview/settings/apply/undo, responsive rendering and no page errors.
- [x] Update roadmap, release train, user guide, patch notes and HANDOFF with actual behavior and verification.

## Execution record

Runtime: achievement_scope. Admin: odds_fix. Manager: documentation and integration checks. Reviewer: odds_test after implementation. User approved implementation; no repeated plan gate.1.1 stays parked, no publication.
