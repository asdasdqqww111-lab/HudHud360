namespace HudHud360.Core.Common;

public enum ErrorCategory { Validation, Permission, NotFound, Conflict, Schema, Integrity, Io, Security, Expression, Unexpected }

/// <summary>Domain exception carrying a user-friendly Arabic message and a category; technical details go to the log.</summary>
public class HudHudException(ErrorCategory category, string userMessage, Exception? inner = null) : Exception(userMessage, inner)
{
    public ErrorCategory Category { get; } = category;
    public string UserMessage { get; } = userMessage;
}

public sealed class PermissionDeniedException(string message) : HudHudException(ErrorCategory.Permission, message);

public sealed class ValidationFailedException(IReadOnlyList<ValidationError> errors)
    : HudHudException(ErrorCategory.Validation, "تعذر الحفظ: " + string.Join("، ", errors.Select(e => e.Message)))
{
    public IReadOnlyList<ValidationError> Errors { get; } = errors;
}

public sealed record ValidationError(string? FieldId, string Message);

public sealed class OperationResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public List<string> Details { get; init; } = [];
    public static OperationResult Ok(string message = "تمت العملية بنجاح", IEnumerable<string>? details = null) => new() { Success = true, Message = message, Details = details?.ToList() ?? [] };
    public static OperationResult Fail(string message, IEnumerable<string>? details = null) => new() { Success = false, Message = message, Details = details?.ToList() ?? [] };
}
