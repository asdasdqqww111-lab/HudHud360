using HudHud360.Domain.Data;

namespace HudHud360.Core.Expressions;

/// <summary>Exposes a record's values to expressions by field name, display name or id, plus system values.</summary>
public sealed class RecordScope : IExpressionScope
{
    private readonly TableDef _table;
    private readonly IReadOnlyDictionary<string, object?> _values;
    private readonly IExpressionScope? _parent;
    private readonly IReadOnlyCollection<string> _roles;
    private readonly IReadOnlyDictionary<string, string> _userAttributes;
    private readonly Func<string, object?, string, object?>? _lookup;

    /// <param name="lookup">Optional provider: (relationFieldName, relatedRecordId, targetFieldName) → target value.</param>
    public RecordScope(TableDef table, IReadOnlyDictionary<string, object?> values, string? userName = null,
        IReadOnlyCollection<string>? roles = null, IReadOnlyDictionary<string, string>? userAttributes = null, IExpressionScope? parent = null,
        Func<string, object?, string, object?>? lookup = null)
    {
        _table = table; _values = values; _parent = parent; UserName = userName ?? parent?.UserName;
        _roles = roles ?? []; _userAttributes = userAttributes ?? new Dictionary<string, string>(); _lookup = lookup;
    }

    public string? UserName { get; }
    public bool HasRole(string role) => _roles.Contains(role, StringComparer.OrdinalIgnoreCase) || (_parent?.HasRole(role) ?? false);

    public bool TryGet(string name, out object? value)
    {
        if (_values.TryGetValue(name, out value)) return true;
        var f = _table.Fields.FirstOrDefault(x => x.Id == name || string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)
                                                 || string.Equals(x.DisplayName, name, StringComparison.CurrentCultureIgnoreCase));
        if (f is not null)
        {
            value = _values.TryGetValue(f.Name, out var v) ? v : null;
            return true;
        }
        if (name.StartsWith("$user.", StringComparison.OrdinalIgnoreCase))
        {
            value = _userAttributes.TryGetValue(name[6..], out var a) ? a : null;
            return true;
        }
        switch (name.ToLowerInvariant())
        {
            case "$user" or "المستخدم": value = UserName; return true;
            case "$today" or "اليوم": value = DateTime.Today; return true;
            case "$now": value = DateTime.Now; return true;
            case "$id": value = _values.TryGetValue(SystemColumns.Id, out var id) ? id : null; return true;
        }
        if (_parent is not null) return _parent.TryGet(name, out value);
        value = null;
        return false;
    }

    public bool TryLookup(string relationField, string targetField, out object? value)
    {
        if (_lookup is not null)
        {
            var f = _table.Fields.FirstOrDefault(x => x.Id == relationField || string.Equals(x.Name, relationField, StringComparison.OrdinalIgnoreCase)
                                                    || string.Equals(x.DisplayName, relationField, StringComparison.CurrentCultureIgnoreCase));
            if (f is not null)
            {
                _values.TryGetValue(f.Name, out var relId);
                value = _lookup(f.Name, relId, targetField);
                return true;
            }
        }
        if (_parent is not null) return _parent.TryLookup(relationField, targetField, out value);
        value = null;
        return false;
    }
}
