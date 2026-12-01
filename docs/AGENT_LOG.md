# Agent Log

## 2026-11-30
- **Agent:** Gemini 4 Hydrogen (High) (Paseo worker on `chore/unify-agent-docs`)
- **Project state at handoff:** `main` is at `a50b39d` (`v1.0.54`, PR #26 CSV export merged; PR #25 always-live Live View merged). PC Doctor is a .NET 10 (`net10.0`) + Avalonia UI (`12.1.4`) desktop app targeting Windows (`win-x64`) and Linux/Steam Deck (`linux-x64`) with 8 projects in `PCDoctor.sln`.
- **Summary of changes:**
  - Fact-checked `AGENTS.md` and `CLAUDE.md` against `.github/workflows/build.yml`, `Directory.Build.props`, `PCDoctor.sln`, `README.md`, `src/`, and `tests/`.
  - Consolidated all valid guidance into `AGENTS.md` as the single source of truth (adding verified details such as `PCDoctor.sln`, `net10.0`, Avalonia `12.1.4`, `WindowsFact`/`LinuxFact`, `PCDOCTOR_LIVE_TEST_KEY`, and exact file/class paths).
  - Replaced `CLAUDE.md` with `@AGENTS.md` pointer only.
  - Created `docs/AGENT_LOG.md` and updated `NOW.md`.
- **Gotchas / Decisions:**
  - Dropped the old "AGENTS.md and CLAUDE.md must always have identical contents" sync rule in favor of `@AGENTS.md`.
  - Dropped the "Leave nested instruction files unchanged" rule because no nested `AGENTS.md`/`CLAUDE.md` files exist in subfolders.
  - Kept the `NOW.md` session workflow alongside `docs/AGENT_LOG.md` because `NOW.md` is actively used by the owner and Repo Board.
  - `dotnet` SDK is not installed in this Linux container, so `dotnet test` could not be run locally; CI (`.github/workflows/build.yml`) remains the verification environment for builds/tests.
  - `NOW.md` on `main` (`a50b39d`) still referenced PR #26 as an open draft PR despite `a50b39d` merging PR #26 (`v1.0.54`).
- **Next steps:**
  - Review and open/merge a PR from `chore/unify-agent-docs` to `main` (do not push straight to `main`).

## 2026-11-30 — Supervisor review corrections
- **Agent used:** Claude Opus 5.5 (Supervisor)
- **Summary of changes:**
  - Reverted `NOW.md` to the `main` version so the project bookmark is preserved (supersedes the `NOW.md` update noted above).
- **Gotchas/Decisions:** Applied after owner review; documentation only.
- **Next steps:** Review and merge `chore/unify-agent-docs`.
