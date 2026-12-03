# Public readiness

CLAUDE.md RULE 1 applies here: this repo may go public, and flipping it public exposes the whole history. This file
records what has been checked and what is still open.

**Status, 2026-12-03:** the owner published a public copy as a single new commit, with no license (all rights
reserved) and without the broker's name. The working repo, with its full history, stays private.

## Scan of 2026-09-28 (cloud)

**Scope:** every commit on every branch: `main`, `pc/phase-1`, `claude/vigilant-cerf-iz28gq` and
`claude/planner-kickoff-fjr51a` (137 commits, about 1.85 MB of diffs).

| Check | Tool | Result |
|---|---|---|
| Secrets (keys, tokens, passwords, private keys) | gitleaks 8.24.2, default rules | 1 finding, a **false positive**: the test access key `0123456789abcdef…` in `core/tests/Http/LoopbackHttpServerTests.cs`. It is allowlisted in `.gitleaks.toml`, and a rescan found no leaks. |
| Passwords in content | grep `password *[=:]` | 2 lines, both the redaction test (`password: "x"` becomes `"[REDACTED]"`). |
| Email addresses in files | grep | none |
| Windows user paths (`C:\Users\<name>`) | grep | none |
| NinjaTrader files (`Config.xml`, `UI.xml`, workspaces, templates) | file names in history | none |
| Binaries, DLLs, images, archives, certificates | file names in history | none |
| Account-number or prop-firm patterns | grep (common firm names; long digit runs) | none. The long digit runs were colour codes, test values, a float and a commit hash. |

**To decide before going public** (none of these is a secret):
- **Commit metadata:**
  - Two personal email addresses appear as commit authors; every commit carries them.
  - They can only be removed by rewriting history, which the owner would have to approve.
  - For the future, GitHub's "Keep my email address private" setting and a noreply address avoid this.
- **The broker's name** appears in 6 lines (DESIGN.md Q1–Q2, a session log). It's not a secret; the owner decides
  whether to keep it.
- **A license** (DESIGN.md Q6) must be chosen before any public release.
- **A privacy note for users:** `docs/PRIVACY.md`.
- **Two real indicator values in history** (found 2026-09-30): commit 015d1b0 wrote tonight's band values into
  `design/ideas/line-cross.md` as an example; the next commit replaced them with placeholders, but the old version stays in
  history. Market values, not account data. Removing them needs a history rewrite (the owner's call) before any push of
  that commit or before going public; nothing was pushed when this was found.

## Every push from now on

The CI job **Secret scan** (`.github/workflows/ci.yml`) runs the same gitleaks version, with its checksum pinned,
over the whole history of every branch. A new finding turns CI red. A test value that trips it goes into
`.gitleaks.toml` only when it is obviously fake.
