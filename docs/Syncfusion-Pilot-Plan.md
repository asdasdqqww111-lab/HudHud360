# Syncfusion SfDataGrid Pilot — Exact Implementation Plan (Phase 2, approval-gated)

Status: **Implemented** after the user granted full authorization (2026-12-26).
`Syncfusion.SfGrid.WPF` added (version pin `36.1.28` from the skills release line —
subject to first-restore verification, §4.1), license registration reads
`SYNCFUSION_LICENSE_KEY` from the environment in `App.OnStartup`, and the isolated
pilot window (`Runtime/SfDataGridPilotWindow.cs`) is reachable from the Manager card
menu (admin only). **Rollout completed:** `RecordGrid`'s inner grid is now `SfDataGrid`
behind its unchanged public surface (server-side search/sort/paging preserved;
`SortColumnsChanging` cancel-and-requery), so every runtime listing screen uses it;
the pilot window is now a thin host over `RecordGrid` for visual checks. This document
remains the design/verification record.

Governing rules: [`AGENTS.md`](../AGENTS.md) §3–§5 (HudHud precedence over upstream
skill assumptions) and [`Syncfusion-WpfUiBuilder-Integration.md`](Syncfusion-WpfUiBuilder-Integration.md).

## 1. Verified workflow evidence (2026-12-26, fresh reads — not the earlier report)

- Primary skill read end-to-end: `.agents/skills/syncfusion-wpf-ui-builder/SKILL.md`
  (466 lines) plus its stage references 1–7, 5A, theming, themes and `Build.md`
  (`stage-5-code-generation.md` and `wpf-dotnet-standards.md` were structure-scanned;
  `stage-control-skill-extraction.md` is a non-identical legacy variant of 5A).
- Stage 5A read order honoured: component `SKILL.md` → `references/getting-started.md`
  → remaining references. `.agents/skills` is confirmed by Stage 5A itself as a valid
  `<skills-root>`.
- DataGrid skill read: `SKILL.md`, `references/getting-started.md`, `references/columns.md`
  in full; the other 14 reference files header-mapped and cross-grepped.
- Input skills read (`SKILL.md` + `getting-started.md` each): text-input-layout,
  autocomplete, combobox, numericupdown, datepicker, maskedtextbox, currency-textbox.

### BM25 control search — operational

`scripts/controls_search.cjs` is dependency-free Node (builtins only) and was executed
safely against a throwaway mapping in `/tmp` (repo untouched, verified by `git status`).
Requirements: Node 14+ (sandbox v22.22.3 ✓); argument = absolute path to a
`control-mapping.json` (relative paths resolve against the *script* directory — a quirk
to remember); it reads `controls.csv` next to itself and rewrites the input JSON in place
(threshold: score > 10 → `✓ VERIFIED`, else `NATIVE_XAML` fallback).

Pilot-shaped test (8 elements → 7 verified, 1 correct `NO_MATCH` fallback):

| type_hint gist | BM25 result | Verdict vs component skill |
|---|---|---|
| `sfdatagrid table sortable filterable` | `SfDataGrid` / `syncfusion-wpf-datagrid` (10.58) | ✓ correct |
| `autocomplete textbox suggest search` | `SfAutoComplete` / `syncfusion-wpf-autocomplete` (15.76) | ⚠️ skill name ✓, but control documented in skill is **SfTextBoxExt** |
| `textbox floating label hint validation` | `SfTextInputLayout` (31.81) | ✓ correct |
| `combobox dropdown selection` | `SfMultiColumnDropdown` (17.56) | BM25 semantics (multi-column beats ComboBoxAdv) — hints must be precise |
| `numeric updown spin value` | `SfNumericUpDown` (15.75) | ⚠️ skill name ✓, but control documented in skill is **UpDown** |
| `datepicker calendar date selection` | `SfDatePicker` (30.27) | ✓ correct |
| `button primary action submit cta` | `ButtonAdv` (26.61) | ✓ correct |
| nonsense hint | `NATIVE_XAML`, score 0 | ✓ correct fallback |

Rule recorded: **BM25 output is a starting map, never authority.** Where CSV names and
component skills disagree (`SfAutoComplete`, `SfNumericUpDown`), Stage 5A makes the
component skill govern. Also: `controls.csv` references 4 skills that are not vendored
locally (`barcode`, `docx-editor`, `pdf-viewer`, `spreadsheet-editor`) — a BM25 hit on
those would HALT at Stage 5A (skill folder missing), by design.

### Exact control facts extracted from the component skills

| Control | XAML namespace (skill) | C# namespace | NuGet package (skill) | Key documented APIs |
|---|---|---|---|---|
| `SfDataGrid` | `http://schemas.syncfusion.com/wpf` | `Syncfusion.UI.Xaml.Grid`, `Syncfusion.Data` | **`Syncfusion.SfGrid.WPF`** (assemblies `Syncfusion.SfGrid.WPF`, `Syncfusion.Data.WPF`, `Syncfusion.Shared.WPF`) | `ItemsSource`, `AutoGenerateColumns(bool)`, `AutoGenerateColumnsMode` (Reset/RetainOld/ResetAll/None), `AllowSorting/AllowFiltering/AllowGrouping/AllowEditing`, `SelectionMode/SelectionUnit/SelectedItem`, `AllowResizingColumns`, `FrozenColumnCount`; columns `GridTextColumn` (`MappingName`, `HeaderText`, `CharacterCasing`), `GridNumericColumn` (`NumberDecimalDigits`), `GridDateTimeColumn` (`Pattern`), `GridCheckBoxColumn`, `GridComboBoxColumn`, `GridTemplateColumn`, `GridCurrencyColumn`; event `AutoGeneratingColumn` |
| `SfTextInputLayout` | `clr-namespace:Syncfusion.UI.Xaml.TextInputLayout;assembly=Syncfusion.SfTextInputLayout.WPF` | `Syncfusion.UI.Xaml.TextInputLayout` | `Syncfusion.SfTextInputLayout.WPF` | `Hint`, `HintVisibility`, `HintFloatMode`, `ContainerType`, `HelperText`, `ErrorText`, `HasError`, `InputView` |
| `SfTextBoxExt` (Autocomplete) | `http://schemas.syncfusion.com/wpf` or `clr-namespace:Syncfusion.Windows.Controls.Input;assembly=Syncfusion.SfInput.WPF` | `Syncfusion.Windows.Controls.Input` | `Syncfusion.SfInput.WPF` | `AutoCompleteSource`, `SearchItemPath`, `AutoCompleteMode` (Suggest/Append/SuggestAppend/None), `SelectedItemChanged` |
| `ComboBoxAdv` | `http://schemas.syncfusion.com/wpf` | `Syncfusion.Windows.Tools.Controls` | `Syncfusion.Shared.WPF` | `ItemsSource`, `DisplayMemberPath`, `IsEditable`, `AllowMultiSelect` |
| `UpDown` (+ `CurrencyTextBox`) | `http://schemas.syncfusion.com/wpf` | `Syncfusion.Windows.Shared` | `Syncfusion.Shared.WPF` | `Value`, `Step`, `MinValue`, `MaxValue`, `ValueChanged` |
| `SfDatePicker` | `http://schemas.syncfusion.com/wpf` | `Syncfusion.Windows.Controls.Input` | `Syncfusion.SfInput.WPF` | `Value (DateTime?)`, `FormatString`, `AllowNull`, `Watermark`, `ValueChanged` |
| `SfMaskedEdit` | `http://schemas.syncfusion.com/wpf` | `Syncfusion.Windows.Controls.Input` | `Syncfusion.SfInput.WPF` | `Mask`, `MaskType` (Simple/RegEx), `Value`, `HasError`, `ValueChanged` |

⚠️ **Upstream inconsistency to respect:** the primary skill's Stage 2/3/6 examples name
the DataGrid package `Syncfusion.SfDataGrid.WPF`; the DataGrid component skill
(`SKILL.md` + `getting-started.md`, 7 consistent mentions) names **`Syncfusion.SfGrid.WPF`**.
Stage 5A priority (component skill governs) ⇒ pilot uses `Syncfusion.SfGrid.WPF`.
(`AGENTS.md` §3 already states this correctly.)

Licensing (per `syncfusion-wpf-licensing` skill + DataGrid getting-started): NuGet usage
requires a registered license key — version/platform-specific, **registration is offline**
(no runtime internet), missing key ⇒ license validation popup/watermark. Api:
`Syncfusion.Licensing.SyncfusionLicenseProvider.RegisterLicense(key)` before any control
is created (HudHud insertion point: `App.OnStartup`, after `AppHost.Build()`).

## 2. HudHud architecture facts the pilot must fit (verified in code)

- App: `net10.0-windows`, `UseWPF`, CommunityToolkit.Mvvm + MS DI/Logging. **Zero
  Syncfusion references today** (grep over all `.csproj`).
- Windows are overwhelmingly code-built under an `HhWindow` base (RTL default
  `FlowDirection.RightToLeft`, `Hh.Bg/Hh.Text/Hh.Font` via `SetResourceReference`,
  owner-inherited `UiLanguage`) — e.g. `Manager/AppearanceWindow.cs`, `Runtime/*`.
  Only `App.xaml`, `ManagerWindow.xaml`, `AiAssistantWindow.xaml`, `Themes/Platform.xaml` exist as XAML.
- Theming: `ThemeService.ApplyPlatform(dark, highContrast)` / `ApplyAppearance(AppearancePrefs)`
  publish contrast-checked `Hh.*` brushes into `Application.Resources` and override
  `SystemColors.*` keys so third-party controls follow. Persisted keys `"theme"` /
  `"highContrast"`; saved appearance (`AppearanceStore`) wins over the legacy setting.
  **Theme switching never touches saved appearance prefs** (separate layers — keep it so).
- Current grid: `Runtime/RecordGrid.cs` wraps a native `DataGrid`, code-built columns
  from `TableDef` (respecting `FieldAccess`), server-side search/sort/paging through
  `_s.Sys.Records.List(user, RecordQuery)` returning `Dictionary<string,object?>` rows
  with display keys (`<Name>§`), errors surfaced via `Ui.Run(..., "تحميل البيانات")`.
  Consumed by `ScreenView.Data`, lookup `Dialogs`, and master-detail in `RecordFormWindow`.
- Sessions/navigation: `SystemSessions.Acquire(systemId)` → `SystemSession`;
  `RuntimeWindow(SystemSession)` is the host pattern. Admin shell = `ManagerWindow`
  (code-built `MenuItem` + `Command` entries).
- DPI: `app.manifest` is PerMonitorV2. Tests: `HudHud360.Tests` (no App reference);
  `HudHud360.WindowsSmoke` references App and runs on Windows CI.

## 3. Pilot design (isolated, additive, reversible)

**Screen:** new isolated development screen (not a redesign of any studio/runtime screen):
`src/HudHud360.App/Runtime/SfDataGridPilotWindow.cs` — `public sealed class SfDataGridPilotWindow : HhWindow`,
constructed with `(SystemSession session, TableDef table)` mirroring `RuntimeWindow`/`RecordGrid`
construction. **Entry point:** one platform-admin-only menu item in
`ManagerWindow.xaml.cs` (same `MenuItem`+`Command` pattern) that acquires a session for a
chosen system and opens the pilot for its first table — labelled as a developer pilot.
Nothing else changes; `RecordGrid` and all studios stay untouched.

**Component:** `SfDataGrid` created in code (App convention), `AutoGenerateColumns="False"`,
columns built from `TableDef.OrderedFields` exactly like `RecordGrid.BuildColumns`
(skip `HiddenInLists`, RichText/Signature/Secret; respect `FieldAccess != Hidden`):
`GridTextColumn` for text, `GridNumericColumn` (`NumberDecimalDigits` by field type),
`GridDateTimeColumn` (`Pattern="ShortDate"`), `GridCheckBoxColumn` for bool.
`MappingName` = field name, `HeaderText` = Arabic `DisplayName`, first column (Id) frozen
(`FrozenColumnCount="1"`, parity with RecordGrid). Read-only pilot slice:
`AllowEditing="False"`, sorting/filtering enabled on the loaded page only.

**Data (real, no mock):** same boundary as production —
`session.Sys.Records.List(user, new RecordQuery { Table, Limit = 200, Sort = Id desc })`
inside `Ui.Run(...)` (Arabic error dialog on failure; empty-state text «لا توجد سجلات لعرضها»).
Rows are projected to a `DataTable` (documented SfDataGrid source; avoids dictionary-binding
uncertainty) with one column per displayed field using the same display values RecordGrid
computes (`FieldValues.Display(...)`). ItemsSource bound through a minimal pilot
ViewModel (`ObservableObject`, `[ObservableProperty] DataTable? Rows`,
`[RelayCommand] Load`) to prove HudHud MVVM wiring — not code-behind data plumbing.

**RTL:** inherited from `HhWindow` (`FlowDirection.RightToLeft` default; English LTR via
owner inheritance). Pilot must be smoke-checked in Arabic RTL and English LTR; numeric/date
columns keep `FlowDirection.LeftToRight` content alignment like RecordGrid does.

**Theme:** deliberately **no global `SfSkinManager` theme** (it would fight HudHud's
per-system palettes and the contrast-correction pipeline). Instead style the grid with
documented SfDataGrid style hooks (`HeaderStyle`, `CellStyle`, `AlternatingRowStyle`
per `references/styling.md`) whose brushes are `DynamicResource`s to the existing `Hh.*`
tokens, so dark/light/high-contrast and saved appearance customization keep working
unchanged. (Deviation from upstream Stage 4/6 core-package list is intentional, per
`AGENTS.md` §4.7; option B — `Syncfusion.SfSkinManager.WPF` + one
`Syncfusion.Themes.Windows11*.WPF` package with `SfSkinManager.SetTheme` per window —
is rejected for the pilot because it forks the visual system.)

**Keyboard/a11y:** grid `AutomationProperties.Name` in Arabic; SfDataGrid built-in
keyboard navigation; no destructive key actions in read-only pilot. **DPI:** DIP column
widths only; PerMonitorV2 already platform-wide.

**Out of pilot scope (documented):** server-side paging parity with RecordGrid,
in-grid editing/CRUD, export, master-detail — later phases if the pilot proves out.

## 4. Blocking dependency + approval checklist

Implementation is blocked until **all** of the following are explicitly approved:

1. **NuGet package:** `Syncfusion.SfGrid.WPF` added to `src/HudHud360.App/HudHud360.App.csproj`.
   - Why: provides `SfDataGrid` (+ transitive `Syncfusion.Data.WPF`, `Syncfusion.Shared.WPF`).
   - Exact version: skill files state **no** NuGet version ⇒ resolve latest stable at install
     time (`dotnet package search Syncfusion.SfGrid.WPF --exact`), then pin that one version
     uniformly (Stage 6 uniformity rule; never invent a number). Verify the package ships
     `net8.0-windows`/`net10.0-windows` assets compatible with `net10.0-windows` at restore.
   - Offline impact: one-time restore needs network (CI/dev machines); runtime is fully
     offline (local-first preserved). Installer size grows by the Syncfusion assemblies.
2. **License:** choose Community License (free for qualifying organizations/individuals)
   or a commercial Essential Studio license; provision the key via environment variable
   `SYNCFUSION_LICENSE_KEY` (never hardcoded; Stage 7 security rule) and register it in
   `App.OnStartup` via `SyncfusionLicenseProvider.RegisterLicense(...)`. CI needs the same
   secret or WindowsSmoke runs will show the watermark/license popup.
3. **Admin menu entry** in `ManagerWindow` (developer pilot surface in production binary,
   admin-only, removable in one commit).

Without (1)+(2) the pilot cannot compile or run without a watermark — hence no code yet.

## 5. Verification protocol once approved (no XamlReader.Parse shortcuts)

1. Stage 5A artifact first: write `skill-extraction.json` (pilot-local, not committed as
   production input) sourced only from the DataGrid files listed in §1; `validation_status: PASS`.
2. `dotnet build` (real compiler) — via GitHub Actions Windows verification; XAML/code
   errors surface as MC3000/MC3072 or CS errors, not parse simulations.
3. Existing suite stays green (1048 tests at v1.2.9 baseline) + WindowsSmoke still passes.
4. Runtime smoke on Windows: open pilot as admin, pick a system table with real records;
   verify Arabic RTL rendering, dark→light→high-contrast switching preserving saved
   appearance prefs, 150% DPI scaling, keyboard-only navigation, empty-table message,
   and a failure path (e.g., table without View permission) showing the Arabic error.
5. Rollback if rejected: delete `SfDataGridPilotWindow.cs`, the Manager menu item, and the
   package reference — fully additive change, no HudHud behavior altered.

## 6. What changed

- Phase 2 verification (docs only): this plan + the DataGrid reference-count
  correction (17 files, not 16) in `AGENTS.md` and the integration guide.
- Implementation (after full authorization): `Syncfusion.SfGrid.WPF` package
  (central version in `Directory.Packages.props`), env-var license registration in
  `App.xaml.cs`, `Runtime/SfDataGridPilotWindow.cs` (isolated, read-only), and an
  admin-only Manager menu entry (`ManagerViewModel.OpenSfPilot`). No other studio,
  screen, or production data path was modified.
- Rollout (`7cf4efc`): `RecordGrid` inner grid replaced with `SfDataGrid` behind its
  unchanged public surface; pilot window became a thin host over `RecordGrid`.
- Engineering expansion (this change): multi-column server sort, extended selection,
  column drag/resize + per-user persisted layout, column chooser, context menu,
  Ctrl+C TSV copy, keyboard shortcuts, negative-number conditional formatting,
  page-labelled summary row; WindowsSmoke `SfDataGridSmoke` coverage.

## 7. Engineering expansion (2026-12-26)

All APIs below are from the vendored `syncfusion-wpf-datagrid` skill references and
compile-verified against `Syncfusion.SfGrid.WPF 36.1.28` (no invented members;
`DateTimePattern`/`FrozenRowCount`/conditional-format classes are absent from the
skill docs for this package and were not used).

**Implemented in `RecordGrid` (production, all listing screens):**

- **Multi-column server sorting** — `SortColumnsChanging` delta merged
  (`MergeServerSort`: removed → dropped, added → replaced-in-place or appended),
  cancelled in-memory sort, re-query via `Records.List`, descriptors mirrored for
  header indicators + `ShowSortNumbers`. Ctrl+click adds levels; plain click replaces.
- **Advanced filtering (server-side)** — existing `FilterDialog` → `ConditionNode` →
  `Records.List` with Filter-right/hidden-field checks unchanged; toolbar tooltip now
  says so. SfDataGrid's built-in filter row stays **off**: it would filter only the
  loaded page and silently disagree with the pager total.
- **Grouping/aggregates** — table summary row (per numeric field sum + record count)
  over the loaded page, titled «مجموع الصفحة الحالية» so page-locality is explicit.
  Interactive grouping stays **off** for the same page-locality reason; revisit only
  with a server-side group query in `RecordService`.
- **Column chooser / reorder / resize** — `AllowDraggingColumns` (ID column pinned,
  frozen-boundary crossings cancelled), `AllowResizingColumns`, custom chooser dialog
  toggling `IsHidden` (skill-documented instead of remove/add).
- **Column state persistence** — order/widths/hidden/row-height saved per user via
  `UserService` preferences (`recordgrid.columns:<tableId>`) on resize-end, drag-drop,
  density toggle, chooser apply and unload; reapplied defensively against the current
  permission-filtered column set. Stored in the system DB user-prefs table, so theme
  switches (which only rewrite `Hh.*` resources) can never erase it — smoke-verified.
- **Frozen columns** — ID column frozen (`FrozenColumnCount = 1`). Frozen rows: not
  documented in the skill for this package; not invented.
- **Context menu** — permission-gated Open/Delete/Archive/Bulk-edit/Filter/Copy/
  Choose-columns/Reload mirroring the toolbar, RTL-aware.
- **Copy** — Ctrl+C (and menu) writes selected rows as TSV over visible columns in
  display order (tab/newline sanitised). Paste/editing intentionally unavailable
  (`AllowEditing = false`): mutation stays in `RecordFormWindow`/bulk edit.
- **Keyboard** — Enter open, Delete (permission-gated), Ctrl+C copy, Ctrl+F focus
  search, F5 reload; `SelectionMode = Extended` makes bulk select real.
- **Conditional formatting** — column-level `CellStyleSelector` on numeric columns:
  negative values use the theme-aware `Hh.Danger` brush via `DynamicResourceExtension`.
- **Virtualization/paging** — SfDataGrid virtualizes by default; server paging
  (5–1000/page from screen props) bounds rows in memory; projection is typed
  (`DataTable`) and linear in page × visible columns.
- **Row details/master-detail** — deferred: nested detail grids would issue a query
  per visible row (N+1) and duplicate `RecordFormWindow` child grids.
- **Custom cell templates** — typed columns (numeric/date/checkbox/text) already
  render per `FieldType`; image/file cells show attachment display names as before.

**Tests:** `tests/HudHud360.WindowsSmoke/SfDataGridSmoke.cs` — real persisted table +
records, host window, capability flags, projection/selection, sort-merge unit checks,
negative predicate, TSV formatter, copy no-throw, persistence round-trip across theme
switch + reopen, RTL→LTR render. Permission enforcement for listing remains covered
by the engine test suite (`Records.List` checks); the smoke runs as the setup admin.
Build-success is never claimed as visual-interaction proof — manual Windows visual
check (RTL/themes/150% DPI) remains a user-session item.

**Rollout inventory (remaining native grids, by benefit):** next candidate is the
read-only query-results grid (`Office/OfficeViews.cs` `QueryGrid`, also used by
`Studio/QueryResultsPane.cs`) — tabular, read-only, benefits alike. Then `TasksView`
and `Pages.cs` listings. `SpreadsheetWindow` (deeply customised dual-grid editing)
and small static admin tables (`SecurityCenterWindow`, `AppearanceWindow` preview)
stay native — no measured benefit. `RecordPicker` and all `RecordGrid` hosts already
run on SfDataGrid. Rollback for `RecordGrid` remains the single previous commit
(`03971a3`); public surface never changed.

## 8. Production audit + QueryGrid expansion (2026-12-26)

**RecordGrid audit** (code re-read, not the §7 report): multi-sort, server
filter/search/sort/paging interplay, column-prefs save/restore under schema change,
permission filtering for columns and bulk actions, TSV safety, page-local summaries,
event lifetime, theme/language switching, and paging bounds were verified against the
source. Fixes applied: sort toggling now preserves column priority in
`MergeServerSort`; TSV text cells get a spreadsheet formula-injection guard (leading
`= + - @` → apostrophe prefix; numeric cells untouched); the search debounce timer is
stopped on unload; context-menu direction refreshes on open. Confirmed sound (no
change): ISO-text date storage makes server lexicographic sort chronological; prefs
apply ignores removed/renamed fields and appends new ones; chooser/context-menu/bulk
paths stay permission-gated; summaries aggregate only the loaded page and say so.
Relation fields sort server-side by stored key — parity with the previous native
grid, unchanged. Rows in memory stay bounded by server paging (≤1000/page) plus
virtualization; no engine was modified.

**Shared layer (`Runtime/SfGridLayout.cs`):** `GridColumnState`, `SfGridLayout`
(capture/apply), `SfGridLayoutStore` (UserService prefs), `SfGridColumns` (chooser),
`SfGridCopy` (TSV + clipboard), `SfNegativeNumberSelector`/`SfGridValues`.
`RecordGrid` now delegates to it with its public/internal surface unchanged.

**QueryGrid → SfDataGrid:** read-only consumers (runtime `QueriesView`, runtime
screen query grids) now use an SfDataGrid-backed `QueryGrid.Create/Fill`: typed
projection inferred from engine values (integral→long, real→double, DateTime, bool,
else text with the distinct `∅` null display), in-memory sorting over the loaded
result (1000-row designed limit by default; `Truncated` already surfaced by hosts),
drag/resize/chooser, Ctrl+C/menu copy, per-surface layout persistence, frozen
row-number column. Runtime screens keep copy disabled (previous
`ClipboardCopyMode.None` parity) and paging is untouched — each page Fill resets sort
descriptors so server page order is never silently re-sorted page-locally.
`QueryResultsPane` deliberately stays on the native editable DataGrid (its buffered
edit mode is built on DataGrid editing); the legacy native `Fill` overload remains
for it until that edit mode is redesigned. No editing/deleting was added to query
results.

**Tests:** `SfDataGridSmoke` extended — sort-priority preservation, TSV guard,
real engine query (`Queries.Run`) through the new QueryGrid including typed
projection, frozen row numbers, negative-formatting hookup, layout persistence
across refill + fresh instance, and empty-result projection.

## 9. Platform-wide rollout + production readiness (v1.3.0)

Every tabular listing surface now runs on SfDataGrid through the shared layer
(`SfGridLayout`/`SfGrids`/`SfGridAttach`/`SfGridTheme` in `Runtime/SfGridLayout.cs`):
`RecordGrid`, read-only `QueryGrid`, `TasksView` + record tasks, report preview
(explicit typed columns built from the preview schema; sorting stays off to preserve
designed order), audit log, record-form audit tab, attachments, office-files catalog,
platform security center tables, system-users page, workflow-run history, and the
report-design library (converted from a GridView ListView in the completion pass).
Per-surface layout persistence (order/widths/hidden) follows the same
`UserService` preference store with surface keys (`tasks.columns`, `audit.columns`,
`officefiles.columns`, …); platform-level admin tables have no per-user store and
skip persistence by design. `SfGridTheme` bridges headers/cells/fonts to the `Hh.*`
tokens via dynamic resources, so theme switches restyle all grids without touching
saved layouts.

Deliberately native (documented exceptions, not oversights): `SpreadsheetWindow`
(dual-grid cell editor built on `DataGridCellInfo` selection/navigation),
`QueryResultsPane` edit mode (§8), and the appearance preview grid (it must render
*draft* palette colors that SfDataGrid's theme-bound styles cannot preview).
Navigation ListBoxes (designer navigation/picker lists, designed list components —
rich title/subtitle cards chosen in the screen designer — and global search) are
not data grids and stay. Platform security-center tables use `SfGrids.CreateReadOnly`
without `SfGridAttach`: a platform session has no per-user preference store (that API
exists only on the per-system `UserService`), and adding a parallel store would
violate the no-parallel-data-layer rule.

Completion pass before the v1.3.0 tag: report library converted to SfDataGrid
(`reportlibrary.columns`), workflow-run history layout persisted
(`workflowruns.columns`), and `SfGridCopy` extended with `FormatObjectsTsv` so
Ctrl+C / copy-menu also work on typed (POCO) grids, not only DataTable ones —
the formula-injection guard applies to string values on both paths.

Production readiness for v1.3.0: developer pilot surface removed (menu entry,
command and window class deleted); Syncfusion license resolves from
`SYNCFUSION_LICENSE_KEY` or a machine-local `syncfusion-license.txt` beside the
executable (git-ignored, never committed) — without either, grids run with the
Syncfusion watermark and a startup warning is logged; supply one of the two on
every production install. Version bumped to 1.3.0 (`Directory.Build.props`).


## 10. Syncfusion removal — native DataGrid (v1.3.1, 2026-12-26)

**Root cause of the trial dialog:** v1.3.0 shipped with *no* license key anywhere —
`publish.ps1` never wrote `syncfusion-license.txt` into the payload and no workflow
passed a secret — while `App.xaml.cs` registration (correctly timed, before any window)
only worked when a key was supplied externally. Every end-user machine therefore hit
Syncfusion's unregistered-assembly validation dialog. Registration timing was never the
bug; distribution of a key was.

**Decision (user-approved):** remove Syncfusion entirely rather than depend on acquiring
a key. No key was invented, no dialog is hidden/suppressed, and no validation is bypassed —
the assemblies are simply gone. `Syncfusion.SfGrid.WPF` was the only Syncfusion package
(36.1.28); it is removed from `HudHud360.App.csproj` and `Directory.Packages.props`, the
`RegisterLicense` block is deleted from `App.xaml.cs`, and all grids now run on the
native WPF `DataGrid` through the renamed shared layer `Runtime/GridLayout.cs`
(`Grids`/`GridAttach`/`GridLayout`/`GridLayoutStore`/`GridColumns`/`GridCopy`/
`GridValues`/`GridMapping`/`GridTheme`).

Preserved behavior: server-side search/filter/sort/paging in `RecordGrid` (native
`Sorting` intercepted, Ctrl+click multi-sort merged by the same priority rules, sort
chain shown in the info line since native headers carry only a single arrow);
per-user column order/widths/hidden/row-height under the *same* preference keys and the
*same* `GridColumnState` JSON shape (existing saved layouts migrate unchanged); TSV copy
with the formula-injection guard on both DataTable and typed rows; column chooser;
negative-number conditional formatting (now via `LoadingCell` in the factory); frozen
id/row-number columns (`FrozenColumnCount`); single-selection admin grids; query-backed
report previews keep sort off and copy disabled. Known presentation deltas: the grid
summary row becomes a labelled summary line under `RecordGrid` ("مجموع الصفحة الحالية"),
and multi-sort priority numbers become the info-line sort chain. `SfDataGridSmoke` was
rewritten as native `GridSmoke` against the same behaviors.

Community License was evaluated (revenue < $1M, ≤5 developers, ≤10 employees, no
> $3M outside capital; key issued only after Syncfusion account validation) and not
used: obtaining it requires the account holder's own signup, which cannot be done from
this environment. If a valid distribution license is ever acquired, reintroducing a
licensed grid component requires an explicit recorded decision here first (see AGENTS.md §4).
