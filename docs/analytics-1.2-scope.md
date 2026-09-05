# 1.2 analytics scope proposal

Status: existing behavior assessed; implementation scope awaiting review.

Existing analytics provides current inventory and balance snapshots. It has no daily pull or
salvage history. Achievement lifetime pull counters lack dates for individual pulls.

Proposed dashboard:

- 7, 30 and 90 day activity: pulls, distinct active collectors, pulls per collector and
  new/returning collectors since tracking began. Active means a successful pull or salvage.
- Scrap earned through salvage and achievement rewards, shown separately.
- Current circulation, average/median balances and balance distribution.
- Clear tracking-start and incomplete-history labels. No estimates of past activity.

Record bounded UTC daily counters per viewer in the existing inventory transaction, alongside
the pull, salvage or reward it describes. Keep 90 days of daily buckets plus cumulative totals;
do not store chat logs or add telemetry. Existing balances become opening balances and earlier
achievement rewards are not counted as new earnings on upgrade.

No spending operation exists yet, so this release must not infer spending from balance drops.
The later shop/ledger milestone will add actual spend tracking. Resetting viewer data removes
its embedded analytics; restoring a backup rewinds those counters. A durable audit log is a
different feature from this dashboard.

Tests must cover atomic counter updates, repeated backfill, retention/date boundaries,
profile isolation, snapshot compatibility, corrupt data, and read-only dashboard refreshes.
