# Staggered 1.1 and 1.2 releases

The owner has paused publication while testing the achievements release.

| Line | Branch | Purpose |
| --- | --- | --- |
| 1.1 | `release/1.1` | Achievements candidate; testing and fixes only |
| 1.2 | `feature/1.2-analytics` | Analytics development, based on the 1.1 candidate |

Use separate checkouts, data directories, and ports for each line. The original checkout
and its running dev build stay on 1.1. The analytics worktree is `.worktrees/analytics-1.2`.
Never run the two builds against the same viewer data. Keep built release artifacts outside
the rolling build output folder so packaging a later version cannot overwrite a candidate.

Fixes found during 1.1 testing land on `release/1.1` and are carried forward to the analytics
branch. Analytics features do not go back into the 1.1 release branch.

Publish 1.1 only after the owner approves the tested candidate. Then stabilize and separately
approve 1.2. There is no scheduled or automatic publication. Version 1.2 must support data
upgraded by 1.1; do not use a newer build's test data to assess older-version compatibility.
