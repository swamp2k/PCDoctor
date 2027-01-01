# NOW

**Doing:** "Show me" screen-watching troubleshooting mode wired to `paseo-llm-proxy` (PR #29, branch `feat/show-me-screen-watch`).

**State:** (2027-01-01)
- Verified live proxy health at `http://192.168.50.50:8787/health`: `ok: true`, `defaultModel: "antigravity"`, `providers: ["antigravity"]`, `capabilities: { vision: true }`.
- Added optional proxy settings (`ProxyBaseUrl`, `ProxyModel` defaulting to `antigravity`) and separate secret storage for the proxy key (`PCDoctor:ProxyApiKey` on Windows Credential Manager, `~/.local/share/PCDoctor/proxy-api-key` mode `600` on Linux, `PCDOCTOR_PROXY_API_KEY` fallback). Neither key is stored in `settings.json`, code, logs, or history.
- Added `ProxyChatModel` (Anthropic-compatible `POST {proxy}/v1/messages`, `Authorization: Bearer` + `x-api-key` + `anthropic-version: 2023-06-01`, 150 s timeout, no adaptive-thinking/output-config fields, base64 redaction, `X-Paseo-Vision` logging, multi-turn `tool_use` loop) and `FallbackChatModel` (falls back to direct Anthropic Haiku on network error, timeout, 429, 502, or 503 when an Anthropic key exists; surfaces 400/401/403 directly without masking).
- Recorded API route (`proxy`, `anthropic-fallback`, `anthropic`) in `ApiExchange` / `SessionStore` (auto-migrating `api_calls` with a nullable `route` column) and displayed it in `HistoryPage`.
- Capped key frames at 4 (`WatchFrameSelector.MaxKeyFrames = 4`) and added `EnforceSizeLimits` (6 MB single / 12 MB total) with notes instead of failing requests.
- Fixed the Codex P2 finding in `LinuxScreenCapture`: `grim` now captures JPEG directly from stdout (never touches disk), and `scrot` uses a private `$XDG_RUNTIME_DIR/pcdoctor-capture` folder (mode `0700`, file `0600`) with guaranteed cleanup — never shared `/tmp` (disabled if `XDG_RUNTIME_DIR` is absent).
- Updated `SettingsWindow` (all 5 languages) with separate proxy and Anthropic sections + test-connection buttons, and updated `ShowMePage` privacy copy honestly (up to 4 screenshots sent to home proxy → Antigravity/Gemini cloud, or Anthropic on direct/fallback).
- Added unit tests in `tests/PCDoctor.Tests/ProxyChatModelTests.cs` and extended `tests/PCDoctor.Tests/ScreenWatchTests.cs` + `LanguageTests.cs`.
- `dotnet` SDK is not installed in this container; relying on GitHub Actions CI (`.github/workflows/build.yml`) to verify Windows & Linux builds, tests, and `xvfb-run` startup.

**Next step:** Check CI results on PR #29, then have Martin download the Windows CI artifact and trial "Show me" with Roblox/Minecraft on a real family PC before deciding on merge.

**Blocked by:** Waiting for Martin's real-Windows trial (and optional dedicated `APP_API_KEYS=pcdoctor:<secret>` setup in Unraid) before merging PR #29.

**Updated:** 2027-01-01
