namespace HudHud360.Core.Expressions;

/// <summary>Variables and context available to an expression.</summary>
public interface IExpressionScope
{
    bool TryGet(string name, out object? value);
    string? UserName { get; }
    bool HasRole(string role);

    /// <summary>
    /// Looks up a field value from the record referenced by a relation field on this record
    /// (general auto-fill / lookup across relations). Returns false when no lookup provider is
    /// available in this scope (e.g. a plain dictionary scope) or the relation cannot be resolved.
    /// </summary>
    bool TryLookup(string relationField, string targetField, out object? value)
    {
        value = null;
        return false;
    }
}

/// <summary>Dictionary-backed scope (case-insensitive) with optional parent and user info.</summary>
public class DictionaryScope : IExpressionScope
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly IExpressionScope? _parent;
    private readonly IReadOnlyCollection<string> _roles;

    public DictionaryScope(IEnumerable<KeyValuePair<string, object?>>? values = null, IExpressionScope? parent = null, string? userName = null, IReadOnlyCollection<string>? roles = null)
    {
        if (values is not null) foreach (var kv in values) _values[kv.Key] = kv.Value;
        _parent = parent;
        UserName = userName ?? parent?.UserName;
        _roles = roles ?? [];
    }

    public string? UserName { get; }
    public void Set(string name, object? value) => _values[name] = value;
    public bool HasRole(string role) => _roles.Contains(role, StringComparer.OrdinalIgnoreCase) || (_parent?.HasRole(role) ?? false);

    public bool TryGet(string name, out object? value)
    {
        if (_values.TryGetValue(name, out value)) return true;
        if (_parent is not null) return _parent.TryGet(name, out value);
        value = null;
        return false;
    }
}
