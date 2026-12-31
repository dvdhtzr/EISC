using System.Text.Json;
using System.Text.Json.Serialization;

namespace EI.Data;

/// <summary>What the supervisor who verified a document read in it. The name says which part of the evaluation it is.</summary>
public interface IEvaluationFinding
{
    static abstract string Area { get; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TeamMember(string? AccountId, string? Discipline, string? Qualification);

/// <summary>Disciplines are those that the plan requires. Qualification says where the plan shows it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TeamFinding(string? DocumentId, string[]? Disciplines, TeamMember[]? Members, string? Finding) : IEvaluationFinding
{
    public static string Area => "team";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccessPlan(string? PreferredLanguage, string? EvaluationLanguage, string? LanguageReference,
    string? SpecialistStatus, string? SpecialistReference, string? InterpreterStatus, string? InterpreterReference,
    string? FeasibilityStatus, string? FeasibilityReference);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccessFinding(string? DocumentId, string? TeamDocumentId, AccessPlan? Plan, string? Finding) : IEvaluationFinding
{
    public static string Area => "access";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FamilyChoiceFinding(string? DocumentId, string? Choice, string? Finding) : IEvaluationFinding
{
    public static string Area => "familyChoice";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DomainFinding(string? Name, string? Disposition, string? Finding);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DomainFindings(string? DocumentId, DomainFinding[]? Items) : IEvaluationFinding
{
    public static string Area => "domains";
}

/// <summary>A measurement also names its instrument and unit.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SourceFinding(string? Name, string? Disposition, string? Finding, string? Instrument, string? Unit);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SourceFindings(string? DocumentId, SourceFinding[]? Items) : IEvaluationFinding
{
    public static string Area => "sources";
}

/// <summary>Outcome is what the team concluded, and Disposition whether the evidence supports it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConclusionFinding(string? DocumentId, string? TeamDocumentId, string? Outcome, string? Disposition, string? Finding)
    : IEvaluationFinding
{
    public static string Area => "conclusion";
}

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions FindingJson = new(JsonSerializerDefaults.Web);

    public Task<string> ReadFindingsAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_finding_read({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> RecordFindingAsync<T>(RepositoryIdentity identity, string caseId, T finding, CancellationToken ct = default)
        where T : class, IEvaluationFinding
    {
        ArgumentNullException.ThrowIfNull(finding);
        var body = JsonSerializer.Serialize(finding, FindingJson);
        return DocumentAsync(identity,
            $"SELECT eisc_finding_record({identity.ActorId},{caseId},{T.Area},{body}::jsonb)::text AS \"Value\"", ct);
    }
}
