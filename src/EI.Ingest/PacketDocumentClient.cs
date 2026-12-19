using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using EI.Blobs;
using Npgsql;
using NpgsqlTypes;

namespace EI.Ingest;

public sealed record PacketSource(
    string Id,
    string CaseId,
    string Kind,
    string BlobId,
    BlobAddress Address,
    string ContentType,
    string? PreviousId,
    string SubmittedBy);

/// <summary>
/// Trusted offline operator adapter. Never register this
/// adapter in the browser application's service container.
/// </summary>
public sealed partial class PacketDocumentClient
{
    private readonly string _connection;
    private readonly LocalBlobStore _store;

    public PacketDocumentClient(
        string connection,LocalBlobStore store)
    {
        var settings = new NpgsqlConnectionStringBuilder(
            connection);

        if (settings.Host is not (
            "db" or "localhost" or "127.0.0.1"))
            throw new ArgumentException(
                "Local database endpoint required.");

        settings.Pooling=false;
        settings.Enlist=false;
        settings.IncludeErrorDetail=false;
        settings.Timeout=10;
        settings.CommandTimeout=30;
        settings.PersistSecurityInfo=false;

        _connection=settings.ConnectionString;
        _store=store;
    }

    private static void RequireId(string id)
    {
        if (!Regex.IsMatch(
            id,@"\A[0-9a-f]{32}\z"))
            throw new ArgumentException(
                "A stable document identifier is required.");
    }

    private static NpgsqlParameter Text(
        string name,string? value) =>
        new(name,NpgsqlDbType.Text)
        {
            Value=(object?)value ?? DBNull.Value
        };

    private async Task<object?> ScalarAsync(
        string sql,CancellationToken ct,
        params NpgsqlParameter[] parameters)
    {
        await using var connection =
            new NpgsqlConnection(_connection);

        await connection.OpenAsync(ct);

        await using var command =
            new NpgsqlCommand(sql,connection);

        foreach (var parameter in parameters)
            command.Parameters.Add(parameter);

        return await command.ExecuteScalarAsync(ct);
    }

    public static string DetectMedia(byte[] bytes)
    {
        if (bytes.Length is < 1 or > LocalBlobStore.MaximumBytes)
            throw new InvalidDataException(
                "Document exceeds the allowed size.");

        var span=bytes.AsSpan();

        if (span.StartsWith("%PDF-"u8))
            return "application/pdf";

        if (span.StartsWith(new byte[]
            {137,80,78,71,13,10,26,10}))
            return "image/png";

        if (span.StartsWith(new byte[]
            {255,216,255}))
            return "image/jpeg";

        throw new InvalidDataException(
            "Unsupported document format.");
    }

    public static async Task<byte[]> ReadLocalFileAsync(
        string path,CancellationToken ct=default)
    {
        var full=Path.GetFullPath(path);

        if (full.StartsWith(@"\\",
                StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(full))
            throw new ArgumentException(
                "A protected local file is required.");

        var attributes=File.GetAttributes(full);

        if ((attributes &
            (FileAttributes.ReparsePoint |
             FileAttributes.Directory))!=0)
            throw new InvalidDataException(
                "Ordinary local source file required.");

        if (OperatingSystem.IsWindows() &&
            new DriveInfo(Path.GetPathRoot(full)!).DriveType
                ==DriveType.Network)
            throw new UnauthorizedAccessException(
                "Network drives are not supported.");

        await using var file=new FileStream(
            full,FileMode.Open,FileAccess.Read,
            FileShare.Read,81920,useAsync:true);

        if (file.Length is < 1 or > LocalBlobStore.MaximumBytes)
            throw new InvalidDataException(
                "Document exceeds the allowed size.");

        var bytes=new byte[checked((int)file.Length)];

        try
        {
            await file.ReadExactlyAsync(bytes,ct);

            if (file.ReadByte()!=-1)
                throw new InvalidDataException(
                    "Source changed during reading.");

            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    public async Task<string> ReceiveAsync(
        string caseId,string kind,string id,
        string? previousId,string path,
        CancellationToken ct=default)
    {
        RequireId(id);

        if (previousId is not null)
            RequireId(previousId);

        // Establish authority before reading or transferring
        // the selected document bytes.
        var admitted=await ScalarAsync(
            """
            SELECT public.eisc_mde_packet_admit(
                @case_id,@kind)
            """,ct,
            Text("case_id",caseId),
            Text("kind",kind));

        if (admitted is not true)
            throw new UnauthorizedAccessException(
                "Packet intake denied.");

        var bytes=await ReadLocalFileAsync(path,ct);

        try
        {
            var media=DetectMedia(bytes);

            // Existing storage adapter verifies the persisted
            // object's complete length and SHA-256.
            var address=await _store.PutAsync(
                "originals",bytes,media,ct);

            var result=await ScalarAsync(
                """
                SELECT public.eisc_mde_packet_receive(
                    @case_id,@kind,@id,@previous_id,
                    @hash,@length,@media)
                """,ct,
                Text("case_id",caseId),
                Text("kind",kind),
                Text("id",id),
                Text("previous_id",previousId),
                Text("hash",address.Sha256),
                new NpgsqlParameter(
                    "length",NpgsqlDbType.Bigint)
                {
                    Value=address.LengthBytes
                },
                Text("media",media));

            if (result is not string retained ||
                retained!=id)
                throw new InvalidOperationException(
                    "Document registration not confirmed.");

            return retained;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public async Task<PacketSource> SourceAsync(
        string caseId,string kind,string id,
        CancellationToken ct=default)
    {
        RequireId(id);

        var result=await ScalarAsync(
            """
            SELECT public.eisc_mde_packet_source(
                @case_id,@kind,@id)::text
            """,ct,
            Text("case_id",caseId),
            Text("kind",kind),
            Text("id",id));

        if (result is not string json)
            throw new InvalidOperationException(
                "Source registration unavailable.");

        using var document=JsonDocument.Parse(json);

        var value=document.RootElement;

        if (value.GetProperty("id").GetString()!=id ||
            value.GetProperty("caseId").GetString()!=caseId ||
            value.GetProperty("kind").GetString()!=kind)
            throw new InvalidDataException(
                "Source identity mismatch.");

        var address=new BlobAddress(
            value.GetProperty("bucket").GetString()!,
            value.GetProperty("hash").GetString()!,
            value.GetProperty("lengthBytes").GetInt64());

        LocalBlobStore.ValidateAddress(address);

        if (address.Bucket!="originals")
            throw new InvalidDataException(
                "Original document required.");

        return new PacketSource(
            id,caseId,kind,
            value.GetProperty("blobId").GetString()!,
            address,
            value.GetProperty("contentType").GetString()!,
            value.GetProperty("previousId").GetString(),
            value.GetProperty("submittedBy").GetString()!);
    }

    private static async Task WriteProtectedAsync(
        string path,byte[] bytes,CancellationToken ct)
    {
        var full=Path.GetFullPath(path);

        if (full.StartsWith(@"\\",
                StringComparison.Ordinal))
            throw new ArgumentException(
                "Protected local destination required.");

        var directory=Path.GetDirectoryName(full)
            ?? throw new ArgumentException(
                "Review directory required.");

        if (!Directory.Exists(directory) ||
            (File.GetAttributes(directory) &
                FileAttributes.ReparsePoint)!=0)
            throw new UnauthorizedAccessException(
                "Pre-provisioned review directory required.");

        if (OperatingSystem.IsWindows() &&
            new DriveInfo(Path.GetPathRoot(full)!).DriveType
                ==DriveType.Network)
            throw new UnauthorizedAccessException(
                "Network drives are not supported.");

        if (!OperatingSystem.IsWindows())
        {
            var mode=File.GetUnixFileMode(directory);

            const UnixFileMode otherAccess =
                UnixFileMode.GroupRead |
                UnixFileMode.GroupWrite |
                UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead |
                UnixFileMode.OtherWrite |
                UnixFileMode.OtherExecute;

            if ((mode & otherAccess)!=0)
                throw new UnauthorizedAccessException(
                    "Private review directory required.");
        }

        var options=new FileStreamOptions
        {
            Mode=FileMode.CreateNew,
            Access=FileAccess.Write,
            Share=FileShare.None,
            Options=FileOptions.Asynchronous
        };

        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode =
                UnixFileMode.UserRead |
                UnixFileMode.UserWrite;

        var created=false;

        try
        {
            await using var file =
                new FileStream(full,options);

            created=true;

            await file.WriteAsync(bytes,ct);
            await file.FlushAsync(ct);
        }
        catch
        {
            if (created)
                File.Delete(full);

            throw;
        }
    }

    public async Task<PacketSource> InspectAsync(
        string caseId,string kind,string id,
        string destination,
        CancellationToken ct=default)
    {
        var source=await SourceAsync(
            caseId,kind,id,ct);

        var bytes=await _store.FetchVerifiedAsync(
            source.Address,ct);

        try
        {
            if (DetectMedia(bytes)!=source.ContentType)
                throw new InvalidDataException(
                    "Stored source media mismatch.");

            // Recheck live authorization immediately
            // before releasing the inspected local copy.
            var rechecked=await SourceAsync(
                caseId,kind,id,ct);

            if (rechecked!=source)
                throw new InvalidOperationException(
                    "Source identity changed.");

            await WriteProtectedAsync(
                destination,bytes,ct);

            return source;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public async Task<int> ReadApplicabilityVersionAsync(
        string caseId,string kind,
        CancellationToken ct=default)
    {
        var result=await ScalarAsync(
            """
            SELECT public.eisc_mde_packet_applicability_version(
                @case_id,@kind)
            """,ct,
            Text("case_id",caseId),Text("kind",kind));

        return result is int version
            ? version
            : throw new InvalidOperationException(
                "Applicability version unavailable.");
    }

    public async Task<string> RecordApplicabilityAsync(
        string caseId,string kind,string requestId,
        int expectedVersion,string checklistId,
        string inspectedPath,string decision,string reason,
        CancellationToken ct=default)
    {
        RequireId(requestId);
        RequireId(checklistId);

        if (expectedVersion<0 ||
            decision is not ("required" or "not_applicable") ||
            reason.Trim().Length is < 12 or > 500)
            throw new ArgumentException(
                "Explicit applicability decision required.");

        // Reuse the independent reviewer and original-document
        // boundary before reading the selected local copy.
        var source=await SourceAsync(
            caseId,"mde_submission_checklist",checklistId,ct);

        var inspected=await ReadLocalFileAsync(inspectedPath,ct);

        try
        {
            if (LocalBlobStore.Describe("originals",inspected)
                    !=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException(
                    "Checklist copy differs from registered source.");

            var retained=await _store.FetchVerifiedAsync(
                source.Address,ct);

            try
            {
                if (!inspected.AsSpan().SequenceEqual(retained))
                    throw new InvalidDataException(
                        "Checklist content mismatch.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(retained);
            }

            var result=await ScalarAsync(
                """
                SELECT public.eisc_mde_packet_applicability(
                    @case_id,@kind,@id,@expected,
                    @checklist,@hash,@decision,@reason)
                """,ct,
                Text("case_id",caseId),
                Text("kind",kind),
                Text("id",requestId),
                new NpgsqlParameter(
                    "expected",NpgsqlDbType.Integer)
                {
                    Value=expectedVersion
                },
                Text("checklist",checklistId),
                Text("hash",source.Address.Sha256),
                Text("decision",decision),
                Text("reason",reason.Trim()));

            return result is string state && state==decision
                ? state
                : throw new InvalidOperationException(
                    "Applicability decision not confirmed.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inspected);
        }
    }

    public async Task<string> RecordEvaluationTeamAsync(
        string caseId,string documentId,string inspectedPath,
        string requiredDisciplinesJson,string membersJson,string finding,
        CancellationToken ct=default)
    {
        RequireId(documentId);
        var source=await SourceAsync(caseId,"evaluation_team_plan",documentId,ct);
        var inspected=await ReadLocalFileAsync(inspectedPath,ct);
        try
        {
            if (LocalBlobStore.Describe("originals",inspected)!=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException("Team plan copy differs from registered source.");
            var original=await _store.FetchVerifiedAsync(source.Address,ct);
            try
            {
                if (!inspected.AsSpan().SequenceEqual(original))
                    throw new InvalidDataException("Team plan content mismatch.");
            }
            finally { CryptographicOperations.ZeroMemory(original); }
            var result=await ScalarAsync("""
                SELECT public.eisc_record_evaluation_team(
                    @case_id,@document,@hash,@required,@members,@finding)
                """,ct,Text("case_id",caseId),Text("document",documentId),
                Text("hash",source.Address.Sha256),
                new NpgsqlParameter("required",NpgsqlDbType.Jsonb){Value=requiredDisciplinesJson},
                new NpgsqlParameter("members",NpgsqlDbType.Jsonb){Value=membersJson},
                Text("finding",finding));
            return result is string id && id==documentId ? id :
                throw new InvalidOperationException("Team review not confirmed.");
        }
        finally { CryptographicOperations.ZeroMemory(inspected); }
    }

    public async Task<string> RecordEvaluationAccessAsync(
        string caseId,string documentId,string teamDocumentId,
        string inspectedPath,string planJson,string finding,CancellationToken ct=default)
    {
        RequireId(documentId);
        RequireId(teamDocumentId);
        var source=await SourceAsync(caseId,"evaluation_access_plan",documentId,ct);
        var inspected=await ReadLocalFileAsync(inspectedPath,ct);
        try
        {
            if (LocalBlobStore.Describe("originals",inspected)!=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException("Access plan copy differs from registered source.");
            var original=await _store.FetchVerifiedAsync(source.Address,ct);
            try
            {
                if (!inspected.AsSpan().SequenceEqual(original))
                    throw new InvalidDataException("Access plan content mismatch.");
            }
            finally { CryptographicOperations.ZeroMemory(original); }
            var result=await ScalarAsync("""
                SELECT public.eisc_record_evaluation_access(
                    @case_id,@document,@team,@hash,@plan,@finding)
                """,ct,Text("case_id",caseId),Text("document",documentId),
                Text("team",teamDocumentId),Text("hash",source.Address.Sha256),
                new NpgsqlParameter("plan",NpgsqlDbType.Jsonb){Value=planJson},
                Text("finding",finding));
            return result is string id && id==documentId ? id :
                throw new InvalidOperationException("Evaluation access review not confirmed.");
        }
        finally { CryptographicOperations.ZeroMemory(inspected); }
    }

    public async Task<string> RecordFamilyAssessmentChoiceAsync(
        string caseId,string documentId,string inspectedPath,string choice,
        string finding,CancellationToken ct=default)
    {
        RequireId(documentId);
        if (choice is not ("accepted" or "declined"))
            throw new ArgumentException("Choice must be accepted or declined.");
        var source=await SourceAsync(caseId,"mde_family_assessment",documentId,ct);
        var inspected=await ReadLocalFileAsync(inspectedPath,ct);
        try
        {
            if (LocalBlobStore.Describe("originals",inspected)!=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException("Family assessment copy differs from registered source.");
            var original=await _store.FetchVerifiedAsync(source.Address,ct);
            try { if (!inspected.AsSpan().SequenceEqual(original)) throw new InvalidDataException("Family assessment content mismatch."); }
            finally { CryptographicOperations.ZeroMemory(original); }
            var result=await ScalarAsync("""
                SELECT public.eisc_record_family_assessment_choice(@case_id,@document,@hash,@choice,@finding)
                """,ct,Text("case_id",caseId),Text("document",documentId),Text("hash",source.Address.Sha256),
                Text("choice",choice),Text("finding",finding));
            return result is string id && id==documentId ? id : throw new InvalidOperationException("Family choice not confirmed.");
        }
        finally { CryptographicOperations.ZeroMemory(inspected); }
    }

    public async Task<string> RecordEvaluationDomainEvidenceAsync(
        string caseId,string reportDocumentId,string inspectedPath,
        string domain,string disposition,string finding,
        CancellationToken ct=default)
    {
        RequireId(reportDocumentId);
        if (domain is not ("physical" or "cognitive" or "communication" or "social-emotional" or "adaptive") ||
            disposition is not ("verified" or "insufficient" or "conflicting" or "not_assessed"))
            throw new ArgumentException("Invalid evaluation domain disposition.");
        var source=await SourceAsync(caseId,"mde_report",reportDocumentId,ct);
        var inspected=await ReadLocalFileAsync(inspectedPath,ct);
        try
        {
            if (LocalBlobStore.Describe("originals",inspected)!=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException("MDE report copy differs from registered source.");
            var original=await _store.FetchVerifiedAsync(source.Address,ct);
            try { if (!inspected.AsSpan().SequenceEqual(original)) throw new InvalidDataException("MDE report content mismatch."); }
            finally { CryptographicOperations.ZeroMemory(original); }
            var result=await ScalarAsync("""
                SELECT public.eisc_record_evaluation_domain_evidence(
                    @case_id,@report,@hash,@domain,@disposition,@finding)
                """,ct,Text("case_id",caseId),Text("report",reportDocumentId),
                Text("hash",source.Address.Sha256),Text("domain",domain),
                Text("disposition",disposition),Text("finding",finding));
            return result is string id && id==reportDocumentId ? id :
                throw new InvalidOperationException("Evaluation domain evidence not confirmed.");
        }
        finally { CryptographicOperations.ZeroMemory(inspected); }
    }

    public async Task<string> RecordEvaluationSourceEvidenceAsync(
        string caseId,string reportDocumentId,string inspectedPath,
        string sourceKind,string disposition,string finding,string detailJson,
        CancellationToken ct=default)
    {
        RequireId(reportDocumentId);
        if (sourceKind is not ("family_report" or "direct_observation" or
            "measurement" or "qualified_interpretation") ||
            disposition is not ("verified" or "insufficient" or
            "conflicting" or "not_assessed"))
            throw new ArgumentException("Invalid evaluation source disposition.");

        using var detail=JsonDocument.Parse(detailJson);
        if (detail.RootElement.ValueKind!=JsonValueKind.Object)
            throw new ArgumentException("Source detail must be a JSON object.");

        var source=await SourceAsync(caseId,"mde_report",reportDocumentId,ct);
        var inspected=await ReadLocalFileAsync(inspectedPath,ct);
        try
        {
            if (LocalBlobStore.Describe("originals",inspected)!=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException("MDE report copy differs from registered source.");
            var original=await _store.FetchVerifiedAsync(source.Address,ct);
            try { if (!inspected.AsSpan().SequenceEqual(original)) throw new InvalidDataException("MDE report content mismatch."); }
            finally { CryptographicOperations.ZeroMemory(original); }
            var result=await ScalarAsync("""
                SELECT public.eisc_record_evaluation_source_evidence(
                    @case_id,@report,@hash,@source_kind,@disposition,@finding,@detail::jsonb)
                """,ct,Text("case_id",caseId),Text("report",reportDocumentId),
                Text("hash",source.Address.Sha256),Text("source_kind",sourceKind),
                Text("disposition",disposition),Text("finding",finding),
                Text("detail",detailJson));
            return result is string id && id==reportDocumentId ? id :
                throw new InvalidOperationException("Evaluation source evidence not confirmed.");
        }
        finally { CryptographicOperations.ZeroMemory(inspected); }
    }

    public async Task<string> RecordEvaluationTeamConclusionAsync(
        string caseId,string reportDocumentId,string teamDocumentId,
        string inspectedPath,string disposition,string finding,
        CancellationToken ct=default)
    {
        RequireId(reportDocumentId);
        RequireId(teamDocumentId);
        if (disposition is not ("verified" or "insufficient" or
            "conflicting" or "not_concluded"))
            throw new ArgumentException("Invalid team conclusion disposition.");

        var source=await SourceAsync(caseId,"mde_report",reportDocumentId,ct);
        var inspected=await ReadLocalFileAsync(inspectedPath,ct);
        try
        {
            if (LocalBlobStore.Describe("originals",inspected)!=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException("MDE report copy differs from registered source.");
            var original=await _store.FetchVerifiedAsync(source.Address,ct);
            try { if (!inspected.AsSpan().SequenceEqual(original)) throw new InvalidDataException("MDE report content mismatch."); }
            finally { CryptographicOperations.ZeroMemory(original); }
            var result=await ScalarAsync("""
                SELECT public.eisc_record_evaluation_team_conclusion(
                    @case_id,@report,@team,@hash,@disposition,@finding)
                """,ct,Text("case_id",caseId),Text("report",reportDocumentId),
                Text("team",teamDocumentId),Text("hash",source.Address.Sha256),
                Text("disposition",disposition),Text("finding",finding));
            return result is string id && id==reportDocumentId ? id :
                throw new InvalidOperationException("Evaluation team conclusion not confirmed.");
        }
        finally { CryptographicOperations.ZeroMemory(inspected); }
    }

    public async Task<string> RecordEvaluationPacketReceiptAsync(
        string caseId,string reportDocumentId,string teamDocumentId,
        string inspectedPath,string receiptKind,string externalReference,
        string externalReceiptHash,string finding,CancellationToken ct=default)
    {
        RequireId(reportDocumentId);
        RequireId(teamDocumentId);
        if (receiptKind is not ("transfer" or "return") ||
            !Regex.IsMatch(externalReceiptHash, @"\A[0-9a-f]{64}\z"))
            throw new ArgumentException("Invalid packet receipt.");

        var source=await SourceAsync(caseId,"mde_report",reportDocumentId,ct);
        var inspected=await ReadLocalFileAsync(inspectedPath,ct);
        try
        {
            if (LocalBlobStore.Describe("originals",inspected)!=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException("MDE report copy differs from registered source.");
            var original=await _store.FetchVerifiedAsync(source.Address,ct);
            try { if (!inspected.AsSpan().SequenceEqual(original)) throw new InvalidDataException("MDE report content mismatch."); }
            finally { CryptographicOperations.ZeroMemory(original); }
            var result=await ScalarAsync("""
                SELECT public.eisc_record_evaluation_packet_receipt(
                    @case_id,@report,@team,@kind,@hash,@external_reference,@external_hash,@finding)
                """,ct,Text("case_id",caseId),Text("report",reportDocumentId),
                Text("team",teamDocumentId),Text("kind",receiptKind),Text("hash",source.Address.Sha256),
                Text("external_reference",externalReference),Text("external_hash",externalReceiptHash),
                Text("finding",finding));
            return result is string id && id==reportDocumentId ? id :
                throw new InvalidOperationException("Evaluation packet receipt not confirmed.");
        }
        finally { CryptographicOperations.ZeroMemory(inspected); }
    }

    public async Task<string> ReviewStaffingReportAsync(
        string caseId,string serviceId,string targetEventId,
        string kind,string id,int expectedVersion,
        string originalPath,string inspectionPath,
        Func<string,string,(string Decision,string Finding)> review,
        CancellationToken ct=default)
    {
        RequireId(id);

        if (expectedVersion<0)
            throw new ArgumentException("Invalid review version.");

        ArgumentNullException.ThrowIfNull(review);

        async Task<string> ReadTargetAsync()
        {
            var value=await ScalarAsync("""
                SELECT public.eisc_staffing_review_source(
                    @case_id,@service_id,@target,@kind)::text
                """,ct,
                Text("case_id",caseId),
                Text("service_id",serviceId),
                Text("target",targetEventId),
                Text("kind",kind));

            return value as string
                ?? throw new InvalidOperationException(
                    "Review target unavailable.");
        }

        // Establish current reviewer authority before reading
        // any original file or transferring its bytes.
        var target=await ReadTargetAsync();

        using var document=JsonDocument.Parse(target);

        var root=document.RootElement;
        var facts=root.GetProperty("target");

        if (facts.GetProperty("caseId").GetString()!=caseId ||
            facts.GetProperty("serviceId").GetString()!=serviceId ||
            facts.GetProperty("targetEventId").GetString()!=targetEventId ||
            facts.GetProperty("classification").GetString()!=kind)
            throw new InvalidDataException("Review target identity mismatch.");

        var targetHash=root.GetProperty("targetHash").GetString()!;

        var bytes=await ReadLocalFileAsync(originalPath,ct);

        try
        {
            var media=DetectMedia(bytes);
            var address=LocalBlobStore.Describe("originals",bytes);

            // Create a protected, non-overwriting review copy.
            // The operator explicitly inspects these exact bytes.
            await WriteProtectedAsync(inspectionPath,bytes,ct);

            var decision=review(target,address.Sha256);

            if (decision.Decision is not ("verified" or "rejected") ||
                decision.Finding.Trim().Length is < 12 or > 500)
                throw new ArgumentException(
                    "Explicit review decision and finding required.");

            var inspected=await ReadLocalFileAsync(inspectionPath,ct);

            try
            {
                if (!bytes.AsSpan().SequenceEqual(inspected))
                    throw new InvalidDataException(
                        "Inspected source bytes changed.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(inspected);
            }

            // Recheck live authorization and target identity
            // immediately before transferring the verified original.
            using var current=JsonDocument.Parse(await ReadTargetAsync());

            if (current.RootElement.GetProperty("targetHash")
                    .GetString()!=targetHash)
                throw new InvalidOperationException(
                    "Review target changed.");

            var stored=await _store.PutAsync(
                "originals",bytes,media,ct);

            if (stored!=address)
                throw new InvalidDataException(
                    "Stored original identity changed.");

            var result=await ScalarAsync("""
                SELECT public.eisc_staffing_review_decide(
                    @case_id,@service_id,@target,@kind,
                    @id,@expected,@target_hash,@hash,
                    @length,@media,@decision,@finding)
                """,ct,
                Text("case_id",caseId),
                Text("service_id",serviceId),
                Text("target",targetEventId),
                Text("kind",kind),
                Text("id",id),
                new NpgsqlParameter("expected",NpgsqlDbType.Integer)
                {
                    Value=expectedVersion
                },
                Text("target_hash",targetHash),
                Text("hash",stored.Sha256),
                new NpgsqlParameter("length",NpgsqlDbType.Bigint)
                {
                    Value=stored.LengthBytes
                },
                Text("media",media),
                Text("decision",decision.Decision),
                Text("finding",decision.Finding.Trim()));

            if (result is not string retained || retained!=id)
                throw new InvalidOperationException(
                    "Independent review not confirmed.");

            return retained;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public async Task<string> DecideAsync(
        string caseId,string kind,string id,
        string inspectedPath,string decision,string reason,
        CancellationToken ct=default)
    {
        if (decision is not ("verified" or "rejected") ||
            reason.Trim().Length is < 12 or > 500)
            throw new ArgumentException(
                "Explicit review decision and reason required.");

        var source=await SourceAsync(
            caseId,kind,id,ct);

        var inspected=await ReadLocalFileAsync(
            inspectedPath,ct);

        try
        {
            var inspectedAddress=LocalBlobStore.Describe(
                "originals",inspected);

            if (inspectedAddress!=source.Address ||
                DetectMedia(inspected)!=source.ContentType)
                throw new InvalidDataException(
                    "Inspected copy differs from registered source.");

            var retained=await _store.FetchVerifiedAsync(
                source.Address,ct);

            try
            {
                if (!inspected.AsSpan().SequenceEqual(retained))
                    throw new InvalidDataException(
                        "Retained source differs from inspected copy.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(retained);
            }

            // Database function repeats current assignment,
            // independent reviewer and exact hash checks.
            var result=await ScalarAsync(
                """
                SELECT public.eisc_mde_packet_decide(
                    @case_id,@kind,@id,@hash,
                    @decision,@reason)
                """,ct,
                Text("case_id",caseId),
                Text("kind",kind),
                Text("id",id),
                Text("hash",source.Address.Sha256),
                Text("decision",decision),
                Text("reason",reason.Trim()));

            if (result is not string state ||
                state!=decision)
                throw new InvalidOperationException(
                    "Review decision not confirmed.");

            return state;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inspected);
        }
    }
}
