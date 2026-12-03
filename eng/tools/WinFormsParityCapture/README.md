# WinForms parity capture

`WinFormsParityCapture` is the Windows-only reference half of the Avalonia parity toolchain.
It loads the real `GitUI` forms, captures their resolved control trees and pixels, and records
the state, theme, DPI, DPI acquisition mode, and image API used for every artifact.

The public command does not load `AppSettings`. It copies the built runtime to a disposable
directory and starts a worker there in portable mode. Consequently, `GitExtensions.settings`,
the custom capture theme, and other file-based worker state stay under that disposable directory.
Portable mode does not redirect HKCU. Launch native workers through
`WindowsRegistryIsolationScope` as well, retaining its owner-key proof.

The custom theme is staged as local/preinstalled for that isolated process, so it is never
resolved from or written to the user themes directory. For full-window captures, build the
shared representative repository at a fresh location outside the working tree. Use its
`repository` child for both capture workers and retain the builder's `repository.json` with the
evidence. The default variant keeps ordinary Browse history readable at 1400×900. Use
`wide-graph` for graph-limit captures.

Focused repository-host captures can use a single commit. They use `HEAD` on both sides of
the deterministic comparison when it has no parent.

```powershell
python eng/avalonia/build-representative-repository.py C:\path\to\capture-fixture

dotnet run --project eng/tools/WinFormsParityCapture -c Release -- capture `
  --plan eng/tools/WinFormsParityCapture/capture-plan.json `
  --repository C:\path\to\capture-fixture\repository `
  --output eng/avalonia/parity-evidence/P0.1/winforms

dotnet run --project eng/tools/WinFormsParityCapture -c Release -- validate `
  --manifest eng/avalonia/parity-evidence/P0.1/winforms/manifest.json `
  --round-trip `
  --require-resolved-argb
```

For paired header-date comparisons, a plan may opt into an explicit UTC formatter input:

```json
"fixtureNowUtc": "2026-10-23T12:00:00Z"
```

Both capture consumers use that same input with the existing commit-header date formatter.
It is not an operating-system clock change or a replacement of captured text. Omit it (or
use `null`) to retain live formatting. Use the canonical `Z` suffix; offset or unspecified
values are rejected, including `+00:00`. The manifest
echoes `fixtureNowUtc`, separately from `createdAtUtc`, which remains the real acquisition
time. Use the same recorded repository snapshot, culture, time zone and fixture clock on
both sides. This input controls the header formatter only, not unrelated controls' clocks
or Date-column sizing, and does not claim complete visual parity.

At 100%, a genuine 96-DPI monitor is mandatory. At 125%, 150%, and 200%, the tool prefers an
exact native monitor and otherwise drives the complete Per-Monitor-v2 transition that Windows
sends to the real WinForms window: `WM_DPICHANGED_BEFOREPARENT` traverses the child HWND tree
bottom-up, the top-level window receives `WM_DPICHANGED`, then
`WM_DPICHANGED_AFTERPARENT` traverses the child tree top-down. Because the fallback cannot
change the physical monitor context inherited by HWNDs that WinForms creates or recreates during
that transition, it gives those late child subtrees the same before/after callbacks and checks
again after applying the requested capture state. The fallback refuses to emit a capture if any
managed child window still does not report the requested DPI. It never
stretches a bitmap and never calls `Control.Scale`. Every successful tree names either
`nativeMonitor` or `dpiChangeMessage`; unsupported states are manifest-only entries with a
reason and `captureMethod` set to `unsupported`. A pre-change per-control font baseline lets
the reader normalize only runtime fonts actually scaled by WinForms' DPI handler; explicit
fonts that remain unchanged keep their authored size. This matches the existing pixel-to-DIP
normalization for control geometry. For the message fallback, the suggested window rectangle
scales the measured client area with WinForms' integer DPI rounding and retains the actual
non-client inset. Sending the DPI-change message does not move native chrome onto a differently
scaled monitor, so scaling that unchanged inset would overstate the product client. The retained full
window image and `dpiChangeMessage` provenance keep this fallback distinguishable from native
monitor evidence. Isolation cleanup retries transient executable locks from a just-exited worker
or antivirus scanner, and a cleanup error never hides the original capture failure.

The shared `eng/tools/ParityCaptureSchema` project targets plain `net10.0` and has no UI or
Windows dependency. P0.2 will deliberately reference that one schema project from the
Avalonia test build graph so both capture implementations serialize the same contract. The
Windows-only capture tool itself remains outside both solutions.

`menuOpen` retains its programmatic opening route. `menuOpenHoveredOwner` first delivers
pointer hover to the actual owner and then runs its normal opening handler. This distinction
matters for ToolStripEx, which freezes the previously painted toolbar during a dropdown.
Use distinct state identifiers for these routes; hovering then opening is not evidence of
a physical click or a keyboard opening. A hover target within a closed popup first opens its
real owning menus, without substituting the row or seeding its collection. Failed state
application restores acquired popup, cursor and size state before reporting unsupported.

Menu and combo-box captures render the primary window and each owned popup separately with
`PrintWindow(PW_RENDERFULLCONTENT)`, then compose the unscaled images at their native screen
offsets. The unused canvas is transparent; it never contains unrelated desktop windows.
Native browser surfaces that require a screen grab are checked for occlusion before and after
copying only the owned rectangles. An unrelated window covering any requested surface makes
that state explicitly unsupported rather than silently contaminating the reference image.

For the Avalonia headless plan runner, set `GITEXT_CAPTURE_PARITY_OUTPUT` to a fresh
evidence directory. It creates an `avalonia` child and refuses to replace that child
if it already exists. Without the override, the existing `eng/avalonia/parity-shots`
disposable staging behavior remains. Keep the same plan and repository fixture for
both workers.
