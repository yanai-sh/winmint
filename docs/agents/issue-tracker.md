# WinMint issue workflow

Use GitHub Issues for scoped work. Prefer one issue per session. Apply `ready-for-agent` when starting implementation. Open PRs when the maintainer asks.

| Role | Tracker label |
| --- | --- |
| Needs triage | `needs-triage` |
| Needs more information | `needs-info` |
| Ready for an agent | `ready-for-agent` |
| Requires a human | `ready-for-human` |
| Declined | `wontfix` |

In skills, “publish to the issue tracker” means create an issue. “Fetch the relevant ticket” includes its comments.

## Wayfinder

A map is an issue labeled `wayfinder:map`. Link children as sub-issues with a `wayfinder:research`, `wayfinder:prototype`, `wayfinder:grilling`, or `wayfinder:task` label. Use a task-list link and `Part of #<map>` when sub-issues are unavailable. Record blockers as native dependencies or `Blocked by: #<n>`. Claim the first open child in map order with no open blocker and no assignee. Record its outcome and link it back to the map.
