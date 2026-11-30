# Instructions for AI coding agents (PC Doctor)

`AGENTS.md` is the single source of truth for AI agent instructions in this repository. `CLAUDE.md` only points here (`@AGENTS.md`).

## Every session

- At the start of every session, read `NOW.md` (current focus and state) and `docs/AGENT_LOG.md` (recent agent handoffs/decisions).
- Before ending every session, update `NOW.md` (fields: `Doing`, `State`, `Next step`, `Blocked by`, `Updated` as `YYYY-MM-DD`) and append a concise entry to `docs/AGENT_LOG.md`. Base entries on what you verified and mark anything uncertain.

## The owner

- The owner is not a programmer. Explain results in plain, simple language and keep code and architecture simple.

## How changes are made

- Never push straight to `main`. Work on a branch and open a pull request.
- Every push and pull request runs `.github/workflows/build.yml` (tests and self-contained single-file builds on `windows-latest` and `ubuntu-latest`, plus a Linux `xvfb-run` startup check).
- Every merge to `main` publishes a new GitHub Release automatically (`v1.0.<commit count>` with `PCDoctor.exe` and `PCDoctor-linux-x64`), and `Updater` offers it through the app's "Update now" button. PC Doctor is not rolled out to the family's PCs by that: only PCWatch is.

## Code facts worth knowing

- **Stack & layout:** .NET 10 (`net10.0` in `Directory.Build.props`) and Avalonia UI (`12.1.4` in `src/PCDoctor.App/PCDoctor.App.csproj`). Solution file is `PCDoctor.sln`; the project layout (`src/PCDoctor.Core`, `src/PCDoctor.Agent`, `src/PCDoctor.Diagnostics`, `src/PCDoctor.Platform.Windows`, `src/PCDoctor.Platform.Linux`, `src/PCDoctor.Storage`, `src/PCDoctor.App`, `tests/PCDoctor.Tests`) is described in `README.md` under "For developers".
- **Build and test:** Run `dotnet test` (or `dotnet test PCDoctor.sln --configuration Release`; requires the .NET 10 SDK). OS-specific tests (`WindowsFact` / `LinuxFact` in `tests/PCDoctor.Tests/Fakes.cs`) are skipped on other systems, and the live API test is skipped unless `PCDOCTOR_LIVE_TEST_KEY` is set. Release single-file publish commands are defined in `.github/workflows/build.yml`.
- **Tool security boundary:** Every model tool call goes through `ToolInvoker` (`src/PCDoctor.Agent/ToolInvoker.cs`), the single place where `PermissionMode` (`ReadOnly`, `Assisted`, `Yolo`) is checked. Nothing else may start a process for the model.
- **API key storage:** Never store the Anthropic API key in code or settings files. It is kept in Windows Credential Manager (`CredentialManagerStore`, target `PCDoctor:AnthropicApiKey`) on Windows or `~/.local/share/PCDoctor/api-key` (`FileSecretStore`, mode `600`) on Linux.
- **Localization:** The app is translated into Danish (default), English, Swedish, Norwegian, and German (`AnswerLanguage` and `L.T(da, en, sv, no, de)` in `src/PCDoctor.Core/`, `{app:Tr ...}` in AXAML). New user-facing text needs all five languages (`LanguageTests.No_fixed_text_left_in_the_windows` enforces this for AXAML).
