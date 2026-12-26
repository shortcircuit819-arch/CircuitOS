# CircuitOS Configuration Editor

CircuitOS Control Core is a local-only desktop interface for managing a live
collection-game profile. Circuit Components is the default profile.

## Launch

Double-click:

`tools\admin\start-admin.vbs`

The silent launcher starts the self-contained .NET CircuitOS application. The
Control Core opens in its own window without a command prompt or browser tab.
Close the CircuitOS window to stop its private local server.

## Editable Configuration

- Permanent collection names, keys, weights, and salvage values
- Component IDs and display names
- Per-collection item variants (label and roll chance) and per-item variant
  display
- Per-collection rarity tiers (label and weight), per-item tier assignment, and
  bulk tier assignment (assign-all / assign-unassigned)
- Rare pull labels
- Event enable state and local start/end times
- Featured boost name, state, and collection multipliers
- New permanent collections and events
- Bulk names/CSV collection import with generated IDs and validation preview
- Collapsible collection summaries, cross-catalog item search, and bounded item scrolling
- Event deletion with confirmation
- Scrap circulation, average and median balances
- Duplicate pressure and unclaimed Scrap by collection
- Top Scrap balances
- Searchable read-only viewer collection details
- Achievement goals, automatic collection badges, optional Scrap rewards, and chat/OBS celebrations
- Rate Lab with expected rates, tier-aware simulated redeem distribution,
  per-part odds, a rarity-tier breakdown panel, and exact three-identical-pulls
  odds
- Discord-ready patch note drafts generated from editor changes
- Discord role award queue driven by recorded collection completions
- Backup history, validation previews, downloads, comparisons, and recovery
- Versioned branding, terminology, and live theme configuration
- One-click Twitch connect that creates the channel-point reward and goes live

**Stats and rates** on Home shows effective pull rates using active event windows and the
current featured boost.

The Collection Importer supports names-only lists and CSV files (`id,name` with
an optional `tier` column). It can create a permanent collection or append to an
existing one. Reviewing the import does not save; applying it joins the normal catalog autosave flow. See
`docs/collection-importer.md` for formats and preview rules.

Large catalogs are rendered on demand. Collection item inputs are created only
when a collection is expanded, and Viewer Inspector item rows are created only
when that viewer collection is opened. This keeps navigation responsive without
changing the stored catalog or inventory format.

The Rate Lab uses the values currently shown in the editor, including unsaved
changes. Simulations are limited to 100,000 redeems and never read or modify a
viewer inventory. When a collection defines rarity tiers, both the breakdown
panel and the simulation weight items by their tier.

## Economy Assistant

The 1.2 development build adds guided collecting-rate and Scrap payout tuning to **Economy**.
Preview suggestions, choose an explicit payout target, and optionally enable gradual automatic
balancing. See the [Economy Assistant guide](economy-assistant.md) for observation limits,
existing-duplicate payout behavior, and safe undo.

## Catalog autosave

In 1.2, Home rate controls, Collections, Events, Featured Boost and Rate Lab share
catalog autosave. Valid edits save after a short pause. The catalog status distinguishes
waiting, saving, saved and changes that need attention. Blank or invalid fields stay in
the editor without replacing the last valid saved configuration.

Use **Undo** to restore a recent acknowledged catalog change from this app session.
Up to ten changes are kept per profile. Undo restores catalog and boost settings only;
viewer items, badges and earned currency are unaffected. Reloading catalog data or applying
an assistant adjustment clears incompatible undo history. Existing backups provide recovery
beyond the current session. Each autosave adds one, and by default only the 30 most recent
catalog backups are kept, so a long editing session can replace older ones. Discard unsaved catalog edits separately when an incomplete edit
needs to be abandoned.

Failed saves retain your edits and offer Retry. If another editor or automatic balancing
changed the saved catalog, CircuitOS stops rather than overwriting it. A contextual reload
can adopt saved catalog values after confirmation; other pages' unsaved settings are preserved.

The four global Import, Export, Refresh and Save buttons are removed. Game Profile,
Appearance, Messages, Overlay and Achievements keep their own save actions. Operational
viewer information continues refreshing automatically. Module/pack import and collection
sharing remain available in their relevant screens.

## Achievements

Open **Achievements** for the selected profile to configure automatic collection
badges, custom goals, optional currency rewards, and chat/OBS celebrations.
Use **Save Achievements** to apply these settings independently of catalog edits.
The save also checks existing viewers in that profile, silently recording eligible
awards and paying each configured reward once. Startup checks all profiles,
including profiles that are not Live.

In Viewer Inventory, expand **Achievements · N earned** for earned badges,
progress, and pulls recorded since tracking started. This section starts collapsed.
Historical awards use current holdings and saved completion records;
earlier pull counts and earning dates are not guessed. Existing awards remain after
goal edits or removal. The configurable badge command defaults to `!badges`, with
a page number such as `!badges 2`; upgraded profiles may receive a numbered alias
to avoid existing commands.

If a check fails, the screen names the affected profile and offers **Retry
historical awards for all profiles**. Save or discard unsaved achievement edits
before retrying. See the [achievements guide](achievements.md) for the four custom
goal types, reward behavior, overlay controls, and recovery details.

## Patch Notes

The Patch Notes screen compares the current editor values with the configuration
loaded at the start of the session. It summarizes collection, component, rate,
Scrap, event, and featured boost changes in Discord Markdown. Saving does not
clear the draft. After posting it, use **Mark Published** to make the current
editor values the starting point for the next update.

Discord messages are limited to 2,000 characters. The character counter turns
amber when a draft needs to be shortened or split into multiple posts.

## Discord Role Awards

The Discord Roles screen reads one-time collection completion dates from
`inventory.json`. Each completion appears as a pending task until **Mark
Assigned** is used. The app records that acknowledgement in
`discord-role-awards.json`; it does not edit the viewer inventory or assign the
Discord role automatically.

Role names are configurable per collection and should exactly match the names
used in the Discord server. Assignment history includes an Undo control for an
accidental acknowledgement. The server validates every acknowledgement against
a real recorded completion before saving it.

## Backup & Recovery

The Backups screen manages timestamped recovery points for `components.json`,
`featured-boost.json`, and `discord-role-awards.json`. Select a backup to see a
summary of how it differs from the live file, validation results, and the stored
JSON before taking action.

Backups can be downloaded for off-machine archiving. Restore validates the
selected JSON and its references against related live configuration. Immediately
before replacement, the current live file is saved as another timestamped
backup. Backup filenames are resolved only inside the managed backup directory.

Viewer `inventory.json` files are intentionally excluded from listing, preview,
download, and restore operations.

## Game Profile and Setup

The Game Profile (formerly "Branding") is stored in `system-profile.json`. The
profile controls the game, administrator, redemption, item, collection, and
currency names plus the core interface colors and chat command names. Stable
data keys remain unchanged. CircuitOS platform attribution remains fixed outside
the editable profile.

For a new installation, the setup wizard lets you choose a starting catalog, name
your game and redemption, add starter items, and review the result. Optional
wording fields keep their defaults until you expand them. You can change those
names later in Game Profile. New blank games use Scrap for their in-game currency;
existing profiles retain their configured name. This currency is separate from
the Twitch channel points viewers spend to redeem a pull.

Enabling a profile for rewards does not confirm that Twitch is connected or that
OBS is displaying the overlay. Check Twitch connection and reward setup separately,
then verify a real redemption. The stream setup guide can be expanded when needed
and remembers your preference. See `docs/installation-and-updates.md` for the workflow.

In Overlay Editor, use the sample states to check appearance, then copy the profile's
overlay file path into an OBS Browser Source with Local file enabled. Set the source
to 1920 by 300. The editor preview does not verify OBS or Twitch; confirm the reveal
in your actual scene after saving your overlay settings.

## Message Templates

The Messages screen edits 21 viewer-facing chat templates for pulls (including
the optional variant-pull message), completions, inventory, balance, duplicates,
collection details, salvage, and [gifting](gifting.md). Each template has a whitelist of supported
placeholders, a rendered sample, 450-character validation, an individual Reset
control, and Reset All Messages. The variant-pull message is optional — leaving
it blank disables that extra line.

Messages are stored inside `system-profile.json` and use the profile backup and
recovery path. Native Twitch applies saved messages immediately — the next pull
or command uses them, with nothing to reinstall. Standardized error messages
remain non-editable for troubleshooting consistency.

## Safety

- The server binds only to `127.0.0.1`.
- The editor writes live `components.json`, `featured-boost.json`, the separate
  `discord-role-awards.json` acknowledgement file, and `system-profile.json`.
- `inventory.json` provides analytics, viewer details, role eligibility, and
  achievement progress. Achievement checks can add earned records and configured
  rewards; they commit together through the locked inventory write path. Viewer
  reset, item removal, and recovery are separate explicit controls.
- Client and server validation reject invalid IDs, duplicate component IDs,
  negative weights, invalid salvage values, bad event windows, and broken boost
  references.
- Inventory changes create timestamped backups in that profile's `config-backups`
  folder before atomic replacement. Invalid achievement settings, malformed
  inventory, and overflowing rewards do not cause partial grants.
- Discord role acknowledgement updates use the same atomic replacement and
  timestamped backup process.
- Recovery creates a new backup of the outgoing live file before restoring the
  selected version.
- Catalog autosave and Undo use the existing validated, backed-up configuration write path.

The editor updates the selected profile data. Use profile modules or collection packs to share game configuration.
