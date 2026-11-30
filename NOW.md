# NOW

**Doing:** Unified AI agent docs on branch `chore/unify-agent-docs` (not pushed or merged yet).

**State:** (verified 2026-11-30)
- Always-live Live View (PR #25, `v1.0.53`) and CSV Export (PR #26, `v1.0.54`) are merged on `main` (`a50b39d`). Note: CSV export was not yet confirmed seen on screen on Windows in the 2026-11-15 entry.
- `AGENTS.md` is now the single source of truth after fact-checking against `.github/workflows/build.yml`, `Directory.Build.props`, `PCDoctor.sln`, `README.md`, `src/`, and `tests/`.
- `CLAUDE.md` now points to `@AGENTS.md` only, and `docs/AGENT_LOG.md` was created.
- `dotnet` SDK is not installed in this Linux container, so `dotnet test` was NOT run in this session (only documentation files changed).

**Next step:** Owner or supervisor reviews `chore/unify-agent-docs`, pushes/opens a PR to `main`, and lets CI (`.github/workflows/build.yml`) verify the build.

**Blocked by:** Nothing.

**Updated:** 2026-11-30
