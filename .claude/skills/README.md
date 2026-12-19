# Claude Code skills for SpeedMeter

Claude Code loads these automatically in every session on this repository.

Five skills copied from [obra/superpowers](https://github.com/obra/superpowers)
v7.1.0 (commit 522986d), MIT license (`LICENSE-superpowers`), unchanged:

| Skill | Used for |
|---|---|
| `systematic-debugging` | Finding the root cause of a bug before fixing it |
| `verification-before-completion` | Running real checks before calling anything done |
| `requesting-code-review` | A structured review before each release |
| `receiving-code-review` | Checking review suggestions before applying them |
| `writing-plans` | A written plan before larger features |

Left out on purpose: the always-on `using-superpowers` hook, test-driven
development, brainstorming, subagent-driven development, git worktrees and
the rest. Some of the copied skills mention those by name; without them
Claude just skips that step.

To update, copy the same folders from a newer superpowers release.
