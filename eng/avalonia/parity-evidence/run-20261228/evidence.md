# Run 20261228 evidence

The baseline was `71ead7a87`. The main view audit covers `125babb536c203c447b819afe414c074375e7e92`, tree `da451a4eefc165bf9df6c05f720afd97bc34371f`. Batch `20261216-185205-batch` measured the views on both systems.

Complete rows increased from **296 of 679** to **582 of 682**. The three added rows cover AvaloniaOsShell, AvaloniaClipboard and NativePicker. 100 rows still have at least one open axis.

| Axis | Verified before | N/A before | Open before | Verified after | N/A after | Open after |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Structural | 679 | 0 | 0 | 679 | 3 | 0 |
| Functional | 667 | 2 | 10 | 670 | 2 | 10 |
| Visual | 276 | 369 | 34 | 304 | 372 | 6 |
| Theming and color | 186 | 336 | 157 | 259 | 352 | 71 |
| Behavioral and state | 266 | 228 | 185 | 446 | 236 | 0 |
| Platform | 531 | 0 | 148 | 665 | 0 | 17 |

A complete row has six verified or individually inapplicable axes. The totals use the [starting ledger counts](before.json) and [updated counts](after.json).

## Evidence

- [Popup reproduction](popup-proof.json) records the unmodified application and fixed build. The [startup hook](PopupProbe.cs.txt) ran in menu mode on a private Linux display.
- [Platform witnesses](platform-proof.json) identify 955 sites across 265 mappings. Each witness indexes a passing case in the tests array. Body restrictions apply only inside OS guards. An empty requirement has a review reason. The [open sites](platform-open.csv) list missing systems.
- [Confined probe](portal/present/report.json), [portal methods](portal/present/portal-methods.txt) and [external observations](portal/requests.json) cover the [installed package](portal/manifest.json). Only the temporary parent directory is normalized.
- [View measurements](view-proof.json) record all 208 state checks and 624 theme checks per system. The component entries relate measured views to their consumers, including static findings. [Nonvisual decisions](theme-not-applicable.json) carry per-source reasons and hashes.
- [Native reviews](paired-review.json) cover 101 views. 58 have fresh pairs from this run and 43 retain earlier pairs. The [task dialog reviews](task-dialog-review.json) record additional color findings. Each pair affects only its own axes. The [base fixture](representative.json), [submodules](submodules.json), [conflict](conflict.json) and [image branch](image-branch.json) identify repository inputs.
- Raw captures, execution logs, TRX files, coverage traces and gate receipts remain in local parity evidence. This snapshot predates the full Exit. The local run report records its result.

[The HOME correction](home-review.json) supersedes the initial HOME pairs. It restores Enter and retains the color finding. The first Exit on `5b50b19842` failed the HOME route on both systems and timed out on background fetch on Windows. The [new review](home-review.json) and serial Windows gate preserve the same test assertions and ledger counts.

## Remaining work

| Blocker | Axis | Rows |
| --- | --- | ---: |
| Color differences in native pairs | Theming and color | 45 |
| Untraced colors or brushes | Theming and color | 19 |
| Missing execution evidence by system | Platform | 17 |
| Live service or owner environment, left open as requested | Functional | 10 |
| No measured view or consumer | Theming and color | 6 |
| Layout differences in native pairs | Visual | 4 |
| Additional states of FormStatus and RepoObjectsTree | Visual | 2 |
| Missing native pair for custom drawing | Theming and color | 1 |

Counts overlap across axes. See [one line per mapping](queue-index.csv) and [one line per open axis](remaining.csv).
