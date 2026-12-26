<p align="center"><img src="tools/admin/circuitos-icon.png" alt="CircuitOS logo" width="160"></p>

# CircuitOS

**Turn Twitch channel points into a collection game for your community.**

Viewers redeem a reward, discover an item in chat and on your stream, and build a persistent inventory. Create the collections, rarities, variants, and look of the game from a Windows desktop app.

**[Download for Windows](https://github.com/shortcircuit819-arch/CircuitOS/releases/latest)** · **[itch.io](https://shortcircuit819.itch.io/circuitos)** · **[Setup guide](docs/installation-and-updates.md)**

Current application version: **1.2.1** · Windows x64 · Free under the [MIT License](LICENSE)

## How it works

```mermaid
flowchart LR
    A[Viewer redeems channel points] --> B[CircuitOS rolls an item]
    B --> C[Item saved to viewer inventory]
    C --> D[Reveal in Twitch chat and OBS]
    D --> E[Viewer checks collection progress]
```

Circuit Components, an electronics-themed collection, is included to get you started. Replace it with a theme that fits your channel.

## See it in action

![Sample CircuitOS reveal](docs/media/overlay-preview.png)

[Watch the short demo and browse screenshots](docs/demo-kit.md) · [Try three free collection packs](examples/collections/README.md)

## Make it your game

- **Build a catalog:** collections, weighted rarity tiers, shiny or foil variants, seasonal items, and featured collection boosts.
- **Give viewers progress:** inventories, collection completion, leaderboards, and chat commands for missing items and duplicates.
- **Celebrate milestones:** [achievements and badges](docs/achievements.md), custom goals, optional Scrap rewards, and chat/OBS celebrations. Existing viewers are included automatically.
- **Put duplicates to use:** a configurable salvage economy and an Economy Assistant for explained rate and payout suggestions, with optional automatic balancing.
- **Match your stream:** editable terminology, messages, colors, themes, and an OBS reveal overlay.
- **Run multiple games:** independent profiles with their own inventories and settings; share games as `.circuitmodule` bundles or collections as `.circuitcollection` packs.
- **Manage and recover:** import catalogs from CSV, simulate pulls, inspect viewer inventories, and use validation, backups, and recovery tools.

## Start streaming

1. Download **`CircuitOS-win-Setup.exe`** from the [latest release](https://github.com/shortcircuit819-arch/CircuitOS/releases/latest) and install it.
2. Pick a ready-made game or type your own list of items.
3. Sign in with Twitch and turn on rewards. Native integration handles redemptions and chat; no scripts or developer account are needed.
4. Add the overlay to OBS and send a test reveal; setup shows the path to paste. See the [OBS guide](docs/obs-lower-quarter.md).

You need **Windows x64** and a Twitch channel with **channel-point rewards available** for live redemptions. OBS displays the optional stream overlay. The .NET runtime is bundled; the app uses Microsoft Edge WebView2. CircuitOS is an independent project, not an official Twitch or OBS product.

Current installers are **unsigned**. Windows may show an unknown-publisher warning. The [installation guide](docs/installation-and-updates.md) explains verification and setup; release notes include SHA-256 checksums.

## Updates and your data

Installed copies check for updates from **Settings → About**. The normal installed data folder is separate from application files; use **Open data folder** to find the location your copy uses. Keep backups before updating or moving an installation.

Local storage is the default. Optional cloud storage requires your own Appwrite configuration; hosted cloud service is not included. See the [installation and recovery guide](docs/installation-and-updates.md).

## Help and feedback

- [Report a bug](https://github.com/shortcircuit819-arch/CircuitOS/issues/new?template=bug_report.yml) or [suggest a feature](https://github.com/shortcircuit819-arch/CircuitOS/issues/new?template=feature_request.yml).
- [Installation and updates](docs/installation-and-updates.md) · [OBS setup](docs/obs-lower-quarter.md) · [Configuration editor](docs/configuration-editor.md)
- [Collection imports](docs/collection-importer.md) · [Collection packs](docs/collection-packs.md) · [Salvage](docs/salvage.md) · [Gifting](docs/gifting.md) · [Achievements](docs/achievements.md)
- [Latest patch notes](docs/patch-notes/v1.2.1.md) · [Release history](docs/release-history.md)

Include your app version, install type, reproduction steps, and a redacted diagnostics report if useful. Do not post tokens, cloud credentials, or private viewer data.

## What's next

Version 1.1.0 adds achievements and badges, including awards for existing viewers. Version 1.2.0 adds the [Economy Assistant](docs/economy-assistant.md), [gifting](docs/gifting.md) and a [Scrap history](docs/salvage.md) for each viewer. The 1.2.1 update adds a guided setup, a simpler Home and menu, and live checks for Twitch and OBS. Trading and purchase safeguards build toward the proposed 2.0 Shop and Currency Workshop. See the [roadmap](docs/roadmap.md) for the planned sequence; future features have no promised release dates.

CircuitOS remains local-first, with optional bring-your-own Appwrite storage. Hosted cloud, online viewer profiles, and an online module marketplace are parked. A Twitch extension remains a stretch goal.

## Privacy

CircuitOS has no telemetry and does not send application data to the developer. Twitch connections operate after login; OAuth tokens are stored encrypted locally. Optional Appwrite storage sends data to the backend you configure. Update checks contact GitHub Releases. Catalogs, inventories, and settings otherwise remain on your machine by default.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for source layout, checks, and contribution guidance, and [versioning](docs/versioning.md) for release policy. Development uses AI coding assistance.
