using System.Text.Json.Nodes;

namespace HudHud360.PluginSdk;

/// <summary>
/// A pure function contributed by a code plugin. It receives JSON arguments and returns a JSON result.
/// Plugins have NO access to HudHud's databases, sessions, files or services: the host process passes only the
/// arguments of a call and returns only the result. Implementations must have a public parameterless constructor.
/// </summary>
public interface IPluginFunction
{
    /// <summary>Stable function name, e.g. "vat". Letters, digits, '_' and '.' only.</summary>
    string Name { get; }
    string? Description => null;
    JsonNode? Invoke(JsonObject args, CancellationToken cancellationToken);
}

/// <summary>Thrown by a plugin to return a clean error message to the user.</summary>
public sealed class PluginFunctionException(string message) : Exception(message);
