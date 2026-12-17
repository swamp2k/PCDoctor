# NOW

**Doing:** "Show me" screen-watching troubleshooting mode (branch `feat/show-me-screen-watch`).

**State:** (2026-12-17)
- Built the manual **"Show me"** flow: kids click **"Watch my screen"**, PC Doctor hides behind a slim top-center floating pill (`WatchBarWindow`) with **"It happened"** and **"Stop"**, records 1 Hz performance metrics + a 60-second in-memory screenshot ring buffer (max 5 minutes, nothing written to disk), picks 3–5 key frames around the marked moment or worst spike, sends them with the flight recorder to Claude, and shows a kid-friendly **Case Card** (`ShowMePage`) with an Instant Replay filmstrip and a collapsed technical drawer.
- Added vision (`ImageBlockParam` + base64 redaction in `ApiExchange`/`LastRequestJson`) to `IChatModel` / `AnthropicChatModel` / `AgentLoop`.
- Added `WindowsScreenCapture` (`System.Drawing.Common` GDI capture + foreground window title) and `LinuxScreenCapture` (graceful fallback via `grim`/`scrot` or metrics-only).
- Added unit tests in `tests/PCDoctor.Tests/ScreenWatchTests.cs` and localized all new UI strings in all 5 languages.
- Wrapped **Log Review** (drag-and-drop or attach a log file directly onto Chat) and **Record performance** (inline Record/Stop toggle in Chat that attaches the saved recording as a chip) into **Chat**, removing their standalone sidebar tabs while keeping **Diagnostics** and **Live View**.
- `dotnet` SDK is not installed in this container; relying on GitHub Actions CI (`.github/workflows/build.yml`) to verify Windows & Linux builds, tests, and `xvfb-run` startup.

**Next step:** Verify CI passes on the PR, then test the Windows build from CI on a real PC (try "Watch my screen" with Roblox/Minecraft) and merge if happy.

**Blocked by:** Nothing.

**Updated:** 2026-12-17
