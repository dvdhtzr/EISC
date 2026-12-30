namespace EI.Agents.Validation;

/// <summary>One numbered source record handed to the model.</summary>
public sealed record DraftExcerpt(string Locator, string Source, string Text);

/// <summary>
/// Everything a draft may be checked against. AllowedTerms are glossary words
/// that are not names, such as "Early Intervention".
/// </summary>
public sealed record DraftEntry(
    string CaseId,
    DateOnly AsOf,
    IReadOnlyList<DraftExcerpt> Excerpts,
    IReadOnlyList<string> AllowedTerms);

public enum DraftVerdict
{
    /// <summary>No check objected. A person still decides.</summary>
    Supported,

    /// <summary>A person must look closely, but may accept.</summary>
    Check,

    /// <summary>May not be accepted. It can only be rejected or rewritten.</summary>
    Blocked
}

public sealed record DraftFinding(DraftVerdict Verdict, string Code, string Message);

public sealed record CheckedStatement(
    string Section,
    string Text,
    string By,
    IReadOnlyList<string> Locators,
    string? Due,
    IReadOnlyList<DraftFinding> Findings)
{
    public DraftVerdict Verdict =>
        Findings.Count == 0 ? DraftVerdict.Supported : Findings.Max(f => f.Verdict);
}

/// <summary>
/// The result of checking one model output. When RejectedReason is set nothing
/// from the output may be shown as a draft: the user returns to the ordinary form.
/// </summary>
public sealed record CheckedDraft(
    string CaseId,
    string? RejectedReason,
    IReadOnlyList<CheckedStatement> Statements,
    CheckedStatement? Task,
    IReadOnlyList<string> Unknowns)
{
    public static CheckedDraft Rejected(string caseId, string reason) =>
        new(caseId, reason, [], null, []);

    public IEnumerable<CheckedStatement> All =>
        Task is null ? Statements : Statements.Append(Task);
}
