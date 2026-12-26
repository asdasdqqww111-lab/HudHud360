namespace HudHud360.Domain.Platform;

/// <summary>
/// Declaration of a derived-balance stock design (the «مخزن جديد» family): one movements log whose
/// rows are the only source of truth — an item's balance is always SUM(signed effects), never a stored
/// editable value. When <see cref="Enabled"/>, the derived-stock guard enforces the negative-balance
/// policy (from the settings table, default: forbid) on every write path, stamps item snapshots onto
/// movements, and keeps historical running balances valid. Null on designs that do not use this family.
/// </summary>
public sealed class DerivedStockDef
{
    public bool Enabled { get; set; }
    /// <summary>Internal name of the single movements-log table (وارد/صادر discriminated by <see cref="TypeField"/>).</summary>
    public string MovementsTable { get; set; } = "StockMovements";
    /// <summary>Internal name of the items table referenced by <see cref="ItemField"/>.</summary>
    public string ItemsTable { get; set; } = "Items";
    /// <summary>Internal name of the single-row settings table holding <see cref="AllowNegativeField"/>.</summary>
    public string SettingsTable { get; set; } = "InventorySettings";

    public string ItemField { get; set; } = "ItemID";
    public string TypeField { get; set; } = "Type";
    public string OutboundValue { get; set; } = "صادر";
    public string QuantityField { get; set; } = "Quantity";
    public string DateField { get; set; } = "MovementDate";

    /// <summary>Boolean settings field: true allows balances below zero, false (default) forbids them.</summary>
    public string AllowNegativeField { get; set; } = "AllowNegativeStock";

    // snapshot fields stamped onto the movement from the item when ItemField is set (spec §08/09 fill-in)
    public string ItemCodeField { get; set; } = "Code";
    public string ItemNameField { get; set; } = "Name";
    public string ItemTypeField { get; set; } = "ItemType";
    public string ItemUnitField { get; set; } = "Unit";
    public string SnapshotCodeField { get; set; } = "ItemCodeSnapshot";
    public string SnapshotNameField { get; set; } = "ItemNameSnapshot";
    public string SnapshotTypeField { get; set; } = "ItemTypeSnapshot";
    public string SnapshotUnitField { get; set; } = "UnitSnapshot";

    /// <summary>When true (default), a write is refused if the item's running balance would dip below
    /// zero at any point in time (not only at the end) while negative balances are forbidden.</summary>
    public bool PreventHistoricalNegative { get; set; } = true;
}
