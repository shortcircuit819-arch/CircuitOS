# Economy Assistant

Available in the **1.2.0 development build**. Open **Economy** in the selected game profile.
The 1.1.0 achievements candidate is kept separately for testing; this feature is not published yet.

## Choose the game you want

Choose a collecting goal and a target Scrap payout per duplicate, then save the assistant
settings. Relaxed favors collections where current viewers have more items left to find;
balanced makes a smaller adjustment; a longer journey gently reinforces the original rarity
pattern. These are tuning suggestions, not guaranteed completion times.

The goal explanation appears beside the selector. If settings have unsaved changes,
save them before previewing a suggestion; the preview uses saved assistant settings.
Currency labels follow the selected profile's in-game currency name, which is
separate from Twitch channel points.

The payout target is your intended average duplicate reward. The assistant scales relative
collection payouts to preserve the rarity pattern, using base collection rates and estimated
duplicate likelihood. With no expected duplicates, it uses base collection rates. Whole-number
payouts mean the average may not match the target exactly. It is independent of current
wallet balances. Until viewers have a way to spend Scrap, a rising balance alone does not tell
you that your economy is unhealthy.

Review the proposed changes and reasons before applying. Collection weights are relative:
changing one can affect the others' probabilities. The preview distinguishes weights from
base collection chances. Featured boosts, events and duplicate protection can change actual
pull behavior; the assistant's snapshot estimates are not a historical activity report.

## Scrap and existing viewers

The assistant changes salvage values used when duplicates are salvaged. This includes
extra copies viewers already hold. Existing wallet balances, items and badges stay intact.
It does not take back earned Scrap or change achievement rewards.

## Optional automatic balancing

Automatic balancing starts off. Enabling it is a per-profile choice. It waits for at least
100 newly tracked successful pulls and a 24-hour cooldown before an adjustment. Settings
changes, applied adjustments and undo restart the observation gate. It does not count old
pulls as new activity, and it does not collect chat logs or send data to an AI service.

Weight targets stay anchored to your saved baseline, within 50% of its values, and move at most
10% per adjustment. Salvage payouts move by at most 20% or one Scrap, whichever is larger.
Disabled collections and event configuration stay under your manual control. Automatic tuning
pauses while a featured boost, duplicate protection or an active event makes the estimate unsuitable. Check its status for the reason it
is waiting rather than expecting every pull to trigger a change.

## History, undo and manual editing

Expand change history to see what changed and why. Undo is available for an applicable recent
adjustment; it will not overwrite an intervening manual edit. Undo also turns automatic
balancing off. It restores configuration values, not currency already earned by salvaging.

Wait for catalog autosave to finish, or discard incomplete catalog edits, before applying a suggestion. If the catalog changes while your
editor is open, use the contextual reload before editing the saved values again. CircuitOS rejects stale proposals and saves
instead of silently overwriting newer rates. Existing backups remain available for broader
recovery. Restoring a catalog backup restores its game values but clears assistant settings and
history, leaving automation off. Imported modules also start with automation off; shared files
cannot opt you into automatic changes.
