<!-- L2 CORE PLATFORM. Agentic doc: TL;DR at top, Why→What→How, code pointers not code, ~100 lines. -->
# Settings System (L2)

**TL;DR:** Settings are either global app settings (`AppSettings`), layered app settings
(`DistributedSettings`, local/distributed/global XML), or actual Git config (`IGitModule`).
The repository-controlled distributed file is untrusted input. Choose the world before adding
settings; don't use distributed values to control executable launches or credential destinations.

**Related:** [git-module](git-module.md) · [L0 primer](../L0-foundations/gitextensions-primer.md) · master [docs-index](../docs-index.md)

**Key files:**
[AppSettings.cs](../../../src/app/GitCommands/Settings/AppSettings.cs) · [DetailedSettings.cs](../../../src/app/GitCommands/Settings/DetailedSettings.cs) ·
[DistributedSettings.cs](../../../src/app/GitCommands/Settings/DistributedSettings.cs) · [SettingsPath.cs](../../../src/app/GitCommands/Settings/SettingsPath.cs) ·
[SettingControlBindingsProvider.cs](../../../src/app/GitUI/SettingControlBindings/SettingControlBindingsProvider.cs) ·
[DistributedSettingsPage.cs](../../../src/app/GitUI/CommandsDialogs/SettingsDialog/DistributedSettingsPage.cs)

## Why

Global prefs, per-repo overrides, and git config have different storage and precedence rules.
Anyone providing the checkout can supply distributed settings, so they must not control executable
launches or where credentials are sent.

## What

### 1. Global app settings — `AppSettings`

- One XML file: **`GitExtensions.settings`** (path from `AppSettings.SettingsFilePath`).
  `ApplicationDataPath` / `IsPortable()` decide its location.
- Strongly-typed `ISetting<T>` properties on `AppSettings` (partial class, one file per `SettingsPath`).
  Keys organised via `AppSettingsPath` / `SettingsPath` (prefixes: `Appearance.`, `Confirmations.`,
  `Detailed.`, …). Created with `new(path, nameof(Key), defaultValue)`.
- Backing store: `GitExtSettingsCache` / `FileSettingsCache`; root is a single-node `DistributedSettings` at `SettingLevel.Global`.
- Read / write: `AppSettings.Foo` or `AppSettings.Foo.Value` / `AppSettings.Foo.Value = x`.
- `AppSettings.Saved` fires on persist; `AppSettings.SaveSettings()` flushes the file.
- **No per-repo override** — every user shares one global value.

### 2. Layered app settings — `StringSetting` / `BoolSetting` / `NumberSetting<T>`

Same XML key-value format as §1, spread across up to three files for per-repository overrides and
settings committed alongside source code.

**Precedence (highest → lowest):**

| Level | File | `SettingLevel` |
|---|---|---|
| Local | `<repo>/.git/GitExtensions.settings` | `Local` |
| Distributed | `<repo>/GitExtensions.settings` | `Distributed` |
| Global | user `GitExtensions.settings` | `Global` |

`DistributedSettings.CreateEffective(module)` builds the chain; `GetValue` returns the first
non-null value from highest to lowest priority; `SetValue` routes writes to the correct file.

**Type model:** `StringSetting`, `BoolSetting`, `NumberSetting<T>` in
[GitExtensions.Extensibility/Settings/](../../../src/app/GitExtensions.Extensibility/Settings/).
Each holds a **full key-path string** and a default value, built with `SettingsPath.PathFor(nameof(Key))`.

**Defining settings** — see [DetailedSettings.cs](../../../src/app/GitCommands/Settings/DetailedSettings.cs)
for the canonical pattern: a `SettingsPath` constant plus static `StringSetting` / `BoolSetting` /
`NumberSetting<T>` properties.

**Reading at runtime (non-UI):** `setting.ValueOrDefault(module.GetEffectiveSettings())`

**Settings-dialog binding** — pages extending `DistributedSettingsPage` get Local / Distributed /
Global / Effective tabs. Bind controls with `SettingControlBindingsProvider`; the binding handles
load/save and multiline newline normalisation. See [DetailedSettingsPage.cs](../../../src/app/GitUI/CommandsDialogs/SettingsDialog/Pages/DetailedSettingsPage.cs).

### 3. Git config settings

- `GitConfigSettings` / `EffectiveGitConfigSettings` read real `git config` keys.
- `IGitModule.GetEffectiveSetting("core.editor")` — layered read; use this at call sites.
- `CommonLogic` builds `GitConfigSettingsSet`; shown on the Git tab in FormSettings.
- Used for git behaviour (encoding, editor, merge tool, remote URLs…), **not** for app preferences.

Decision guide:
- **§1** — UI preference with no repo context (window layout, theme, update-check interval).
- **§2** — non-sensitive collaborative preferences that are safe to check into the repo.
- **§3** — mirrors an actual `git config` key (editor, merge tool, remote URL).

## Hard rules

- ALWAYS decide the world first; NEVER mix the three access patterns.
- NEVER let distributed settings choose executable paths or arguments, credentials, proxy settings,
  or credential-receiving server addresses. Keep plugin values user-only with
  [`IUserProvidedPluginSettings`](../../../src/app/GitExtensions.Extensibility/Plugins/IUserProvidedPluginSettings.cs); require explicit
  approval before connecting to a repository-named build server
  ([`BuildServerWatcher`](../../../src/app/GitUI/BuildServerIntegration/BuildServerWatcher.cs)).
- NEVER hand-craft key path strings — ALWAYS use `SettingsPath.PathFor(nameof(Key))`.
- §2 settings pages MUST extend `DistributedSettingsPage` and bind controls via
  `SettingControlBindingsProvider`. NEVER assign `control.Text` directly.
- For git config always use `GetEffectiveSetting`; NEVER read a single config level directly.
- New §1 members need a snapshot-test entry in
  `AppSettingsTests.ISetting_properties_should_have_stable_storage_keys.verified.txt`.

**Next:** [plugin-system](plugin-system.md) — plugins get their own settings via `IGitPluginSettingsContainer`.
