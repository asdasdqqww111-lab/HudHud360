# Syncfusion WPF UI Builder — HudHud360 Integration Guide

Verified, reusable Syncfusion UI-engineering capability inside the HudHud360 repository
for Arena Agent Mode (and other repo-aware agents). **This integration adds skills and
instructions only — no NuGet packages, no production UI changes.**

Entry point for agents: repo-root [`AGENTS.md`](../AGENTS.md). Skill index:
[`.agents/skills/INDEX.md`](../.agents/skills/INDEX.md).

## 1. Capability detection (what Arena actually supports here)

Detected by inspection on 2026-12-26, in this Arena Agent Mode session:

| Capability | Found? | Evidence |
|---|---|---|
| Automatic Agent Skills discovery tool | **No tool exposed in this session** | No skills/discovery tool in the session toolset; `.arena/` in the repo is empty. Cannot be claimed. |
| APM installation (`apm`) | **No** | `which apm` → not found. (The upstream primary repo is APM-packaged under `.apm/`, but APM itself is unavailable here.) |
| Skills CLI (`skills`) | **No** | `which skills` → not found. |
| Repository-local instruction files | **Yes — used** | Root `AGENTS.md` + standard `.agents/skills/<name>/SKILL.md` layout. The upstream primary skill's own Stage 5A documentation lists `.agents/skills` as a valid `<skills-root>`, so the layout is compatible if/when Arena gains auto-discovery. |
| GitHub access from sandbox | Yes (allowlisted hosts) | Upstream repos cloned at full commit depth-1 for inspection/pinning. |

**Consequence:** skills are invoked **manually** via `AGENTS.md` §3 until/unless a future
Arena session exposes verified auto-discovery. Do not report them as "auto-installed".

## 2. Sources and pinned versions

| Source repository | Pinned commit | Version recorded upstream |
|---|---|---|
| https://github.com/syncfusion/wpf-ui-builder | `32bb421e8077f93cd5330d824f81961f3a46a538` (2026-07-14, "Merge pull request #5 … Main-agent-commit") | skill `syncfusion-wpf-ui-builder` **1.0.0** (`apm.yml` name `wpf-ui-builder`) |
| https://github.com/syncfusion/wpf-ui-components-skills | `167bca2659231a33867aa5d6d1d37b84e62a7c10` (2026-12-21, "skills release … with version 36.1.28") | package **36.1.28** (each component `SKILL.md` metadata version `36.1.28`) |

## 3. Exact paths created

```
AGENTS.md                                                  (new — HudHud agent instructions)
docs/Syncfusion-WpfUiBuilder-Integration.md                (new — this guide)
.agents/skills/INDEX.md                                    (new — generated index of the 97 skills)
.agents/skills/syncfusion-wpf-ui-builder/
    SKILL.md  references/*.md (12)  assets/validation-rules.md
    scripts/controls.csv  scripts/controls_search.cjs
.agents/skills/syncfusion-wpf-<96 component skills>/
    SKILL.md  references/*.md
```

Totals: **97 skills, 810 files** (97 `SKILL.md` + reference markdown + the primary
skill's `controls.csv`/`controls_search.cjs`). No `.cs`, `.xaml` or `.csproj` files were
copied, so nothing here can enter the build.

**Deliberately not copied** (unrelated/duplicative upstream development files):
upstream `.git/`, both `apm.yml` manifests (contents recorded in §2 and `AGENTS.md` §7
update procedure), upstream `README.md` files (superseded locally by `AGENTS.md` +
this guide), and the primary repo's `.apm/agents/syncfusion-wpf-ui-builder.agent.md`
(a 462-line near-duplicate of the 466-line `SKILL.md`; the authoritative skill body,
its references and scripts are preserved verbatim). No existing HudHud file was
modified or overwritten by the copy (the repo previously had no `AGENTS.md`,
`.agents/`, or Syncfusion reference).

## 4. How an agent uses it (manual invocation procedure)

1. Read [`AGENTS.md`](../AGENTS.md) §3 (mandatory protocol) and §4 (HudHud precedence).
2. Read `.agents/skills/syncfusion-wpf-ui-builder/SKILL.md`.
3. Map needed controls via `.agents/skills/syncfusion-wpf-ui-builder/scripts/controls.csv`.
4. For each control: read `.agents/skills/syncfusion-wpf-<control>/SKILL.md`, then
   `references/getting-started.md`, then the remaining references it directs you to.
5. Use only documented namespaces/packages/APIs; apply HudHud design rules
   (RTL-first Arabic, dark/light/high-contrast via the existing `ThemeService`,
   saved appearance prefs never reset by theme switching, PerMonitorV2 DPI,
   accessibility/keyboard navigation).

Example prompt: *"Before this UI task, read the Syncfusion primary skill and the
datagrid + text-input-layout skills from `.agents/skills/`, then implement using only
their documented APIs and HudHud's existing services/ViewModels."*

## 5. Verification performed (non-destructive, 2026-12-26)

Against the vendored copies in this repo (no production UI files touched):

- **Primary skill located/read:** `.agents/skills/syncfusion-wpf-ui-builder/SKILL.md`
  — frontmatter `name: syncfusion-wpf-ui-builder`, version `1.0.0`; references cover
  stages 1–7 + 5A extraction; Stage 5A explicitly accepts `.agents/skills` as a skills root.
- **DataGrid skill located/read:** `syncfusion-wpf-datagrid` (SfDataGrid).
  `references/getting-started.md` documents NuGet `Syncfusion.SfGrid.WPF`
  (assemblies `Syncfusion.SfGrid.WPF`, `Syncfusion.Data.WPF`, `Syncfusion.Shared.WPF`)
  and `syncfusion:SfDataGrid` usage; `references/columns.md` documents
  `GridTextColumn` with `MappingName`, etc. (17 reference files in total).
- **Input-control skills located/read** (each `SKILL.md` + `getting-started.md`
  namespaces/packages extracted):
  - `syncfusion-wpf-text-input-layout` — SfTextInputLayout,
    `Syncfusion.UI.Xaml.TextInputLayout`, assembly `Syncfusion.SfTextInputLayout.WPF`.
  - `syncfusion-wpf-autocomplete` — SfTextBoxExt autocomplete,
    assembly `Syncfusion.SfInput.WPF`.
  - `syncfusion-wpf-combobox` — ComboBoxAdv (`http://schemas.syncfusion.com/wpf`).
  - `syncfusion-wpf-numericupdown` — UpDown; `syncfusion-wpf-datepicker` — SfDatePicker;
    `syncfusion-wpf-maskedtextbox` — SfMaskedEdit;
    `syncfusion-wpf-currency-textbox` — CurrencyTextBox.
- File inventory re-checked after copy: 97 `SKILL.md`, no code/project files,
  HudHud working tree otherwise untouched.

## 6. Remaining limitations

1. **No verified auto-discovery in Arena (this session).** Invocation is manual via
   `AGENTS.md`. If Arena later auto-discovers `.agents/skills`, the standard layout is
   already in place — but that must be verified in that session, not assumed.
2. **Syncfusion runtime: pilot only.** The skills integration added no packages; the
   later, explicitly approved SfDataGrid pilot (see
   [`Syncfusion-Pilot-Plan.md`](Syncfusion-Pilot-Plan.md)) added `Syncfusion.SfGrid.WPF`
   for one isolated admin-only window. License registration reads
   `SYNCFUSION_LICENSE_KEY` from the environment (never hardcoded); without a key the
   pilot controls show Syncfusion's license watermark/notice.
3. **Upstream skill assumptions differ from HudHud** (standalone-app scaffolding,
   in-memory repositories, auto package installs, Node BM25 script). `AGENTS.md` §4
   overrides them; the primary skill's `scripts/controls_search.cjs` is vendored for
   reference but is not wired into any HudHud build/test path.
4. **Docs-only verification:** skill loading was verified by reading the actual files
   and extracting documented APIs; no UI was built or redesigned in this task (per scope).

## 7. Updating to newer upstream skills

1. Clone both upstream repos; record new HEAD commits.
2. Replace `.agents/skills/syncfusion-wpf-ui-builder/` and component skill dirs with
   upstream contents; keep HudHud adaptations only in `AGENTS.md`/this guide/index.
3. Regenerate `.agents/skills/INDEX.md`, update §2 pins here + `AGENTS.md`, and re-run
   the §5 checks (primary + DataGrid + input skills).
