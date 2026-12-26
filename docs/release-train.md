# 1.1, 1.2 and 1.3 releases

Version 1.1.0 (achievements) was published on September 20, 2026. Version 1.2.0
(Economy Assistant, gifting and Scrap history) was published on December 26, 2026, followed the same day by
version 1.3.0 (guided setup, live checks and a simpler menu). Merging
source does not publish it: a release needs separate approval and the checklist in [versioning](versioning.md).

- `release/1.1` takes maintenance fixes only. Carry them forward to 1.2; do not backport
  Economy Assistant features.
- Use separate checkouts, data directories, and ports when running both versions. Never run
  two builds against the same viewer data.
- Each version must support data upgraded from the one before. Do not open newer data in an older build.
- Keep built release artifacts outside the rolling build output folder so packaging a later
  version cannot overwrite them.
