namespace HudHud360.Domain;

/// <summary>Generates stable, name-independent identifiers for every design element.</summary>
public static class Ids
{
    public static string New() => Guid.NewGuid().ToString("N");
    public static string NewSystemId() => Guid.NewGuid().ToString("D");
}
