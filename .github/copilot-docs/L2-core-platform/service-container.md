<!-- L2 CORE PLATFORM. Agentic doc: TL;DR at top, Why→What→How, code pointers not code, ~100 lines. -->
# Service Container (DI) (L2)

**TL;DR:** Git Extensions uses a lightweight DI container (`System.ComponentModel.Design.ServiceContainer`)
wired up at startup in `Program.cs`. Each layer contributes a `ServiceContainerRegistry.RegisterServices`
that registers its services; code resolves them with `GetRequiredService<T>()`. `GitUICommands` acts
as the primary service hub passed to forms.

**Related:** [architecture-overview](../L1-conceptual/architecture-overview.md) · [git-command-execution](git-command-execution.md) · [L0 primer](../L0-foundations/gitextensions-primer.md)

## Why

The app is layered and needs testable seams: forms shouldn't `new` up executors, parsers, or
managers directly. A container lets each layer register its implementations once and lets
consumers ask for interfaces, so tests can substitute fakes and layers stay decoupled.

## What

Startup composition in [Program.cs](../../../src/app/GitExtensions/Program.cs):

```
ServiceContainer container = new();
ServiceContainerRegistry.RegisterServices(container);   // called per layer
```

Each layer owns a `ServiceContainerRegistry`:

| Registry | File | Registers |
| --- | --- | --- |
| Utils | [GitExtUtils/ServiceContainerRegistry.cs](../../../src/app/GitExtUtils/ServiceContainerRegistry.cs) | Core services (e.g. `ISubscribableTraceListener`). |
| Commands | [GitCommands/ServiceContainerRegistry.cs](../../../src/app/GitCommands/ServiceContainerRegistry.cs) | Git services: `IGitExecutorProvider`, submodule status, etc. |
| UI | [GitUI/ServiceContainerRegistry.cs](../../../src/app/GitUI/ServiceContainerRegistry.cs) | UI services: `IScriptsManager`, `IHotkeySettingsManager`, repository-history UI, … |

- **Resolution** — `serviceContainer.GetRequiredService<T>()` (throws if missing). Forms get the
  container via `GitModuleForm`/`GitUICommands`.
- **`GitUICommands`** implements the service-provider role for the UI and carries the current
  `IGitModule`. [GitUICommands.cs](../../../src/app/GitUI/GitUICommands.cs).

## How (add a service)

1. Define the interface in the layer that owns the contract (often `Extensibility`).
2. Register application-wide implementations in that layer's `RegisterServices`. Register services
   that follow a repository in [GitCommands.RegisterModuleServices](../../../src/app/GitCommands/ServiceContainerRegistry.cs)
   or [GitUI.CreateModuleServices](../../../src/app/GitUI/ServiceContainerRegistry.cs), **not** at startup.
3. Give consumers typed constructor parameters. If a form receives a container, resolve its
   dependencies **in the constructor** and keep the typed instances. Event handlers, getters and
   background operations use those instances, not `GetRequiredService` or `GetService`.

### When a constructor cannot bind a dependency

- The WinForms designer creates some controls before attaching them to a form. Prefer passing typed
  dependencies from the parent's constructor, as in the [hotkey settings page](../../../src/app/GitUI/CommandsDialogs/SettingsDialog/Pages/HotkeysSettingsPage.cs).
  Otherwise bind once when the owner is assigned, **before** raising callbacks. See
  [GitModuleControl.UICommandsSource](../../../src/app/GitUI/GitModuleControl.cs). An optional
  capability may be absent in a standalone control; report it if an action actually requires it.
- Startup, container registration and forwarding implement DI rather than consuming it. Static script
  entry points that receive a host only for that invocation are a narrow exception
  ([ScriptRunner](../../../src/app/GitUI/ScriptsEngine/ScriptsManager.ScriptRunner.cs),
  [ScriptOptionsParser](../../../src/app/GitUI/ScriptsEngine/ScriptOptionsParser.cs)). Do not move
  a lookup into a static helper, property or lazy delegate to bypass the constructor rule.

### Services that need the current repository

On navigation, [FormBrowse](../../../src/app/GitUI/CommandsDialogs/FormBrowse.cs) replaces its
commands object. Registering a module at startup, or resolving a transient around the old commands,
cannot update a service the window already holds.

- **In repository forms and controls, use `ServiceProvider` at construction and `UICommands` for Git actions.**
  This applies to view-owned services (commit data) and shared services (scripts, history, shells).
  Pass helpers the dependency they need rather than the container.
- A service that needs only the repository can take [ICurrentGitModuleProvider](../../../src/app/GitExtensions.Extensibility/Git/ICurrentGitModuleProvider.cs)
  directly. For example, [FullPathResolver](../../../src/app/GitCommands/FullPathResolver.cs) calls `Get()` only for a relative path.
  The view's provider follows its current commands even if the resolver was constructed before the control was attached.
- A long-lived service such as [CommitDataManager](../../../src/app/GitCommands/CommitDataManager.cs)
  keeps the **live provider**, not the module or the initial commands. Constructing a service does not
  have to read a repository; calling the provider's `Get()` starts a repository-dependent operation.
- Resolve the module once per repository operation, **before** queuing background work. Keep it through
  completion, including output decoding. The next operation gets the new module. The dashboard is not a
  fallback to the last repository or the process working directory.
- For a multi-step operation, [PinnedGitModuleProvider.Capture](../../../src/app/GitCommands/PinnedGitModuleProvider.cs)
  pins the owner's repository at the start. Give that provider to helpers that must not follow navigation,
  such as a path resolver for a save dialog. Commands created for a submodule do not change the parent's services.
- Prefer a provider over a raw `IGitModule` in a public consumer API. An operation can pass its
  selected module to private helpers. [FileStatusDiffCalculator](../../../src/app/GitUI/UserControls/FileStatusDiffCalculator.cs)
  accepts the provider by constructor; queued diff and grep work uses a single pin taken before the first await.
  A [parser of Git output](../../../src/app/GitCommands/Git/GetAllChangedFilesOutputParser.cs) needs no module at all.
- A repository-aware service must also use repository-aware cache keys: data cached for a SHA in one
  repo is not evidence that the SHA exists in another. See [RevisionReader](../../../src/app/GitCommands/RevisionReader.cs).

## Hard rules

- Register services in the **owning layer's** `ServiceContainerRegistry`, not ad hoc.
- Prefer container-resolved interfaces over `new`-ing concrete services in forms.
- Use `GetRequiredService<T>()` for mandatory services so missing registrations fail fast.
- NEVER register a window's current module or provider in the application-wide container.

**Next:** [shell-integration](shell-integration.md) or back to the [L2 index](docs-index.md).
