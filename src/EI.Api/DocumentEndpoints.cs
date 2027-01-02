using System.Text.Json;
using System.Text.Json.Nodes;
using EI.Agents;
using EI.Blobs;
using EI.Data;
using Microsoft.AspNetCore.Http.Features;

namespace EI.Api;

internal static class DocumentEndpoints
{
    private const string Case = "/api/workspace/cases/{caseId}";
    private const string Referrals = "/api/workspace/referrals";

    // The largest document, and room for the few fields that are sent with it.
    private const long MaximumUpload = LocalBlobStore.MaximumBytes + 64 * 1024;

    private static readonly JsonSerializerOptions FilingJson = new(JsonSerializerDefaults.Web);

    /// The only addresses that accept a form with a file. All others accept only JSON.
    internal static bool AcceptsForm(HttpRequest request) =>
        request.Path.Value?.Split('/') is ["", "api", "workspace", "cases", { Length: > 0 }, "documents"]
            or ["", "api", "workspace", "cases", { Length: > 0 }, "packet", "documents"]
            or ["", "api", "workspace", "referrals"] &&
        request.HasFormContentType;

    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository, WindowsFileBlobStore? blobs)
    {
        async Task<CallContext?> Authenticate(HttpContext http, string? csrf, bool mutation, ToolPurpose first)
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            // Evaluators and coordinators enter, supervisors review. The first role that the person holds is used.
            foreach (var purpose in new[] { first, ToolPurpose.Coordination }.Distinct())
            {
                try
                {
                    return await authenticator.TryAuthenticateAsync(token, csrf, mutation, purpose, http.RequestAborted);
                }
                catch (UnauthorizedAccessException) { /* Not this role. */ }
            }
            return await authenticator.TryAuthenticateAsync(token, csrf, mutation, ToolPurpose.Audit, http.RequestAborted);
        }

        async Task<IResult> Run(HttpContext http, bool mutation,
            Func<RepositoryIdentity, CancellationToken, Task<IResult>> action, ToolPurpose first = ToolPurpose.Coordination)
        {
            try
            {
                var context = await Authenticate(http, mutation ? BrowserRequestBoundary.ReadCsrfHeader(http) : null, mutation, first);
                if (context is null)
                    return mutation && await Authenticate(http, null, false, first) is not null
                        ? Results.StatusCode(403) : Results.Unauthorized();
                var purpose = context.Purpose switch
                {
                    ToolPurpose.Audit => "audit",
                    ToolPurpose.Evaluation => "evaluation",
                    _ => "coordination"
                };
                return await action(new(context.AgencyId, context.ActorId, purpose), http.RequestAborted);
            }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_document_request" }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
            catch (Exception e) when (e is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
            {
                return Results.Conflict(new { code = "document_integrity_blocked" });
            }
        }

        static async Task<IResult> Json(Task<string> json) => Results.Content(await json, "application/json");

        async Task<IResult> File<T>(HttpContext http, Func<Task> authorize,
            Func<T, DocumentFile, Func<CancellationToken, Task>, Task<string>> save, CancellationToken ct) where T : class
        {
            if (blobs is null) return Results.Conflict(new { code = "document_storage_unavailable" });
            // Checked before the file is read, so nobody else can make EISC hold one.
            await authorize();

            var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = MaximumUpload;
            T? filing;
            byte[] bytes;
            string media;
            try
            {
                // The file stays in memory. It never reaches a temporary folder.
                var form = await http.Request.ReadFormAsync(new FormOptions
                {
                    MemoryBufferThreshold = (int)MaximumUpload, MultipartBodyLengthLimit = MaximumUpload, ValueCountLimit = 2
                }, ct);
                if (form.Files is not [{ Name: "file" } file] || form["details"] is not [{ } details])
                    return Results.BadRequest(new { code = "invalid_document_request" });
                if (file.Length > LocalBlobStore.MaximumBytes) return TooLarge();
                try { filing = JsonSerializer.Deserialize<T>(details, FilingJson); }
                catch (JsonException) { return Results.BadRequest(new { code = "invalid_document_request" }); }
                await using var source = file.OpenReadStream();
                bytes = new byte[file.Length];
                await source.ReadExactlyAsync(bytes, ct);
                media = DocumentMedia.Detect(bytes);
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge) { return TooLarge(); }
            catch (InvalidDataException) { return Results.BadRequest(new { code = "document_type_unsupported" }); }

            var address = LocalBlobStore.Describe("originals", bytes);
            return await Json(save(filing ?? throw new ArgumentException("Details required."),
                new(address.Sha256, address.LengthBytes, media), token => blobs.PutAsync("originals", bytes, media, token)));
        }

        async Task<IResult> Original(string name, string id,
            Func<Func<DocumentFile, CancellationToken, Task<byte[]>>, Task<(DocumentFile File, byte[] Bytes)>> open)
        {
            if (blobs is null) return Results.Conflict(new { code = "document_storage_unavailable" });
            var (file, bytes) = await open((address, token) =>
                blobs.FetchVerifiedAsync(new("originals", address.Sha256, address.LengthBytes), token));
            return Results.File(bytes, file.MediaType, $"EISC-{name}-{id[..12]}{DocumentMedia.Extension(file.MediaType)}");
        }

        static IResult TooLarge() => Results.Json(new { code = "document_too_large" }, statusCode: 413);

        app.MapGet("/api/workspace/documents/cases", (Delegate)((HttpContext http) =>
            Run(http, false, (identity, ct) => Json(repository.ReadDocumentCasesAsync(identity, ct)))));

        app.MapGet(Case + "/documents", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadDocumentsAsync(identity, caseId, ct))));

        app.MapPost(Case + "/documents", (HttpContext http, string caseId) =>
            Run(http, true, (identity, ct) => File<DocumentFiling>(http, () => repository.ReadDocumentsAsync(identity, caseId, ct),
                (filing, file, store) => repository.FileDocumentAsync(identity, caseId, filing, file, store, ct), ct)));

        app.MapGet(Case + "/documents/{documentId}/original", (HttpContext http, string caseId, string documentId) =>
            Run(http, false, (identity, ct) => Original("document", documentId,
                fetch => repository.OpenDocumentAsync(identity, caseId, documentId, fetch, ct))));

        app.MapPost(Case + "/documents/{documentId}/reviews",
            (HttpContext http, string caseId, string documentId, DocumentDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecideDocumentAsync(identity, caseId, documentId, body, ct))));

        app.MapGet(Case + "/packet", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadPacketAsync(identity, caseId, ct)), ToolPurpose.Evaluation));

        app.MapPost(Case + "/packet/documents", (HttpContext http, string caseId) =>
            Run(http, true, (identity, ct) => File<PacketFiling>(http, () => repository.ReadPacketAsync(identity, caseId, ct),
                (filing, file, store) => repository.FilePacketDocumentAsync(identity, caseId, filing, file, store, ct), ct),
                ToolPurpose.Evaluation));

        app.MapGet(Case + "/packet/documents/{documentId}/original", (HttpContext http, string caseId, string documentId) =>
            Run(http, false, (identity, ct) => Original("packet", documentId,
                fetch => repository.OpenPacketDocumentAsync(identity, caseId, documentId, fetch, ct)), ToolPurpose.Evaluation));

        app.MapPost(Case + "/packet/documents/{documentId}/reviews",
            (HttpContext http, string caseId, string documentId, PacketDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecidePacketDocumentAsync(identity, caseId, documentId, body, ct)),
                    ToolPurpose.Evaluation));

        app.MapPost(Case + "/packet/requirements", (HttpContext http, string caseId, PacketRequirement body) =>
            Run(http, true, (identity, ct) => Json(repository.RequirePacketDocumentAsync(identity, caseId, body, ct)),
                ToolPurpose.Evaluation));

        void MapFinding<T>(string path) where T : class, IEvaluationFinding =>
            app.MapPost(Case + "/findings/" + path, (HttpContext http, string caseId, T body) =>
                Run(http, true, (identity, ct) => Json(repository.RecordFindingAsync(identity, caseId, body, ct)), ToolPurpose.Evaluation));

        // Visits and report details. A coordinator plans and cancels visits too.
        app.MapGet(Case + "/visits", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadVisitsAsync(identity, caseId, ct)), ToolPurpose.Evaluation));
        app.MapPost(Case + "/visits", (HttpContext http, string caseId, VisitPlan body) =>
            Run(http, true, (identity, ct) => Json(repository.PlanVisitAsync(identity, caseId, body, ct)), ToolPurpose.Evaluation));
        app.MapPost(Case + "/visits/report-details", (HttpContext http, string caseId, ReportDetails body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordReportDetailsAsync(identity, caseId, body, ct)), ToolPurpose.Evaluation));
        app.MapPost(Case + "/visits/{visitId}/cancel", (HttpContext http, string caseId, string visitId, VisitCancellation body) =>
            Run(http, true, (identity, ct) => Json(repository.CancelVisitAsync(identity, caseId, visitId, body, ct)), ToolPurpose.Evaluation));
        app.MapPost(Case + "/visits/{visitId}/complete", (HttpContext http, string caseId, string visitId, VisitCompletion body) =>
            Run(http, true, (identity, ct) => Json(repository.CompleteVisitAsync(identity, caseId, visitId, body, ct)), ToolPurpose.Evaluation));

        // From submission to the parent. Whoever files the packet records it, and a supervisor reads it.
        app.MapGet(Case + "/submission", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadSubmissionAsync(identity, caseId, ct)), ToolPurpose.Evaluation));
        app.MapPost(Case + "/submission/events", (HttpContext http, string caseId, SubmissionEvent body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordSubmissionEventAsync(identity, caseId, body, ct)), ToolPurpose.Evaluation));
        app.MapPost(Case + "/submission/delivery", (HttpContext http, string caseId, ReportDelivery body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordReportDeliveryAsync(identity, caseId, body, ct)), ToolPurpose.Evaluation));

        app.MapGet(Case + "/findings", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadFindingsAsync(identity, caseId, ct)), ToolPurpose.Evaluation));
        MapFinding<TeamFinding>("team");
        MapFinding<AccessFinding>("access");
        MapFinding<FamilyChoiceFinding>("family-choice");
        MapFinding<DomainFindings>("domains");
        MapFinding<SourceFindings>("sources");
        MapFinding<ConclusionFinding>("conclusion");

        app.MapGet(Case + "/evidence", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadEvidenceAsync(identity, caseId, ct))));

        app.MapGet(Case + "/evidence/{area}/{subject}", (HttpContext http, string caseId, string area, string subject, string? detail) =>
            Run(http, false, (identity, ct) => Json(repository.ReadEvidenceTargetAsync(identity, caseId, area, subject, detail, ct))));

        app.MapPost(Case + "/evidence/people", (HttpContext http, string caseId, DocumentPerson body) =>
            Run(http, true, (identity, ct) => Json(repository.NameDocumentPersonAsync(identity, caseId, body, ct))));

        app.MapGet(Case + "/evidence/decision-makers/{person}",
            (HttpContext http, string caseId, string person, string? service, string? purpose) =>
                Run(http, false, (identity, ct) => Json(repository.ReadAuthorityTargetAsync(identity, caseId, person, service ?? "", purpose ?? "", ct))));

        app.MapPost(Case + "/evidence/decision-makers/{person}/reviews",
            (HttpContext http, string caseId, string person, AuthorityDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecideAuthorityAsync(identity, caseId, person, body, ct))));

        app.MapPost(Case + "/evidence/{area}/{subject}/reviews",
            (HttpContext http, string caseId, string area, string subject, EvidenceDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecideEvidenceAsync(identity, caseId, area, subject, body, ct))));

        app.MapGet(Case + "/family", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadFamilyAsync(identity, caseId, ct))));

        app.MapPost(Case + "/family/records", (HttpContext http, string caseId, FamilyEntry body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordFamilyAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/family/assignment-checks", (HttpContext http, string caseId, AssignmentCheckEntry body) =>
            Run(http, true, (identity, ct) => Json(repository.CheckAssignmentAsync(identity, caseId, body, ct))));

        app.MapGet("/api/workspace/supervision/assignment-checks", (Delegate)((HttpContext http) =>
            Run(http, false, (identity, ct) => Json(repository.ReadAssignmentChecksAsync(identity, ct)))));

        app.MapGet(Case + "/plan", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadPlanEntriesAsync(identity, caseId, ct))));

        app.MapPost(Case + "/plan/entries", (HttpContext http, string caseId, SignedPlan body) =>
            Run(http, true, (identity, ct) => Json(repository.EnterPlanAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/plan/entries/{entryId}/reviews",
            (HttpContext http, string caseId, string entryId, PlanDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecidePlanAsync(identity, caseId, entryId, body, ct))));

        app.MapPost(Case + "/plan/offers", (HttpContext http, string caseId, EarlyOffer body) =>
            Run(http, true, (identity, ct) => Json(repository.EnterEarlyOfferAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/plan/offers/{offerId}/ends", (HttpContext http, string caseId, string offerId, EarlyOfferEnd body) =>
            Run(http, true, (identity, ct) => Json(repository.EndEarlyOfferAsync(identity, caseId, offerId, body, ct))));

        app.MapPost(Case + "/plan/authorizations", (HttpContext http, string caseId, LateAuthorization body) =>
            Run(http, true, (identity, ct) => Json(repository.EnterAuthorizationAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/plan/authorizations/{entryId}/reviews",
            (HttpContext http, string caseId, string entryId, PlanDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecideAuthorizationAsync(identity, caseId, entryId, body, ct))));

        // Reviews of the plan, progress reports and what was done after a withdrawn consent.
        app.MapGet(Case + "/service-visits", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadServiceVisitsAsync(identity, caseId, ct))));
        app.MapPost(Case + "/service-visits/start-status", (HttpContext http, string caseId, ServiceStartStatus body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordServiceStartStatusAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/service-visits/leave", (HttpContext http, string caseId, ProviderLeave body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordProviderLeaveAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/service-visits/missed", (HttpContext http, string caseId, MissedVisit body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordMissedVisitAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/service-visits/missed/{missedId}/make-up", (HttpContext http, string caseId, string missedId, MakeUpVisit body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordMakeUpVisitAsync(identity, caseId, missedId, body, ct))));
        app.MapPost(Case + "/service-visits/delivered", (HttpContext http, string caseId, DeliveredVisit body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordDeliveredVisitAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/service-visits/delivered/{visitId}/caregiver-log", (HttpContext http, string caseId, string visitId, VisitCaregiverLog body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordVisitCaregiverLogAsync(identity, caseId, visitId, body, ct))));
        app.MapPost(Case + "/service-visits/delivered/{visitId}/withdrawal", (HttpContext http, string caseId, string visitId, VisitWithdrawal body) =>
            Run(http, true, (identity, ct) => Json(repository.WithdrawDeliveredVisitAsync(identity, caseId, visitId, body, ct))));
        app.MapPost(Case + "/service-visits/resumptions", (HttpContext http, string caseId, ServiceResumption body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordServiceResumptionAsync(identity, caseId, body, ct))));
        app.MapGet(Case + "/inspections", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadInspectionsAsync(identity, caseId, ct)), ToolPurpose.Audit));
        app.MapPost(Case + "/inspections", (HttpContext http, string caseId, JsonElement body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordInspectionAsync(identity, caseId, body, ct)), ToolPurpose.Audit));
        app.MapGet(Case + "/records", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadRecordsAsync(identity, caseId, ct)), ToolPurpose.Audit));
        app.MapPost(Case + "/records/holds", (HttpContext http, string caseId, JsonElement body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordHoldAsync(identity, caseId, body, ct)), ToolPurpose.Audit));
        app.MapPost(Case + "/records/requests", (HttpContext http, string caseId, JsonElement body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordRecordsRequestAsync(identity, caseId, body, ct)), ToolPurpose.Audit));
        // The register is written before the commit, so a disposal is never held without it. The files go after the
        // commit; the same request again removes any that remain.
        app.MapPost(Case + "/records/disposal", (HttpContext http, string caseId, JsonElement body) =>
            Run(http, true, async (identity, ct) =>
            {
                if (blobs is null) return Results.Conflict(new { code = "disposal_register_unavailable" });
                var register = new DisposalRegister(blobs.Root);
                var json = await repository.CarryOutDisposalAsync(identity, caseId, body, async (answer, token) =>
                {
                    using var carried = JsonDocument.Parse(answer);
                    await register.AppendAsync(carried.RootElement.GetProperty("carriedOut"), token);
                }, ct);
                var page = JsonNode.Parse(json)!.AsObject();
                foreach (var file in page["carriedOut"]!["files"]!.AsArray())
                    blobs.Remove(file!["bucket"]!.GetValue<string>(), file["sha256"]!.GetValue<string>());
                page.Remove("carriedOut");
                return Results.Content(page.ToJsonString(), "application/json");
            }, ToolPurpose.Audit));
        app.MapGet("/api/workspace/exposures", (Delegate)((HttpContext http) =>
            Run(http, false, (identity, ct) => Json(repository.ReadExposuresAsync(identity, ct)), ToolPurpose.Audit)));
        app.MapGet("/api/workspace/exposures/{exposureId}", (HttpContext http, string exposureId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadExposureAsync(identity, exposureId, ct)), ToolPurpose.Audit));
        app.MapPost("/api/workspace/exposures", (HttpContext http, JsonElement body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordExposureAsync(identity, body, ct)), ToolPurpose.Audit));
        app.MapGet("/api/workspace/inspections", (Func<HttpContext, Task<IResult>>)(http =>
            Run(http, false, (identity, ct) => Json(repository.ReadInspectionQueueAsync(identity, ct)), ToolPurpose.Audit)));
        app.MapGet(Case + "/transition", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadTransitionAsync(identity, caseId, ct))));
        app.MapPost(Case + "/transition/notices", (HttpContext http, string caseId, TransitionNoticeGiven body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordTransitionNoticeAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/transition/objections", (HttpContext http, string caseId, TransitionObjection body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordTransitionObjectionAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/transition/permissions", (HttpContext http, string caseId, TransitionPermission body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordTransitionPermissionAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/transition/transfers", (HttpContext http, string caseId, TransitionTransfer body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordTransitionTransferAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/transition/receipts", (HttpContext http, string caseId, TransitionReceipt body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordTransitionReceiptAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/transition/closing", (HttpContext http, string caseId, ClosingFact body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordClosingFactAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/transition/steps", (HttpContext http, string caseId, TransitionStep body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordTransitionStepAsync(identity, caseId, body, ct))));
        app.MapGet(Case + "/follow-up", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadPlanFollowUpAsync(identity, caseId, ct))));
        app.MapPost(Case + "/follow-up/reviews", (HttpContext http, string caseId, PlanReviewStep body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordPlanReviewAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/follow-up/reports", (HttpContext http, string caseId, ProgressReportRequest body) =>
            Run(http, true, (identity, ct) => Json(repository.AskProgressReportAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/follow-up/reports/{reportId}/receipt", (HttpContext http, string caseId, string reportId, ProgressReportReceipt body) =>
            Run(http, true, (identity, ct) => Json(repository.ReceiveProgressReportAsync(identity, caseId, reportId, body, ct))));
        app.MapPost(Case + "/follow-up/withdrawals/{consentId}",
            (HttpContext http, string caseId, string consentId, ConsentWithdrawalFollowUp body) =>
                Run(http, true, (identity, ct) => Json(repository.FollowUpWithdrawalAsync(identity, caseId, consentId, body, ct))));

        // Changes to the plan. The coordinator of the case records them, and a supervisor reads them.
        app.MapGet(Case + "/changes", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadPlanChangesAsync(identity, caseId, ct))));
        app.MapPost(Case + "/changes/requests", (HttpContext http, string caseId, PlanChangeRequest body) =>
            Run(http, true, (identity, ct) => Json(repository.RequestPlanChangeAsync(identity, caseId, body, ct))));
        app.MapPost(Case + "/changes/requests/{requestId}/steps", (HttpContext http, string caseId, string requestId, PlanChangeStep body) =>
            Run(http, true, (identity, ct) => Json(repository.RecordPlanChangeStepAsync(identity, caseId, requestId, body, ct))));

        app.MapPost(Case + "/changes/requests/{requestId}/official", (HttpContext http, string caseId, string requestId, OfficialPlanChange body) =>
            Run(http, true, (identity, ct) => Json(repository.EnterOfficialPlanChangeAsync(identity, caseId, requestId, body, ct))));
        app.MapPost(Case + "/changes/requests/{requestId}/official/review",
            (HttpContext http, string caseId, string requestId, OfficialPlanChangeReview body) =>
                Run(http, true, (identity, ct) => Json(repository.ReviewOfficialPlanChangeAsync(identity, caseId, requestId, body, ct))));
        app.MapPost(Case + "/changes/requests/{requestId}/official/effect",
            (HttpContext http, string caseId, string requestId, PlanChangeEffect body) =>
                Run(http, true, (identity, ct) => Json(repository.PutPlanChangeInEffectAsync(identity, caseId, requestId, ct))));
        app.MapPost(Case + "/changes/requests/{requestId}/supplemental/authorization",
            (HttpContext http, string caseId, string requestId, SupplementalAuthorization body) =>
                Run(http, true, (identity, ct) => Json(repository.EnterSupplementalAuthorizationAsync(identity, caseId, requestId, body, ct))));
        app.MapPost(Case + "/changes/requests/{requestId}/supplemental/authorization/review",
            (HttpContext http, string caseId, string requestId, OfficialPlanChangeReview body) =>
                Run(http, true, (identity, ct) => Json(repository.ReviewSupplementalAuthorizationAsync(identity, caseId, requestId, body, ct))));
        app.MapPost(Case + "/changes/requests/{requestId}/supplemental/events",
            (HttpContext http, string caseId, string requestId, SupplementalEvaluationEvent body) =>
                Run(http, true, (identity, ct) => Json(repository.RecordSupplementalEvaluationAsync(identity, caseId, requestId, body, ct))));

        app.MapGet(Case + "/consents", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadConsentEntriesAsync(identity, caseId, ct))));

        app.MapPost(Case + "/consents/entries", (HttpContext http, string caseId, SignedConsent body) =>
            Run(http, true, (identity, ct) => Json(repository.EnterConsentAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/consents/entries/{entryId}/reviews",
            (HttpContext http, string caseId, string entryId, PlanDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecideConsentAsync(identity, caseId, entryId, body, ct))));

        app.MapPost(Case + "/consents/refusals", (HttpContext http, string caseId, ConsentRefusal body) =>
            Run(http, true, (identity, ct) => Json(repository.RefuseConsentAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/consents/{consentId}/withdrawals",
            (HttpContext http, string caseId, string consentId, ConsentWithdrawal body) =>
                Run(http, true, (identity, ct) => Json(repository.WithdrawConsentAsync(identity, caseId, consentId, body, ct))));

        app.MapPost(Case + "/family/names", (HttpContext http, string caseId, NameCorrection body) =>
            Run(http, true, (identity, ct) => Json(repository.ProposeNameAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/family/names/{correctionId}/reviews",
            (HttpContext http, string caseId, string correctionId, NameDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecideNameAsync(identity, caseId, correctionId, body, ct))));

        app.MapGet(Referrals, (Delegate)((HttpContext http) =>
            Run(http, false, (identity, ct) => Json(repository.ReadReferralsAsync(identity, ct)))));

        app.MapPost(Referrals, (Delegate)((HttpContext http) =>
            Run(http, true, (identity, ct) => File<ReferralEntry>(http, () => repository.ReadReferralsAsync(identity, ct),
                (entry, file, store) => repository.EnterReferralAsync(identity, entry, file, store, ct), ct))));

        app.MapGet(Referrals + "/{referralId}/original", (HttpContext http, string referralId) =>
            Run(http, false, (identity, ct) => Original("referral", referralId,
                fetch => repository.OpenReferralAsync(identity, referralId, fetch, ct))));

        app.MapPost(Referrals + "/{referralId}/reviews", (HttpContext http, string referralId, ReferralDecision body) =>
            Run(http, true, (identity, ct) => Json(repository.DecideReferralAsync(identity, referralId, body, ct))));

        app.MapPost(Referrals + "/{referralId}/admission", (HttpContext http, string referralId) =>
            Run(http, true, (identity, ct) => Json(repository.AdmitEnteredReferralAsync(identity, referralId, ct))));

        app.MapPost(Case + "/document-requests", (HttpContext http, string caseId, DocumentRequestBody body) =>
            Run(http, true, (identity, ct) => Json(repository.RequestDocumentAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/document-requests/{requestId}/steps",
            (HttpContext http, string caseId, string requestId, DocumentRequestStep body) =>
                Run(http, true, (identity, ct) => Json(repository.RecordDocumentStepAsync(identity, caseId, requestId, body, ct))));
    }
}
