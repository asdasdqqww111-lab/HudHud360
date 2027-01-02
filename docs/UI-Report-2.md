# HudHud 360 — Comprehensive UI/UX Overhaul (Phase 2–5 Report)

Date: 2027-01-02 · Branch: `arena/80c72e92-hudhud360` · Commits: `aa7bc90` (overhaul) + `17be60e` (XAML fix)
CI: run `53310277511` (windows verification) **success**, run `53310277567` (template package) **success**.

## What changed, by phase

### Phase 2 — Design tokens + window chrome + theme modes
- **One semantic token layer.** `ThemePalette.Named()` now publishes `Hud.Txt.*` aliases beside the established
  `Hh.*` roles (BgCanvas/BgSurface/BgElevated/BorderSubtle/TextPrimary/TextSecondary/TextMuted/BrandPrimary/
  BrandHover/OnBrandText/BrandText/Success/Warning/Danger/Info/ScrollTrack/Thumb/Hover). Every value comes from
  the same contrast-checked palette, so all tokens are opaque (`A=255`) and theme switching is one call.
  `Infrastructure/DesignTokens.cs` exposes the keys + `Hud.Btn.Primary/Secondary/Ghost/Danger/DangerGhost`
  styles (aliases of the proven kit styles) and `SetBrush(...)` for code-behind.
- **Scrollbar tokens.** New `ScrollTrack/ScrollThumb/ScrollHover` palette roles (3:1 vs adjacent surfaces,
  proven by test). The themed ScrollBar is now **8px**; on hover/drag the thumb grows to fill the track
  (Margin 1.5→0.5) using `Hud.Txt.Scroll*` brushes — no more 14px + `Hh.InputBorder`/`Hh.Muted` reads.
- **DWM title-bar sync.** `WindowChromeHelper` (`DwmSetWindowAttribute`: immersive dark mode 20/19, caption
  color 34, text color 35, border color 36, frame color 37) is registered at startup, tracks every window via
  `SourceInitialized`, and re-syncs all frames after every `ThemeService.Apply`. All failures are swallowed —
  chrome sync can never block a window.
- **Resize policy.** `HhWindow` non-dialogs are `CanResize`; dialogs keep `CanResizeWithGrip`. The two
  `NoResize` stragglers (Ui message dialog, spreadsheet find/replace) now resize with grip.
- **ThemeMode.** `ThemeMode` enum (Dark/Light/HighContrastDark/EyeComfort/Custom) + `DisplayMode`,
  `SetDisplayMode`, `LightTheme` inverse and a `DisplayModeNote` explanation when HighContrast overrides the
  choice (Manager Settings now uses a داكن/فاتح radio pair + the HC toggle with its explanation; the duplicate
  header toggles were removed; Settings column widened to MaxWidth 960).

### Phase 3 — Number policy, BiDi, icons, checkboxes, scrollbars
- **`HudHudFormatService`** is the single number policy: versions/paths/GUIDs/dimensions/cell refs/zoom are
  western-digit invariant strings; display counts follow ONE user setting (`UseArabicIndicDigits`, default off)
  and never mix scripts in one control; separators are logical ` | ` (never `·` beside a count phrase);
  `Isolate()` wraps identifiers in U+2066…U+2069; `StartsLeftToRight()` picks editor direction by first strong
  character (wired into the spreadsheet formula bar).
- **Version label** is now an LTR mono `Run` (`الإصدار ` + invariant `1.5.0`) — no more digit reordering.
- **Icons.** Seven new Tabler geometries (`window, back, send, send-alt, wand, eye-off, activity`) join the
  library (54 total, smoke-asserted); AI clear/send and LookupComboBox buttons use vector glyphs.
- **CheckBox/RadioButton** implicit styles pin `HorizontalAlignment=Left` (logical start in RTL windows) so the
  box never floats mid-row.
- **Ghost mirrored background**: root-cause hunt found no second mirrored background layer in code —
  `Hh.Bg` resolves to a solid brush or the user gradient/image (`AppearanceBackgrounds`), all start `A=FF`;
  the static audit now forbids translucent `Background`/`Fill` literals in XAML to keep it that way.

### P0 root-cause fixes (fixed at source, not per-screen)
1. **Storage "النسخة المثبتة" text** — bound `TextBlock` now has an explicit `{DynamicResource Hh.Text}`
   foreground (root cause: inherited foreground could resolve near-black inside the card template).
2. **AI engine name** — `ModelRegistry.cs:57` mixed-script `الهيوريסטي` → `محرك هدهد الهيوريستي (مدمج)` (static audit gates it).
3. **Self-relation validator bug** — `RelationValidator` flagged every non-1:1 self-relation as an Error,
   including the legitimate `التصنيف الأب` 1:N hierarchies in the Warehouse/Inventory templates. Rule now only
   flags a ManyToMany whose junction IS the same table; unit tests prove 1:N and 1:1 self-relations are valid.
4. **Spreadsheet empty combos** — Format/Fill/Color/FontSize/Border never set `SelectedIndex` and looked blank.
   All five (plus a new Font combo and the Document editor's style/size/color) now open on a real default.
5. **Strikethrough combining char** — `S`+U+0336 buttons (spreadsheet + document editor) are real
   `TextDecorations.Strikethrough` (static audit gates U+0336/U+0335 anywhere).
6. **DesignSurface placeholder** — white text on a possibly-light page → `{DynamicResource Hh.Text}`.

### Phase 4 — per-screen
- **Add dialogs (RecordFormWindow)**: footer regrouped (حفظ/حفظ وجديد at start edge; حذف/إغلاق trailing;
  `حفظ كمسودة`/`المسودات` on their own separated row — drafts can never sit next to حفظ); semantic button styles.
  Conditional fields (سبب الإلغاء/الحركة الأصلية) already flow through the form-condition engine
  (`VisibleWhen/RequiredWhen`) — verified, no change needed. Locked/read-only fields already render through the
  read-only editor path; the LookupComboBox is now a fixed 32×32 icon component and DatePickers are
  `MaxWidth=240` left-aligned.
- **Studio Settings**: MaxWidth 820; numeric fields uniformly 160px Consolas LTR; System GUID shown mono-LTR
  with a نسخ button; extension hint shows the full `.pdf .png .docx .zip .mp3 .mp4` example (the `.mp` truncation
  was a hint-text cut, defaults already carry `.mp3/.mp4`).
- **Manager Settings**: MaxWidth 960; duplicate dark/HC toggles removed (mode picker + note instead).
- **Appearance**: toolbar overflow under one `المزيد ▾` menu; every colour-row label shares a 230px column;
  live preview is a fixed **640×520** design box scaled by the zoom factor inside its ScrollViewer — text can
  never be clipped by the panel rectangle.
- **Studio Data**: bilingual caption → Arabic only (`استوديو العمليات المعقدة`); table icon is a 40×40 button
  (click cycles the platform glyph set, double-click opens the text field); internal DB name isolated mono-LTR.
- **Studio Screens**: Fit-to-View button (`ملاءمة العرض`) + 2-row grouped toolbar; KPI canvas label and info
  line use Arabic aggregates (العدد/المجموع) and ` | ` separators — the raw `Count` enum never reaches the canvas.
- **Relations**: orthogonal elbow routing (`ErdLayout.Route`, self-loops close), 1/N/∞ cardinality chips,
  unrelated edges dim to 18% opacity on selection, duplicate inner title removed, ` | ` separators with
  coloured error/warning pills, zoom readout via the format service.
- **AI chat**: trash-icon `Hud.Btn.DangerGhost` clear, send-arrow primary button, `Hh.ToggleChip` for
  تصميم نظام, suggestion chips that fill the input, status dot, input padding 12,10.
- **Help center**: themed modal on token brushes with a scrim window background; article `LineHeight 26`;
  golden `مثال عملي` card (selection surface) + warning `أخطاء شائعة` card; Primary lesson button; detail
  column MaxWidth 680 with 28,24 padding.
- **Spreadsheet**: two-row toolbar (file/actions row, formatting row with Font+size+combos), real strikethrough,
  auto-fit columns menu, RowHeaderWidth 44, uniform RowHeight 32, frozen-grid logical scroll sync (vertical
  extent pinned to 0), formula-bar direction by first strong character.

### Phase 5 — static audits + tests
- `tools/StaticUiAudit.py` (run in-repo, exit 0): literal Black/White UI colours outside the documented
  paper/print surfaces, combining strikethrough, mixed-script AI name, translucent XAML backgrounds, and
  undefined `Hud.*` token references. **PASSED.**
- `DesignTokensPhase2Tests`: token↔role identity + opacity across all four built-in themes, scrollbar-thumb
  3:1 findability, self-relation validity (1:N + 1:1), orthogonal-route geometry (axis-aligned segments,
  closed self-loops). `FontCoverageTests` already gates U+0660–69/U+06F0–F9/U+066B/U+066C in the embedded chain.
- CI run **53310277511 success** (one fixup `17be60e`: `StrokeLineCap` is a `Pen` property, not `Path`).

## Deliberate decisions kept (documented, not "fixed")
- **Business logic untouched**: permission/validation paths, the delete-reason requirement, and the form
  condition engine were verified but not altered. The only validation change is the self-relation false-error
  rule above, covered by tests.
- **No schema/format changes**: tokens and formatting are presentation-only; saved designs open unchanged.
- **Paper surfaces keep black-on-white**: print pipeline (SheetPrinter/DocPrint/PreviewView), signature ink
  pads, the report page sheet, and chart-on-white sheets are intentionally paper-coloured and exempted by name
  in the audit. `Hh.*` fallbacks in `Platform.xaml` remain identity-palette values (gated by UiThemeTests).
- **Disabled state stays colour-based** (`Hh.DisabledBg/Text`), not `Opacity 0.42`: the existing suite proves
  opacity-dimmed text fails the repo's contrast gates; the 0.42 spec value would break that invariant.
- **EyeComfort/Custom** exist in the `ThemeMode` enum; no second light palette was invented — EyeComfort maps
  to the light identity until a dedicated warm palette is designed.

## Visual acceptance — honest status
- **Build + full test suite + Windows smoke: PASS** (CI 53310277511).
- **Static token/audit gates: PASS** (above).
- **Interactive screenshots at 1920×1080 / 1366×768 on Dark/Light/HighContrast: NOT TESTED** in this
  environment (no interactive desktop session — same F2 limitation as previous releases). Every visual claim
  above is backed by the code-level root cause and the static gates, not by screenshots. The DWM chrome sync,
  hover-grows scrollbar thumb, and 640×520 preview box in particular should be eyeballed on a real desktop.
