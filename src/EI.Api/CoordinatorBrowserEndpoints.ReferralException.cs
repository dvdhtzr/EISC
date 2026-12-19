using System.Globalization;
using System.Text.Json.Serialization;
using EI.Agents;
using EI.Data;
using EI.Domain;

namespace EI.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReferralExceptionBrowserBody(string Reason,string SourceEventId,
    DateOnly BeganOn,string? ClearanceEventId,string[] UnsuccessfulEffortEventIds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReferralExceptionSourceBody(string EvidenceType,string Text,
    DateTimeOffset BusinessEffectiveAt,string? PreviousEventId);

internal static partial class CoordinatorBrowserEndpoints
{
    internal static async Task<IResult> ReferralExceptionAsync(CoordinatorWorkspace workspace,
        CallContext context,WriteIdentity write,string caseId,ReferralExceptionBrowserBody body,CancellationToken ct)
    {
        if (!int.TryParse(write.ExpectedVersion,NumberStyles.None,CultureInfo.InvariantCulture,out var version) || version<0)
            throw new ArgumentException("Invalid exception report version.");
        return Results.Ok(await workspace.RecordReferralExceptionAsync(context,new ReferralExceptionCommand(
            caseId,write.IdempotencyKey,version,body.Reason,body.SourceEventId,body.BeganOn,
            body.ClearanceEventId,body.UnsuccessfulEffortEventIds),ct));
    }

    internal static async Task<IResult> ReferralExceptionSourceAsync(CoordinatorWorkspace workspace,
        CallContext context,WriteIdentity write,string caseId,ReferralExceptionSourceBody body,CancellationToken ct)
    {
        if (write.ExpectedVersion!=(body.PreviousEventId??"new"))
            return Conflict();
        RequireRecordedTime(body.BusinessEffectiveAt);
        if (string.IsNullOrWhiteSpace(body.Text) || body.Text.Length>4000 ||
            body.EvidenceType is not ("exceptional_family_circumstances" or "consent_unavailable_after_efforts"
                or "staffing_shortage" or "other" or "cleared" or "unsuccessful_effort"))
            throw new ArgumentException("Explicit exception source fact required.");
        var marker=body.EvidenceType=="unsuccessful_effort" ? "referral_consent_effort_unsuccessful"
            : "referral_exception_"+body.EvidenceType;
        var request=new AppendEventRequest(caseId,"written_update",null,"written_update",null,null,
            [new ConfirmedFact(marker,body.Text.Trim(),context.ActorId)],null,
            body.BusinessEffectiveAt,body.PreviousEventId);
        var result=await workspace.DocumentAsync(context,new DocumentationCommand(request,
            write.IdempotencyKey,write.ExpectedVersion),ct);
        return Results.Ok(new EventResponse(result.Event,result.DerivedTaskId));
    }
}
