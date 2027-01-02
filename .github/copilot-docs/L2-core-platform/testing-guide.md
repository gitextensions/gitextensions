<!-- L2 CORE PLATFORM. Agentic doc: TL;DR at top, Why→What→How, code pointers not code, ~100 lines. -->
# Testing Guide (L2)

**TL;DR:** Tests use **NUnit** with **NSubstitute** (mocking) and **AwesomeAssertions**
(assertions). Unit tests live under `tests/app/UnitTests/` (mirroring the source projects); UI
integration tests under `tests/app/IntegrationTests/`. Test names use a **snake_case suffix**
while keeping the method-under-test name intact. `dotnet test` uses Microsoft.Testing.Platform (MTP).

**Related:** [build-and-installer](build-and-installer.md) · [ci-workflows](ci-workflows.md) · [git-command-execution](git-command-execution.md) · [L0 primer](../L0-foundations/gitextensions-primer.md)

## Why

A git GUI has lots of parsing, argument-building, and stateful UI. Fast, isolated tests (with the
`git` process and services substituted) catch regressions cheaply, and the shared conventions keep
the large suite consistent and readable.

## What

- **Unit tests** — [tests/app/UnitTests/](../../../tests/app/UnitTests/): `GitCommands.Tests`,
  `GitUI.Tests`, `ResourceManager.Tests`, `BugReporter.Tests`, etc.
- **Integration tests** — [tests/app/IntegrationTests/](../../../tests/app/IntegrationTests/)
  (`UI.IntegrationTests`): drive real forms/controls (`RevisionGridControl`, script engine, …).
- **Shared helpers** — [tests/CommonTestUtils/](../../../tests/CommonTestUtils/).
- **Test config** — [eng/Tests.targets](../../../eng/Tests.targets) / `eng/Tests.props` wire in
  NUnit, AwesomeAssertions, NSubstitute, and `Verify.NUnit` (snapshot testing).

## How (conventions)

- **Framework:** NUnit. **Mocks:** `NSubstitute`. **Assertions:** `AwesomeAssertions` (never `ClassicAssert`).
- **Naming:** keep the method name, add a snake_case suffix — e.g. a test for `MyMethod` →
  `MyMethod_should_return_expected`. Don't repeat the name in a comment.
- **No `Arrange`/`Act`/`Assert` comments.**
- **Isolation:** substitute `IExecutable`/`IProcess` (see [git-command-execution](git-command-execution.md))
  so tests don't spawn real `git`; substitute services registered in the
  [service container](service-container.md).
- **`TestAccessor`:** Prefer testing through the production API. For direct access to a private
  member, reuse (or add) the owning type's nested `internal TestAccessor` and forward only the
  required operation. Use `instance.GetTestAccessor()` for instance members. For static members,
  call `Type.TestAccessor.Member` without constructing an instance, as in
  [FormFixHome](../../../src/app/GitUI/CommandsDialogs/SettingsDialog/Pages/FormFixHome.cs) and
  [its tests](../../../tests/app/UnitTests/GitUI.Tests/CommandsDialogs/SettingsDialog/Pages/FormFixHome.cs).
  Do not add XML docs to `TestAccessor` types or members.
- **Snapshots:** use `Verify.NUnit` (`.verified.*` files) for large/structured output.

```
dotnet test        # runs the suite (default VS Code "test" task)
dotnet test --project tests\app\IntegrationTests\BugReporter.IntegrationTests --filter "FullyQualifiedName~BugReportFormTests"
```

For a TRX report, add `--report-trx --results-directory <directory>`. CI runs one test module at a
time with `--max-parallel-test-modules 1`. Before discovery, each host selects its own settings
directory, registry key, and temporary directory (`TEMP`/`TMP`), so separate runs can overlap
without sharing files or a profile.
See [running integration tests in worktrees](../../../CONTRIBUTING.md#running-integration-tests-in-worktrees).

## Hard rules

- **NEVER** declare a production member `internal` or otherwise widen its visibility solely for tests.
  Before widening visibility, identify the non-test caller that needs it; otherwise keep it `private`.
- Use NUnit + `NSubstitute` + `AwesomeAssertions`. **NEVER** `ClassicAssert`, **never** Moq.
- Test names: snake_case suffix, method-under-test name unchanged; no redundant name comment.
- No `Arrange`/`Act`/`Assert` comments.
- Fix flaky tests at the root cause — don't dismiss them as pre-existing.
- New git operations SHOULD have unit tests asserting the built arguments.

**Next:** back to the [L2 index](docs-index.md) or explore an [L3 flow](../L3-flows/docs-index.md).
