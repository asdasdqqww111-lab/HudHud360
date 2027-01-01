# HudHud360 — Agent Instructions

> This file is the repository-local instruction entry point for AI agents (including
> Arena Agent Mode). Read it before changing code — especially before any UI work.

## 1. Repository snapshot

- **HudHud360** (`هدهد ٣٦٠`): a local-first Windows desktop platform (WPF, `net10.0-windows`)
  for building and running data-driven business systems. Arabic-first, RTL by default.
- Data lives in per-system **SQLite** databases on the user's machine. There is **no cloud
  backend and no runtime internet dependency** — keep it that way.
- UI project: `src/HudHud360.App` (WPF, CommunityToolkit.Mvvm, Microsoft DI).
  Engines/services live in `src/HudHud360.Engines`, domain models in `src/HudHud360.Domain`,
  data access in `src/HudHud360.Data`, reporting in `src/HudHud360.Reporting`.
- Themes/appearance already exist and are mature:
  `src/HudHud360.App/Infrastructure/ThemeService.cs` (`ApplyPlatform(dark, highContrast)`,
  `ApplyAppearance(AppearancePrefs)`), `src/HudHud360.App/Themes/Platform.xaml`,
  customization screen `src/HudHud360.App/Manager/AppearanceWindow.cs`.
  Platform settings keys `"theme"` / `"highContrast"` persist the user's choices.
- DPI: `src/HudHud360.App/app.manifest` is PerMonitorV2-aware. Keep layouts DPI-safe.

## 2. Syncfusion WPF UI skills — installed locally

Official Syncfusion agent skills are vendored (copies, pinned — see §7) under:

```
.agents/skills/
  syncfusion-wpf-ui-builder/          ← primary orchestrator skill (SKILL.md + references/ + scripts/controls.csv)
  syncfusion-wpf-datagrid/            ← SfDataGrid (+17 reference files)
  syncfusion-wpf-text-input-layout/   ← SfTextInputLayout (floating labels)
  syncfusion-wpf-autocomplete/        ← SfTextBoxExt
  syncfusion-wpf-combobox/            ← ComboBoxAdv
  syncfusion-wpf-numericupdown/       ← UpDown
  syncfusion-wpf-datepicker/          ← SfDatePicker
  syncfusion-wpf-maskedtextbox/       ← SfMaskedEdit
  syncfusion-wpf-currency-textbox/    ← CurrencyTextBox
  ... 96 component skills total — full index: .agents/skills/INDEX.md
```

Provenance (also in `docs/Syncfusion-WpfUiBuilder-Integration.md`):

| Source | Pinned commit | Version |
|---|---|---|
| `syncfusion/wpf-ui-builder` | `32bb421e8077f93cd5330d824f81961f3a46a538` | skill 1.0.0 |
| `syncfusion/wpf-ui-components-skills` | `167bca2659231a33867aa5d6d1d37b84e62a7c10` | skills release 36.1.28 |

### Discovery status in Arena Agent Mode (verified 2026-12-26)

- This Arena session exposes **no automatic Agent Skills discovery tool, no APM
  (`apm`) CLI, and no Skills CLI** (`which apm skills` → not found). Do **not** claim
  skills are auto-installed because files exist.
- The reliable mechanism here is this file: `.agents/skills/` is a skills root that the
  upstream primary skill itself recognizes (its Stage 5A lists `.agents/skills` as a
  valid `<skills-root>`). Until/unless Arena auto-discovers `.agents/skills`, invoke
  the skills **manually** per §3. If a future session gains real skill discovery,
  these directories already follow the standard `<name>/SKILL.md` layout.

## 3. Mandatory protocol before any UI implementation

Before writing or modifying WPF UI code that uses (or could use) a Syncfusion control:

1. Read `.agents/skills/syncfusion-wpf-ui-builder/SKILL.md` (primary workflow/stages).
2. Identify the needed control(s) in
   `.agents/skills/syncfusion-wpf-ui-builder/scripts/controls.csv`
   (Control Name → Syncfusion control name → Skill Name → keywords).
3. Read the full `.agents/skills/syncfusion-wpf-<control>/SKILL.md` for **each** control.
4. Then read its `references/getting-started.md`, then the other reference files the
   SKILL.md points to (this is the upstream Stage 5A read order — SKILL.md first,
   references second; never guess APIs before reading).
5. Extract the exact namespace, assembly/NuGet package, properties and events **from
   those files** (e.g. DataGrid: package `Syncfusion.SfGrid.WPF`, control `SfDataGrid`,
   columns such as `GridTextColumn` with `MappingName`). **Never invent Syncfusion APIs.**
6. Only then implement — subject to the precedence rules in §4.

Manual invocation examples (for the user or the agent):
- "Before this UI task, read `.agents/skills/syncfusion-wpf-ui-builder/SKILL.md`, then the
  `syncfusion-wpf-datagrid` skill, and follow its documented SfDataGrid APIs."
- "Locate the input-control skills (text-input-layout, autocomplete, combobox,
  numericupdown, datepicker, maskedtextbox, currency-textbox) and summarize the
  documented namespaces/packages before proposing changes."

## 4. HudHud precedence rules (override the upstream skills on conflict)

The upstream primary skill generates standalone apps (new services, in-memory
repositories, auto-installed NuGet packages). **None of that applies here.** In HudHud:

1. **Existing architecture wins.** Reuse existing services, ViewModels, commands,
   repositories/engines and screens. Do not create duplicate engines or data layers.
2. **No mock/in-memory production data.** Never replace real SQLite operations with
   in-memory repositories, fake services or demo data in production code paths.
   (Templates create structure only — no demo records, by platform policy.)
3. **No cloud or runtime internet calls.** Local-first stays local-first.
4. **No new NuGet packages without explicit user approval** — including Syncfusion
   packages. If a Syncfusion control is approved, pin the package from the skill's
   `getting-started.md`, handle Syncfusion licensing deliberately (see the
   `syncfusion-wpf-licensing` skill), and reflect the decision in the change notes.
   The skills integration itself added **no** NuGet package; the separately approved
   rollout (`docs/Syncfusion-Pilot-Plan.md`) added `Syncfusion.SfGrid.WPF` and powered
   the production `RecordGrid` (all runtime listing screens) with SfDataGrid behind its
   unchanged public surface. **That dependency was removed entirely in v1.3.1** (the
   shipped packages carried no license key, so end users saw the Syncfusion trial
   validation dialog; no valid key was available and none may be invented — see
   pilot plan §10). All tabular listing surfaces now run on the native WPF `DataGrid`
   through the shared `Runtime/GridLayout.cs` layer (`Grids`/`GridAttach`/`GridLayout`/
   `GridCopy`/`GridColumns`), behind the same public surfaces and preference keys as
   before — saved per-user layouts migrate unchanged. Filtering and sorting stay
   server-side via `Records.List` (the native in-memory sort is intercepted in
   `RecordGrid`); per-user column layout persists via `UserService` preferences
   (`recordgrid.columns:<tableId>`). Read-only query surfaces use `QueryGrid` on the
   same shared layer; the query studio's editable results pane, the spreadsheet
   editor, and the appearance draft preview are native by design as well. Platform
   security center tables use the factory only (a platform session has no preference
   store). Do not reintroduce Syncfusion (or any licensed control) without a valid
   distribution license already in hand and an explicit approval recorded in the
   pilot plan.
5. **Do not invent Syncfusion APIs** (§3 step 5). If the skills don't document it,
   say so instead of guessing.
6. **Never overwrite user work** or make destructive database/design changes.
   Prefer additive, reversible changes; existing systems keep their copied designs.
7. Prefer HudHud's existing controls/styles (`src/HudHud360.App/Runtime`, `Studio`,
   `Themes/Platform.xaml`) — adopt a Syncfusion control only where it clearly beats
   the existing one, and justify it in the change description.

## 5. Design requirements (apply to any UI work, Syncfusion or not)

- **Arabic RTL by default** (`SystemDesign.RightToLeft = true`); English LTR must work.
  Test both flows; mirrored layouts must not clip or reorder-destroy content.
- **Dark, Light and High Contrast** themes (existing `ThemeService` supports all three).
  **Theme switching must never erase saved appearance preferences** — platform theme
  (`theme`/`highContrast` settings) and user appearance customizations
  (`AppearancePrefs`, layered via `ApplyAppearance`) are separate layers; changing one
  must not reset the other.
- **Persistent appearance customization**: respect `AppearanceWindow` prefs (density,
  motion/reduce-motion, icon scale, sidebar width, backgrounds). New UI must consume
  the same tokens/brushes (`Hh.*` resources) instead of hard-coded colors.
- **DPI-aware** layouts (PerMonitorV2): no fixed pixel assumptions that break at 150–200% scaling.
- **Accessibility & keyboard navigation**: UI Automation names (Arabic + English where
  the screen is bilingual), visible focus, full keyboard operability, WCAG-conscious contrast
  (the platform already contrast-corrects palettes — don't bypass it with raw colors).

## 6. Verification evidence (skill loading test, 2026-12-26)

Non-destructive check performed against the vendored copies (no production UI touched):

- Primary skill located and read: `.agents/skills/syncfusion-wpf-ui-builder/SKILL.md`
  (`name: syncfusion-wpf-ui-builder`, version 1.0.0); its references enumerate the
  8-stage workflow, and Stage 5A confirms `.agents/skills` as a valid skills root.
- **DataGrid skill** identified: `.agents/skills/syncfusion-wpf-datagrid/SKILL.md`
  (SfDataGrid) → `references/getting-started.md` documents package
  `Syncfusion.SfGrid.WPF` (assemblies `Syncfusion.SfGrid.WPF`, `Syncfusion.Data.WPF`,
  `Syncfusion.Shared.WPF`) and `syncfusion:SfDataGrid` XAML usage;
  `references/columns.md` documents e.g. `GridTextColumn` with `MappingName`.
- **Input-control skills** identified and read: `syncfusion-wpf-text-input-layout`
  (SfTextInputLayout; `Syncfusion.UI.Xaml.TextInputLayout`, assembly
  `Syncfusion.SfTextInputLayout.WPF`), `syncfusion-wpf-autocomplete` (SfTextBoxExt;
  assembly `Syncfusion.SfInput.WPF`), `syncfusion-wpf-combobox` (ComboBoxAdv),
  `syncfusion-wpf-numericupdown` (UpDown), `syncfusion-wpf-datepicker` (SfDatePicker),
  `syncfusion-wpf-maskedtextbox` (SfMaskedEdit), `syncfusion-wpf-currency-textbox`
  (CurrencyTextBox) — each with documented namespaces/packages in its
  `references/getting-started.md`.

## 7. Updating the vendored skills

1. Re-clone the two upstream repos and record their new HEAD commits.
2. Replace `.agents/skills/syncfusion-wpf-ui-builder/` and the component skill
   directories with the new upstream contents (keep this file's precedence rules —
   they are HudHud's, not upstream's).
3. Regenerate `.agents/skills/INDEX.md`, update the provenance table in
   `docs/Syncfusion-WpfUiBuilder-Integration.md`, and re-run the §6 checks.
4. Never edit upstream skill bodies in place to "fix" them for HudHud — put HudHud
   adaptations in this file / the integration guide instead.
