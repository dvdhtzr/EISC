namespace EI.Data;

/// <summary>
/// A conflict the browser can explain. Raise it only after the caller's
/// access to the case was checked, because the code describes the record.
/// </summary>
public sealed class OperationConflictException(string code, string message)
    : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
