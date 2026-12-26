# Gifting

Viewers can give each other one item at a time, or an amount of Scrap, from chat.

## Commands

- `!gift @Bob Resistor` gives Bob one copy of Resistor.
- `!gift @Bob 25 scrap` gives Bob 25 Scrap. `!gift @Bob 25` does the same.
- `!gift` on its own shows usage.

Capital letters, spacing, and punctuation in item names don't matter. If a viewer owns two different
items with the same name, CircuitOS replies with their IDs; use one in place of the name. Your
own currency name works in place of `scrap`.

Gifts go one way and take effect immediately. There is no confirmation step and no undo.

## Who can receive a gift

The recipient needs a saved inventory in that game, which they get from their first pull. CircuitOS
finds them by the name saved with it. After a Twitch name change, the old name applies until their
next pull. If two saved viewers have the same name, the gift is refused rather than guessed.

## What gets refused

Nothing changes when a viewer tries to gift:

- to themselves, or to someone with no saved inventory;
- an item they don't own;
- zero, a negative amount, part of a unit, or more than their balance.

## Shiny and other variants

Variant labels such as SHINY belong to the moment an item is revealed. Inventories count copies of the
base item and don't record which were shiny. `!gift @Bob shiny resistor` is accepted, but
gives one ordinary copy of Resistor.

## Badges and completed collections

- **The sender keeps everything earned.** Badges and completion records stay, even when the gift was
  their last copy. Progress not yet recorded is saved before the item leaves.
- **Received items count for the recipient.** A gift can earn achievements, pay their configured
  rewards, and complete a collection, which also adds it to Discord Role Awards. Each badge pays
  once per viewer, so passing an item back and forth doesn't pay again. If you set
  achievement rewards, remember that friends can help each other reach them.
- Gifts don't count as pulls, and gifted Scrap doesn't affect achievements.

Achievement chat messages follow the **Announce new awards in chat** setting. Gifts don't
appear on the overlay.

## Settings

In **Game Profile → Chat commands**, rename the command or clear **Let viewers gift items and currency to
each other** to turn gifting off. While it is off, CircuitOS ignores the command. Edit the replies in
**Message Templates**; the unknown-item and shared-name replies are fixed.

Gifting is on by default, including for profiles made in earlier versions. Those profiles keep all
their settings. If `gift` is already one of your commands, the new one becomes `!gift-2`
or the next free number.

## Saving

A gift uses the same inventory lock and backup as pulls and salvage. Both viewers are saved together in
one write, so a failed save leaves both unchanged. Every gift creates an inventory backup and
counts toward your backup retention limit.

Scrap gifts appear in both viewers' [Scrap history](salvage.md#scrap-history) as **Gift sent** and
**Gift received**, with the other viewer's name.
