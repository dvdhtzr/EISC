using System.Text.Json;
using EI.Agents;
using EI.Blobs;
using EI.Data;
using Microsoft.AspNetCore.Http.Features;

namespace EI.Api;

internal static class DocumentEndpoints
{
    private const string Case = "/api/workspace/cases/{caseId}";

    // The largest document, and room for the few fields that are sent with it.
    private const long MaximumUpload = LocalBlobStore.MaximumBytes + 64 * 1024;

    private static readonly JsonSerializerOptions FilingJson = new(JsonSerializerDefaults.Web);

    /// The only address that accepts a form with a file. All others accept only JSON.
    internal static bool AcceptsForm(HttpRequest request) =>
        request.Path.Value?.Split('/') is ["", "api", "workspace", "cases", { Length: > 0 }, "documents"] &&
        request.HasFormContentType;

    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository, WindowsFileBlobStore? blobs)
    {
        async Task<CallContext?> Authenticate(HttpContext http, string? csrf, bool mutation)
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            try
            {
                return await authenticator.TryAuthenticateAsync(
                    token, csrf, mutation, ToolPurpose.Coordination, http.RequestAborted);
            }
            catch (UnauthorizedAccessException)
            {
                // Not a coordinator. Supervisors review.
                return await authenticator.TryAuthenticateAsync(
                    token, csrf, mutation, ToolPurpose.Audit, http.RequestAborted);
            }
        }

        async Task<IResult> Run(HttpContext http, bool mutation,
            Func<RepositoryIdentity, CancellationToken, Task<IResult>> action)
        {
            try
            {
                var context = await Authenticate(http, mutation ? BrowserRequestBoundary.ReadCsrfHeader(http) : null, mutation);
                if (context is null)
                    return mutation && await Authenticate(http, null, false) is not null
                        ? Results.StatusCode(403) : Results.Unauthorized();
                var purpose = context.Purpose == ToolPurpose.Audit ? "audit" : "coordination";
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

        async Task<IResult> File(HttpContext http, string caseId, RepositoryIdentity identity, CancellationToken ct)
        {
            if (blobs is null) return Results.Conflict(new { code = "document_storage_unavailable" });
            // Checked before the file is read, so nobody else can make EISC hold one.
            _ = await repository.ReadDocumentsAsync(identity, caseId, ct);

            var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = MaximumUpload;
            DocumentFiling? filing;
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
                try { filing = JsonSerializer.Deserialize<DocumentFiling>(details, FilingJson); }
                catch (JsonException) { return Results.BadRequest(new { code = "invalid_document_request" }); }
                await using var source = file.OpenReadStream();
                bytes = new byte[file.Length];
                await source.ReadExactlyAsync(bytes, ct);
                media = DocumentMedia.Detect(bytes);
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge) { return TooLarge(); }
            catch (InvalidDataException) { return Results.BadRequest(new { code = "document_type_unsupported" }); }

            var address = LocalBlobStore.Describe("originals", bytes);
            return await Json(repository.FileDocumentAsync(identity, caseId, filing ?? throw new ArgumentException("Details required."),
                new(address.Sha256, address.LengthBytes, media), token => blobs.PutAsync("originals", bytes, media, token), ct));
        }

        static IResult TooLarge() => Results.Json(new { code = "document_too_large" }, statusCode: 413);

        app.MapGet("/api/workspace/documents/cases", (Delegate)((HttpContext http) =>
            Run(http, false, (identity, ct) => Json(repository.ReadDocumentCasesAsync(identity, ct)))));

        app.MapGet(Case + "/documents", (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => Json(repository.ReadDocumentsAsync(identity, caseId, ct))));

        app.MapPost(Case + "/documents", (HttpContext http, string caseId) =>
            Run(http, true, (identity, ct) => File(http, caseId, identity, ct)));

        app.MapGet(Case + "/documents/{documentId}/original", (HttpContext http, string caseId, string documentId) =>
            Run(http, false, async (identity, ct) =>
            {
                if (blobs is null) return Results.Conflict(new { code = "document_storage_unavailable" });
                var (file, bytes) = await repository.OpenDocumentAsync(identity, caseId, documentId,
                    (address, token) => blobs.FetchVerifiedAsync(new("originals", address.Sha256, address.LengthBytes), token), ct);
                return Results.File(bytes, file.MediaType, $"EISC-document-{documentId[..12]}{DocumentMedia.Extension(file.MediaType)}");
            }));

        app.MapPost(Case + "/documents/{documentId}/reviews",
            (HttpContext http, string caseId, string documentId, DocumentDecision body) =>
                Run(http, true, (identity, ct) => Json(repository.DecideDocumentAsync(identity, caseId, documentId, body, ct))));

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

        app.MapPost(Case + "/document-requests", (HttpContext http, string caseId, DocumentRequestBody body) =>
            Run(http, true, (identity, ct) => Json(repository.RequestDocumentAsync(identity, caseId, body, ct))));

        app.MapPost(Case + "/document-requests/{requestId}/steps",
            (HttpContext http, string caseId, string requestId, DocumentRequestStep body) =>
                Run(http, true, (identity, ct) => Json(repository.RecordDocumentStepAsync(identity, caseId, requestId, body, ct))));
    }
}
