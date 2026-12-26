# Duplicate Salvage

Salvage safely converts duplicate copies into Scrap. It never consumes the
viewer's final copy of a component.

## Commands

- `!salvage basic` salvages every extra Basic component.
- `!salvage quantum` salvages every extra Quantum component.
- `!salvage <event key>` salvages extras from an event collection.
- `!salvage all` explicitly salvages extras from every catalog collection.
- `!scrap` displays the viewer's current Scrap balance.

An empty `!salvage` command only shows usage. This prevents accidental
inventory-wide salvage.

## Values

| Collection | Scrap per extra copy |
| --- | ---: |
| Basic | 1 |
| Power | 2 |
| Advanced | 3 |
| Broken | 5 |
| Quantum | 10 |

Event collections define their own positive `salvageValue` in
`components.json`.

## Inventory Schema

The wallet is created the first time a viewer earns Scrap. Each change is saved with it:

```json
"wallet": {
  "scrap": 12
},
"scrapHistory": [
  { "atUtc": "2026-12-26T12:00:00.0000000Z", "amount": 0, "reason": "opening", "balance": 7 },
  { "atUtc": "2026-12-26T12:05:00.0000000Z", "amount": 5, "reason": "salvage", "balance": 12, "detail": "5 extra components from Basic" }
]
```

## Scrap history

Select a viewer in **Viewer Inventory** and expand the history section to see recent changes,
newest first, with the time, amount, reason, and resulting balance.

- CircuitOS keeps the **50 most recent entries per viewer**. Older entries are dropped; the
  balance is never affected.
- Viewers who already had a wallet keep their balance and start with one opening entry. Earlier
  earnings were not recorded, so CircuitOS does not guess at them.
- If a balance changed without an entry, for example after a manual edit or running an older
  version, the difference appears as **Changed outside this history**.
- History is part of the viewer's inventory record. Backups and restores include it, resetting a
  viewer removes it, and shared modules and collection packs never contain it.

Salvage shares the redemption inventory lock. It validates the result, creates a
timestamped backup, and atomically replaces `inventory.json`. If validation or
saving fails, no live inventory changes are committed.

The five permanent values also have code fallbacks while the live catalog is
being upgraded. Event collections require an explicit value.
