using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

/// <summary>Kind is what the person who files it thinks it is. The review decides.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DocumentFiling(string? Id, string? Kind, string? Label, DateOnly? ReceivedOn, string? RequestId);

/// <summary>State is the version of the document that the reviewer saw.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DocumentDecision(string? Id, string? State, string? Decision, string? Kind, string? RequestId, string? Finding);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DocumentRequestBody(string? Id, string? Kind, string? Label, string? Recipient, DateOnly? RequestedOn);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DocumentRequestStep(string? Step, DateOnly? OccurredOn, string? Reason);

/// <summary>The address of a stored original.</summary>
public sealed record DocumentFile(string Sha256, long LengthBytes, string MediaType);

public sealed partial class ScopedEventRepository
{
    private static readonly string[] DocumentConflicts =
    [
        "inspection_reused", "inspection_delivered", "inspection_export_required",
        "legal_hold_reused", "legal_hold_in_place", "legal_hold_lifted", "records_request_reused", "amendment_decided",
        "disposal_reused", "disposal_case_open", "disposal_legal_hold", "disposal_retention_running", "disposal_approved",
        "disposal_disposed", "disposal_same_person", "disposal_shared_records", "disposal_register_unavailable",
        "exposure_reused", "exposure_closed", "exposure_receipt_recorded", "exposure_unreported",
        "document_save_reused", "document_case_closed", "document_already_filed", "document_integrity_blocked",
        "document_received_too_early", "document_changed", "document_not_opened", "document_kind_mismatch",
        "document_request_not_sent", "document_request_withdrawn", "document_request_completed",
        "document_request_answered", "document_step_recorded",
        "evidence_changed", "evidence_unavailable", "evidence_document_unverified", "evidence_document_kind",
        "evidence_time", "evidence_registered", "evidence_original_rejected", "evidence_health_source",
        "evidence_correction_ineligible", "evidence_receipt_mismatch", "evidence_receipt_used", "evidence_signing_policy",
        "evidence_consent_scope", "person_not_found", "person_ambiguous", "authority_document_person",
        "referral_save_reused", "referral_changed", "referral_not_opened", "referral_admitted", "referral_already_verified",
        "referral_undecided_match", "referral_match_undecided", "referral_identity_conflict",
        "name_save_reused", "name_pending", "name_document_unverified", "name_decided", "name_changed", "name_of_another_child",
        "family_save_reused", "family_changed", "family_date_order",
        "assignment_save_reused", "assignment_checked", "assignment_facts_changed", "assignment_incomplete",
        "plan_save_reused", "plan_exists", "plan_pending", "plan_document_unverified", "plan_authorization_used", "plan_decided",
        "authorization_document_unverified", "authorization_exists", "authorization_pending", "consent_save_reused", "consent_pending",
        "consent_document_unverified", "consent_signer_unverified", "consent_refused", "consent_current", "consent_withdrawn", "consent_decided",
        "offer_save_reused", "offer_plan_exists", "offer_ended",
        "packet_file_known", "packet_current_exists", "packet_verified_elsewhere", "packet_not_replaceable", "packet_decided",
        "packet_replaced", "packet_requirement_changed", "packet_checklist_unverified", "packet_checklist_unopened",
        "finding_recorded", "finding_member_ineligible", "finding_team_incomplete", "finding_team_missing",
        "finding_access_incomplete", "finding_document_changed",
        "visit_id_reused", "visit_evaluator_ineligible", "visit_outcome_recorded", "visit_not_started", "report_details_recorded",
        "submission_report_not_ready", "submission_out_of_order", "submission_event_recorded", "delivery_recorded",
        "change_request_reused", "change_request_open", "change_no_plan", "change_step_recorded", "change_out_of_order",
        "change_not_approved", "change_official_reused", "change_official_open", "change_review_reused", "change_reviewed",
        "change_documents_not_opened", "change_consent_missing", "change_not_yet_effective", "change_plan_moved",
        "review_not_booked", "review_step_reused", "review_step_recorded", "report_reused", "report_received", "follow_up_reused",
        "supplemental_event_reused", "supplemental_event_recorded", "supplemental_not_authorized", "supplemental_no_appointment",
        "supplemental_authorization_reused", "supplemental_authorization_open",
        "start_status_reused", "start_status_recorded", "start_status_no_draft", "start_status_no_first_visit", "leave_reused",
        "missed_visit_reused", "missed_visit_recorded", "make_up_recorded", "resumption_reused", "delivered_visit_reused", "visit_provider_discipline",
        "session_note_used", "delivered_visit_overlaps", "caregiver_log_recorded", "caregiver_log_used", "delivered_visit_voided",
        "transition_notice_reused", "transition_objection_reused", "transition_already_notified",
        "transition_step_reused", "transition_needs_eligibility", "transition_needs_placement",
        "transition_permission_reused", "transition_transfer_reused", "transition_receipt_reused", "transition_needs_forms_permission",
        "transition_needs_report_permission", "transition_document_delivered", "transition_receipt_not_sent",
        "closing_fact_reused", "closing_reason_ineligible", "closing_needs_ineligible_finding", "closing_needs_reason", "closing_needs_signed_form"
    ];

    public Task<string> ReadDocumentsAsync(RepositoryIdentity identity, string caseId, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_document_list({identity.ActorId},{caseId})::text AS \"Value\"", ct);

    public Task<string> ReadDocumentCasesAsync(RepositoryIdentity identity, CancellationToken ct = default) =>
        DocumentAsync(identity, $"SELECT eisc_document_cases({identity.ActorId})::text AS \"Value\"", ct);

    /// <summary>
    /// The store action runs after the database accepted the document and
    /// before that is final, so a refused document is never stored.
    /// </summary>
    public Task<string> FileDocumentAsync(RepositoryIdentity identity, string caseId, DocumentFiling filing,
        DocumentFile file, Func<CancellationToken, Task> store, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filing);
        NpgsqlParameter kind = OptionalText("kind", filing.Kind), received = OptionalDay("received", filing.ReceivedOn),
            request = OptionalText("request", filing.RequestId);
        return DocumentAsync(identity, $"""
            SELECT eisc_document_file({identity.ActorId},{caseId},{filing.Id ?? ""},{kind},{filing.Label ?? ""},{received},
                {request},{file.Sha256},{file.LengthBytes},{file.MediaType})::text AS "Value"
            """, ct, (_, token) => store(token));
    }

    /// <summary>Records the opening only when the fetch action returned the stored file.</summary>
    public Task<(DocumentFile File, byte[] Bytes)> OpenDocumentAsync(RepositoryIdentity identity, string caseId,
        string documentId, Func<DocumentFile, CancellationToken, Task<byte[]>> fetch, CancellationToken ct = default) =>
        OpenOriginalAsync(identity,
            $"SELECT eisc_document_open({identity.ActorId},{caseId},{documentId})::text AS \"Value\"", fetch, ct);

    private async Task<(DocumentFile File, byte[] Bytes)> OpenOriginalAsync(RepositoryIdentity identity, FormattableString query,
        Func<DocumentFile, CancellationToken, Task<byte[]>> fetch, CancellationToken ct)
    {
        DocumentFile? file = null;
        byte[] bytes = [];
        await DocumentAsync(identity, query, ct,
            async (json, token) =>
            {
                file = JsonSerializer.Deserialize<DocumentFile>(json, JsonSerializerOptions.Web)!;
                bytes = await fetch(file, token);
            });
        return (file!, bytes);
    }

    public Task<string> DecideDocumentAsync(RepositoryIdentity identity, string caseId, string documentId,
        DocumentDecision decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        NpgsqlParameter kind = OptionalText("kind", decision.Kind), request = OptionalText("request", decision.RequestId);
        return DocumentAsync(identity, $"""
            SELECT eisc_document_decide({identity.ActorId},{caseId},{documentId},{decision.Id ?? ""},{decision.State ?? ""},
                {decision.Decision ?? ""},{kind},{request},{decision.Finding ?? ""})::text AS "Value"
            """, ct);
    }

    public Task<string> RequestDocumentAsync(RepositoryIdentity identity, string caseId, DocumentRequestBody body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var requested = OptionalDay("requested", body.RequestedOn);
        return DocumentAsync(identity, $"""
            SELECT eisc_document_request_add({identity.ActorId},{caseId},{body.Id ?? ""},{body.Kind ?? ""},{body.Label ?? ""},
                {body.Recipient ?? ""},{requested})::text AS "Value"
            """, ct);
    }

    public Task<string> RecordDocumentStepAsync(RepositoryIdentity identity, string caseId, string requestId,
        DocumentRequestStep step, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        NpgsqlParameter occurred = OptionalDay("occurred", step.OccurredOn), reason = OptionalText("reason", step.Reason);
        return DocumentAsync(identity, $"""
            SELECT eisc_document_request_record({identity.ActorId},{caseId},{requestId},{step.Step ?? ""},
                {occurred},{reason})::text AS "Value"
            """, ct);
    }

    private static NpgsqlParameter OptionalText(string name, string? value) =>
        new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };

    private static NpgsqlParameter OptionalDay(string name, DateOnly? value) =>
        new(name, NpgsqlDbType.Date) { Value = (object?)value ?? DBNull.Value };

    // The database functions check the actor, compare people and audit each change.
    private async Task<string> DocumentAsync(RepositoryIdentity identity, FormattableString query, CancellationToken ct,
        Func<string, CancellationToken, Task>? beforeCommit = null)
    {
        await using var db = Open(identity, identity.Purpose);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db, ct);
        try
        {
            var json = await db.Database.SqlQuery<string>(query).SingleAsync(ct);
            if (beforeCommit is not null) await beforeCommit(json, ct);
            await tx.CommitAsync(ct);
            return json;
        }
        catch (PostgresException e) when (e.SqlState == "42501")
        {
            throw new UnauthorizedAccessException("Case document access denied.");
        }
        catch (PostgresException e) when (e.SqlState == "22023")
        {
            throw new ArgumentException("Invalid document request.");
        }
        catch (PostgresException e) when (e.SqlState == "23514" && DocumentConflicts.Contains(e.MessageText))
        {
            throw new OperationConflictException(e.MessageText, "Document refused.");
        }
    }
}
