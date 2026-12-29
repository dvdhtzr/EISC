using System.Text.Json;
using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private sealed record EvaluationChecklistItem(
        string Id,string Label,string Kind,
        string Status,string[] SourceBlobIds);

    // Holds are the reasons why the packet is not ready for final review. The
    // case page and the queue read them from the same projection.
    private sealed record EvaluationProjection(
        object View,object Audited,string[] Holds,
        DateOnly? PacketDue,bool PacketOverdue,string? FollowupOwnerId);

    public async Task<object> ReadEvaluationAsync(
        RepositoryIdentity identity, string caseId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        await using var db = Open(identity, "evaluation");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await InitializeAsync(db, ct);

        var projection = await ReadEvaluationProjectionAsync(
            db,identity,caseId,now,ct);

        AddAudit(db,identity,"evaluation_workspace_read","case",
            caseId,Hash(projection.Audited),now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return projection.View;
    }

    private static async Task<EvaluationProjection>
        ReadEvaluationProjectionAsync(
            EiscDbContext db,RepositoryIdentity identity,string caseId,
            DateTimeOffset now,CancellationToken ct)
    {
        var active = await db.UserAccounts.AsNoTracking().AnyAsync(
            u => u.Id == identity.ActorId && u.DisabledAt == null &&
                 u.Argon2Hash != null && u.TotpSecret != null &&
                 u.Roles.Contains("evaluator"), ct);

        var scopes = await db.Assignments.AsNoTracking()
            .Where(a => a.CaseId == caseId &&
                        a.AgencyUserId == identity.ActorId &&
                        a.Role == "evaluator" && a.Start <= now &&
                        (a.End == null || a.End > now))
            .Select(a => a.Scope).ToArrayAsync(ct);

        if (!active || !scopes.Contains("evaluation"))
            throw new UnauthorizedAccessException("Evaluation access denied.");

        var row = await db.Cases.AsNoTracking()
            .SingleAsync(c => c.Id == caseId, ct);

        var record = new CaseRecord(
            row.Id, row.ChildId, row.EiNumber, row.ReferralDate,
            row.AssignedCoordinatorId, row.Status,
            new RecordStamp(row.AgencyId,row.CreatedAt,row.CreatedBy));

        var consentAccess = scopes.Contains("consents");
        var pathway = await ReadEvaluationPathwayAsync(
            db,identity,caseId,now,consentAccess,ct);

        var eligibleOwners = await ReadEligibleEvaluationOwnersAsync(
            db,identity.AgencyId,caseId,now,ct);

        var blobs = await ReadStageEvidenceAsync(
            db,identity,caseId,"signed_health_evidence",now,null,ct);

        var persistedAssignment =
            await ReadEvaluationAssignmentAsync(
                db,caseId,null,ct);

        var activeOwner = persistedAssignment is not null &&
            eligibleOwners.Contains(
                persistedAssignment.OwnerId,
                StringComparer.Ordinal)
            ? persistedAssignment.OwnerId
            : null;

        // Multiple verified sources require resolution,
        // consistent with the checklist and coordinator warning.
        var decision = EvaluationRules.EvaluateHealthEvidenceForAssignment(
            record,blobs.Where(_ => blobs.Length==1)
                .Select(b => new HealthEvidence(
                    identity.AgencyId,caseId,b,b,true,true)),
            activeOwner is null
                ? eligibleOwners
                : new[] { activeOwner });

        var followups = await db.Tasks.AsNoTracking()
            .Where(t => t.CaseId == caseId &&
                        t.Kind == "obtain_signed_health_evidence")
            .OrderBy(t => t.DueAt)
            .Select(t => new {
                t.Id,t.OwnerId,t.Kind,t.Status,t.DueAt,t.DeadlineBasis
            }).ToArrayAsync(ct);

        var followupHistory = followups.Select(t => new
        {
            t.Id,t.OwnerId,t.Kind,t.Status,t.DueAt,t.DeadlineBasis,
            ownerCurrentlyEligible = eligibleOwners.Contains(
                t.OwnerId,StringComparer.Ordinal)
        }).ToArray();

        var completion = persistedAssignment is not null &&
            blobs.Length==1
            ? await ReadEvaluationCompletionAsync(
                db,caseId,null,persistedAssignment.Id,blobs[0],ct)
            : null;

        var ifspReviews = await ReadIfspReviewProjectionAsync(
            db, caseId, now, ct);

        var responsibility = new
        {
            status = !decision.Blocked
                ? "not_required"
                : activeOwner is not null
                    ? "resolved"
                    : (eligibleOwners.Length switch
                    {
                        0 => "unassigned",
                        1 => "resolved",
                        _ => "ambiguous"
                    }),
            ownerId = decision.FollowupOwnerId,
            assignmentVersion = persistedAssignment?.Version ?? 0,
            persistedOwnerId = persistedAssignment?.OwnerId,
            persistedOwnerCurrentlyEligible = activeOwner is not null,
            legacyTaskId = persistedAssignment?.LegacyTaskId,
            assignedPacketDueDate = persistedAssignment?.PacketDueDate,
            canClaim = pathway.MdeCollectionAllowed && row.Status=="open" &&
                activeOwner is null &&
                completion is null &&
                (decision.Blocked || persistedAssignment is not null) &&
                eligibleOwners.Contains(
                    identity.ActorId,StringComparer.Ordinal),
            canComplete = pathway.MdeCollectionAllowed && row.Status=="open" &&
                activeOwner==identity.ActorId &&
                blobs.Length==1 &&
                completion is null,
            completion,
            // Completion is current only while its exact source
            // remains independently verified and applicable.
            hasOpenTask = persistedAssignment is not null &&
                completion is null
        };

        ConsentHistoryItem[] consents = [];

        if (consentAccess)
        {
            var rows = await db.Set<ConsentRow>().AsNoTracking()
                .Where(c => c.CaseId == caseId && c.CreatedAt <= now)
                .ToListAsync(ct);

            consents = await ProjectConsentsAsync(db,identity,rows,"evaluator",ct);
        }

        var agency = await db.Agencies.AsNoTracking().SingleAsync(ct);

        var requirements = new[]
        {
            (Id:"01", Label:"Submission checklist",
                Kind:"mde_submission_checklist"),
            (Id:"02", Label:"Signed evaluation consent",
                Kind:"mde_signed_evaluation_consent"),
            (Id:"03", Label:"EI-Hub summary report",
                Kind:"mde_eihub_summary"),
            (Id:"04", Label:"Health assessment",
                Kind:"signed_health_evidence"),
            (Id:"05", Label:"MDE report",
                Kind:"mde_report"),
            (Id:"06", Label:"MDE summary",
                Kind:"mde_summary")
        };

        var checklist = new List<EvaluationChecklistItem>();

        foreach (var item in requirements)
        {
            if (item.Kind=="mde_signed_evaluation_consent"
                && !consentAccess)
            {
                checklist.Add(new EvaluationChecklistItem(
                    item.Id,item.Label,item.Kind,"restricted",[]));

                continue;
            }

            var sources = item.Kind=="signed_health_evidence"
                ? blobs
                : await ReadStageEvidenceAsync(
                    db,identity,caseId,item.Kind,now,null,ct);

            var status = sources.Length switch
            {
                0 => "not_verified",
                1 => "verified",
                _ => "review_required"
            };

            checklist.Add(new EvaluationChecklistItem(
                item.Id,item.Label,item.Kind,status,
                sources.Order(StringComparer.Ordinal).ToArray()));
        }

        var packetDeadline = await ReadEvaluationPacketDeadlineAsync(
            db,row,now,ct);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            agency.IanaTz);

        var today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now,zone).DateTime);

        var packetOverdue = packetDeadline is not null
            && today>packetDeadline.Due;

        var packetHistoryJson = await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'id',p.id,
                'kind',p.kind,
                'blobId',p.blob_id,
                'previousId',p.previous_id,
                'submittedBy',p.submitted_by,
                'receivedAt',p.created_at,
                'reviewerId',r.reviewer_id,
                'reviewedAt',r.created_at,
                'decision',r.decision,
                'reason',r.reason,
                'superseded',EXISTS (
                    SELECT 1 FROM mde_packet_intake successor
                    WHERE successor.agency_id=p.agency_id
                      AND successor.previous_id=p.id
                      AND successor.created_at<={now}
                )
            )::text AS "Value"
            FROM mde_packet_intake p
            LEFT JOIN mde_packet_review r
              ON r.agency_id=p.agency_id
             AND r.intake_id=p.id
             AND r.created_at<={now}
            WHERE p.agency_id={identity.AgencyId}
              AND p.case_id={caseId}
              AND p.created_at<={now}
              AND (
                {consentAccess}
                OR p.kind NOT IN (
                    'mde_signed_evaluation_consent',
                    'mde_telehealth_consent',
                    'mde_family_assessment',
                    'screening_consent')
              )
            """).ToListAsync(ct);

        var packetHistory=packetHistoryJson.Select(json =>
            JsonSerializer.Deserialize<JsonElement>(json)
        ).ToArray();

        var baseItemsVerified = pathway.MdeCollectionAllowed && checklist.All(
            item=>item.Status=="verified");

        var conditionalItems = await ReadConditionalPacketAsync(
            db,identity,caseId,now,consentAccess,
            checklist.Single(item => item.Id=="01").SourceBlobIds,
            ct);

        var conditionalRequirementsResolved = pathway.MdeCollectionAllowed && conditionalItems.All(
            item => item.Status is "verified" or "not_applicable");

        var familyChoice = await ReadEvaluationFamilyChoiceAsync(
            db,identity,caseId,now,
            conditionalItems.FirstOrDefault(item => item.Kind=="mde_family_assessment")
                ?? new ConditionalPacketItem("family","Family-directed assessment","mde_family_assessment","not_required",0,null,null,null,null,null,[]),
            consentAccess,ct);

        var team=await ReadEvaluationTeamAsync(db,identity,caseId,now,ct);

        var access=await ReadEvaluationAccessAsync(db,identity,caseId,now,team,ct);

        var domainEvidence=consentAccess
            ? await ReadEvaluationDomainEvidenceAsync(db,identity,caseId,now,ct)
            : EvaluationDomains.Select(domain => new EvaluationDomainReview(
                domain,"not_assessed",null,null,null,null,null)).ToArray();

        var domainReviewReady=consentAccess && domainEvidence.All(
            item=>item.Disposition=="verified" && item.ReportDocumentId is not null);

        var sourceEvidence=consentAccess
            ? await ReadEvaluationSourceEvidenceAsync(db,identity,caseId,now,ct)
            : EvaluationSourceKinds.Select(kind => new EvaluationSourceReview(
                kind,"not_assessed","",EmptyEvaluationSourceDetail(),
                null,null,null,null)).ToArray();

        var sourceEvidenceReady=consentAccess && sourceEvidence.All(
            item=>item.Disposition=="verified" && item.ReportDocumentId is not null);

        var teamConclusion=consentAccess
            ? await ReadEvaluationConclusionAsync(db,identity,caseId,now,ct)
            : null;

        var packetReceipt=consentAccess
            ? await ReadEvaluationPacketReceiptAsync(db,identity,caseId,now,ct)
            : null;

        var packetHolds = new (bool Held,string Code)[]
        {
            (pathway.Status!="mde","pathway_review"),
            (packetDeadline is null,"packet_deadline_policy"),
            (!team.Ready,"team_review"),
            (!access.Ready,"access_review"),
            (!consentAccess,"consent_access"),
            (consentAccess && !domainReviewReady,"domain_review"),
            (!baseItemsVerified,"packet_documents"),
            (!conditionalRequirementsResolved,"conditional_documents"),
            (!familyChoice.Ready,"family_choice"),
            (responsibility.hasOpenTask,"health_followup")
        }.Where(hold=>hold.Held).Select(hold=>hold.Code).ToArray();

        var packetReadyForReview = row.Status=="open" && packetHolds.Length==0;

        var audited = new {
            caseId,consentAccess,pathway,team,access,responsibility,followupHistory,
            checklist=checklist.Select(item=>new {
                item.Id,item.Status,item.SourceBlobIds
            }),
            packetHistory,conditionalItems,familyChoice,
            domainEvidence,domainReviewReady,sourceEvidence,sourceEvidenceReady,teamConclusion,packetReceipt,
            conditionalRequirementsResolved,
            packetReadyForReview
        };

        var view = new {
            caseId,knownAt=now,timeZone=agency.IanaTz,
            referralDate=row.ReferralDate,decision,consentAccess,consents,pathway,team,access,
            packetChecklist=pathway.MdeCollectionAllowed ? checklist.ToArray() : Array.Empty<EvaluationChecklistItem>(),
            packetHistory,
            baseItemsVerified,
            conditionalItems=pathway.MdeCollectionAllowed ? conditionalItems : Array.Empty<ConditionalPacketItem>(),
            familyAssessmentChoice=familyChoice,
            evaluationDomainEvidence=domainEvidence,
            evaluationDomainReviewReady=domainReviewReady,
            evaluationSourceEvidence=sourceEvidence,
            evaluationSourceEvidenceReady=sourceEvidenceReady,
            evaluationTeamConclusion=teamConclusion,
            evaluationPacketReceipt=packetReceipt,
            conditionalRequirementsResolved,
            packetReadyForReview,
            packetHolds,
            packetDeadline,
            packetOverdue,
            packetReviewRequired=true,
            ifspReviews,
            submissionAuthorized=false,
            verifiedEvidence=blobs.Select(b => new {
                sourceBlobId=b,kind="signed_health_evidence"
            }).ToArray(),
            responsibility,
            followups = followupHistory
        };

        return new(view,audited,packetHolds,packetDeadline?.Due,packetOverdue,
            responsibility.hasOpenTask ? activeOwner : null);
    }

    private static Task<string[]> ReadEligibleEvaluationOwnersAsync(
        EiscDbContext db,string agencyId,string caseId,
        DateTimeOffset now,CancellationToken ct) =>
        db.Assignments.AsNoTracking()
            .Where(a =>
                a.AgencyId == agencyId &&
                a.CaseId == caseId &&
                a.Role == "evaluator" &&
                a.Scope == "evaluation" &&
                a.CreatedAt <= now &&
                a.Start <= now &&
                (a.End == null || a.End > now) &&
                db.UserAccounts.Any(u =>
                    u.AgencyId == agencyId &&
                    u.Id == a.AgencyUserId &&
                    u.CreatedAt <= now &&
                    u.DisabledAt == null &&
                    u.Argon2Hash != null &&
                    u.TotpSecret != null &&
                    u.Roles.Contains("evaluator")))
            .Select(a => a.AgencyUserId)
            .Distinct()
            .ToArrayAsync(ct);

    private static async Task<DeadlineResult?>
        ReadEvaluationPacketDeadlineAsync(
            EiscDbContext db,CaseRow row,
            DateTimeOffset now,CancellationToken ct)
    {
        var referralDate = row.ReferralDate;
        var policyKnownAt = await ReferralClockKnownAtAsync(db, row.Id, row.CreatedAt, now, ct);
        var policyIds = await db.PolicyRules.AsNoTracking()
            .Where(p => p.Activity == "mde_packet"
                && p.EffectiveFrom <= referralDate
                && (p.EffectiveTo == null
                    || p.EffectiveTo >= referralDate)
                && p.CreatedAt <= policyKnownAt)
            .Select(p => p.Id).Distinct().ToArrayAsync(ct);

        if (policyIds.Length != 1)
            return null;

        var policy = await LoadStagePolicyAsync(
            db,"mde_packet",referralDate,policyKnownAt,ct);

        return CalendarRules.Evaluate(
            referralDate,referralDate,policy);
    }
}
