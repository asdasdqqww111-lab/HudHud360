using HudHud360.Engines.Drafts;

namespace HudHud360.App.Runtime;

/// <summary>
/// A form that participates in crash-protection auto-save (Phase 2): supplies its stable keys, current
/// values and secret-field exclusions to <see cref="DraftAutoSaveService"/>, and can re-apply a recovered
/// snapshot. Implemented by RecordFormPanel; any future form host (embedded panels, wizards) opts in by
/// implementing this contract — the service itself stays UI-free and unit-testable.
/// </summary>
public interface IDraftableForm
{
    /// <summary>Stable form identity for the draft path (form id, falling back to table id).</summary>
    string DraftFormKey { get; }

    /// <summary>Record identity for the draft path (record id, or "new" while adding).</summary>
    string DraftKey { get; }

    /// <summary>True when the user has unsaved edits.</summary>
    bool DraftIsDirty { get; }

    /// <summary>Current editor values (uncommitted snapshot; secrets are filtered by the service call).</summary>
    IReadOnlyDictionary<string, object?> DraftValues { get; }

    /// <summary>Field names that must never be written to a local draft (secret/signature/encrypted).</summary>
    IReadOnlySet<string> DraftExcludedFields { get; }

    /// <summary>Applies a recovered snapshot back into the editors and marks the form dirty.</summary>
    void ApplyDraftValues(IReadOnlyDictionary<string, object?> values);

    /// <summary>Atomically persists the current snapshot. Returns true when a draft was written.</summary>
    bool SaveDraftSnapshot();
}
