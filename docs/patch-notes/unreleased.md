# After 1.2.0

Development notes; not published.

- The Overview answers "am I ready to go live?" with live checks for Twitch, the reward and the overlay in OBS. Each problem has one button that fixes it or shows where.
- The Twitch page shows the real connection. A saved login no longer counts as connected.
- **Send test reveal** shows a sample on stream without spending points or changing a viewer, and reports whether OBS showed it.
- Reveals from several viewers at once are shown one after another instead of replacing each other.
- If CircuitOS starts before the internet is available, it keeps trying to set up the reward instead of leaving redemptions off.
- Only one copy can use a data folder at a time. Opening CircuitOS again brings the running window forward.
- A log file and **Copy help report** make problems easier to look into. Neither includes viewer names, logins or keys.
- A small "Update ready" button appears when a new version is available.
- After switching games, the Overlay Editor shows and saves the selected game's overlay without a restart.
