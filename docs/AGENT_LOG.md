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

## 2026-12-17 — "Show me" screen-watching mode
- **Agent used:** Gemini 4 Neon (Medium) (with Joe, John, and Greg personas)
- **Summary of changes:**
  - Created visual mocks for the 3-stage "Show me" flow on the Design Canvas (`design/show-me-flow/`).
  - Added `src/PCDoctor.Core/ScreenWatch.cs` (`ScreenFrame`, `IScreenCapture`, `WatchSession`, `WatchFrameSelector`, `WatchPromptBuilder`).
  - Added `WindowsScreenCapture` (`src/PCDoctor.Platform.Windows/WindowsScreenCapture.cs`, adding `System.Drawing.Common` `10.0.13`) and `LinuxScreenCapture` (`src/PCDoctor.Platform.Linux/LinuxScreenCapture.cs`).
  - Extended `IChatModel`, `AnthropicChatModel`, `AgentLoop`, and `SystemPrompt` with vision (`ImageBlockParam`) support and automatic base64 image redaction in `SafeSerialize` so `SessionStore` / `LastRequestJson` stay small.
  - Added `WatchBarWindow` (topmost floating pill) and `ShowMePage` (entry screen, analyzing state, Case Card with Instant Replay filmstrip and collapsed flight-recorder drawer), wired as the default landing page in `MainWindow`, localized in all 5 languages.
  - Folded **Log Review** (drag-and-drop / Attach log file button + chip in Chat) and **Record performance** (inline Record/Stop button + chip in Chat) into `MainWindow` Chat, removing their separate sidebar tabs and unused `LogReviewPage` while keeping **Diagnostics** and **Live View**.
  - Added unit tests in `tests/PCDoctor.Tests/ScreenWatchTests.cs` and verified AXAML XML + localization rules via Python script.
- **Gotchas / Decisions:**
  - Manual start only (not always-on dashcam) with a 5-minute auto-stop cap and in-memory-only 60s ring buffer (30 frames max) for privacy and low RAM use.
  - Exclusive fullscreen DirectX games may capture as black under GDI `BitBlt` (borderless windowed works); Linux/Wayland degrades gracefully to metrics-only if `grim`/`scrot` is unavailable.
  - `dotnet` SDK is not installed in this container; CI on the PR verifies compilation, tests, and `xvfb-run` startup.
- **Next steps:** Check CI results on the PR, fix any build/test issues if flagged, and have the owner try the Windows CI artifact.
