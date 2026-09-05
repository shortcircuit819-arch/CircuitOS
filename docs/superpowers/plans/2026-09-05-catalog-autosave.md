# Catalog autosave and undo

Approved 2026-09-05 after the frontend review. Remove the four global Import, Export,
Refresh and Save controls. Replace catalog saving with automatic saves and easy undo.

## Behavior

- Applies to shared catalog/featured-boost edits in Overview, Collections, Events, Boost and Rate Lab.
- Valid edits save after about700ms of inactivity. Partial or invalid edits remain visible and unsaved.
- Only one request runs at a time. Newer edits wait for the current acknowledgement and retain their values, focus and caret.
- A compact, clearly labeled catalog status shows waiting/saving/saved/invalid/error and offers Retry when useful.
- Keep up to10 acknowledged changes per profile in session memory. Undo restores the preceding catalog+boost snapshot through the existing profile/revision-checked endpoint. Do not alter inventories, badges or earned currency.
- Undo is available for this app session; unrelated external or assistant catalog changes invalidate it. Pop history only after a successful undo.
- Failure or conflict preserves edits and halts blind automatic retries. Offer contextual reload of saved catalog, with confirmation before discarding catalog drafts and without discarding other editors.
- Profile switching flushes valid pending catalog changes, or waits/stops with an explanation. No timer from a previous profile may save into another profile.
- Other pages retain their own explicit save actions. Specialized module/pack/item import and sharing remain available in their relevant screens.

## Verification

Test debounce, rapid/in-flight edits, invalid drafts, server/network failure, stale revisions,
undo success/failure, assistant history invalidation, profile switching and unchanged noncatalog
editor drafts. Browser-check the actual typing/focus behavior, status and undo with fake data.
Review the UI diff independently and run admin/runtime regression checks. No publication.
