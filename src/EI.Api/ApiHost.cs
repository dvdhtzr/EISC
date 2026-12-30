using System.Globalization;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using EI.Agents;
using EI.Blobs;
using EI.Data;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Api;

public static class ApiHost
{
    internal sealed class RequestRejected(
        int statusCode,
        string code) : Exception(code)
    {
        public int StatusCode { get; } = statusCode;
        public string Code { get; } = code;
    }

    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                Args = args,
                ApplicationName =
                    typeof(ApiHost).Assembly.GetName().Name
            });

        var configuration = builder.Configuration;
        var demoMode = configuration.GetValue<bool>("DemoMode");

        if (demoMode)
            DemoModeBoundary.RequireLocalSynthetic(configuration);

        var dataMode = InstallationBoundary.RequireSafe(
            configuration, builder.Environment, demoMode);

        if (configuration.GetValue<bool>(
                "Features:AiEnabled"))
            throw new InvalidOperationException(
                "AI cannot be enabled during M4.");

        var connectionString =
            configuration.GetConnectionString("RuntimeDb")
            ?? throw new InvalidOperationException(
                "Runtime database configuration is required.");

        var agency = Required(
            configuration, "Agency:Id");

        // The demo identity is fixed. Any other agency would only
        // surface later as unexplained 403 responses.
        if (demoMode && agency != DemoIdentity.AgencyId)
            throw new InvalidOperationException(
                "Demo Mode requires Agency:Id=" +
                DemoIdentity.AgencyId + ".");

        var blobRoot = configuration["Blobs:RootPath"];
        WindowsFileBlobStore? blobStore = null;
        if (!string.IsNullOrWhiteSpace(blobRoot))
        {
            blobStore = new WindowsFileBlobStore(blobRoot);
            builder.Services.AddSingleton(blobStore);
        }

        var bindings = demoMode
            ? new[] { new ClientCertificateBinding(
                new string('0', 64), "DEMO-OPERATOR") }
            : JsonSerializer.Deserialize<
                ClientCertificateBinding[]>(
                    File.ReadAllText(Required(
                        configuration, "Api:ClientBindingsPath")),
                    new JsonSerializerOptions(
                        JsonSerializerDefaults.Web))
                ?? throw new InvalidOperationException(
                    "Client certificate bindings are required.");

        if (bindings.Length == 0)
            throw new InvalidOperationException(
                "At least one client binding is required.");

        var certificateMap =
            new CertificateIdentityMap(bindings);

        var serverKeyStorageFlags =
            OperatingSystem.IsWindows()
                ? X509KeyStorageFlags.UserKeySet |
                  X509KeyStorageFlags.PersistKeySet
                : X509KeyStorageFlags.EphemeralKeySet;

        X509Certificate2? serverCertificate = demoMode ? null :
            X509CertificateLoader.LoadPkcs12FromFile(
                Required(configuration, "Api:ServerCertificatePath"),
                Required(configuration, "Api:ServerCertificatePassword"),
                serverKeyStorageFlags);

        if (!demoMode && !serverCertificate!.HasPrivateKey)
        {
            serverCertificate.Dispose();

            throw new InvalidOperationException(
                "Server certificate requires a private key.");
        }

        var bindAddress = IPAddress.Parse(
            configuration["Api:BindAddress"] ?? "0.0.0.0");

        if (!bindAddress.Equals(IPAddress.Any) &&
            !bindAddress.Equals(IPAddress.Loopback))
            throw new InvalidOperationException(
                "Unsupported API bind address.");

        var port =
            configuration.GetValue<int?>("Api:Port") ?? 8080;

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;

            options.Limits.MaxRequestBodySize =
                1024 * 1024;

            options.Listen(bindAddress, port, listener =>
            {
                listener.Protocols = HttpProtocols.Http1;

                if (demoMode) return;
                listener.UseHttps(https =>
                {
                    https.ServerCertificate =
                        serverCertificate;

                    // Health/status may be anonymous.
                    // Business operations require a verified
                    // transport certificate.
                    https.ClientCertificateMode =
                        ClientCertificateMode.AllowCertificate;

                    https.CheckCertificateRevocation = false;

                    https.ClientCertificateValidation =
                        (certificate, _, _) =>
                        {
                            try
                            {
                                _ = certificateMap.Resolve(
                                    certificate);

                                return true;
                            }
                            catch (UnauthorizedAccessException)
                            {
                                return false;
                            }
                        };

                    // Exact local leaf pins establish trust.
                    // Do not retrieve certificates or CRLs
                    // from external network locations.
                    https.OnAuthenticate = (_, ssl) =>
                    {
                        ssl.CertificateChainPolicy =
                            new X509ChainPolicy
                            {
                                RevocationMode =
                                    X509RevocationMode.NoCheck,

                                DisableCertificateDownloads =
                                    true
                            };
                    };
                });
            });
        });

        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow;
        });

        var accounts = new ScopedAccountRepository(
            connectionString, agency);

        var authenticator = new CallContextAuthenticator(
            certificateMap, accounts);

        var events = new ScopedEventRepository(
            connectionString, agency);

        var auditExports = blobStore is null
            ? null
            : new AuditExportService(connectionString, blobStore);

        var revenue = new ScopedRevenueRepository(
            connectionString, agency);

        // Registered first, so nothing starts on a refused database.
        builder.Services.AddSingleton(services =>
            new DatabaseProfileGate(
                new DatabaseProfileProbe(connectionString),
                demoMode, dataMode,
                services.GetRequiredService<IHostApplicationLifetime>(),
                services.GetRequiredService<
                    ILogger<DatabaseProfileGate>>()));

        builder.Services.AddHostedService(services =>
            services.GetRequiredService<DatabaseProfileGate>());

        if (configuration.GetValue<bool>("BrowserAuth:Enabled"))
        {
            builder.Services.AddHostedService<EmergencyExpiryWorker>(
                services => new EmergencyExpiryWorker(
                    events,
                    services.GetRequiredService<
                        ILogger<EmergencyExpiryWorker>>()));
        }

        var app = builder.Build();

        if (serverCertificate is not null)
            app.Lifetime.ApplicationStopped.Register(
                serverCertificate.Dispose);

        app.Use(async (http, next) =>
        {
            if (!http.Request.IsHttps && !demoMode)
            {
                http.Response.StatusCode = 400;
                return;
            }

            http.Response.Headers["Cache-Control"] =
                "no-store";

            await next(http);
        });

        app.Services.GetRequiredService<DatabaseProfileGate>()
            .Install(app);

        BrowserAuthenticationEndpoints.EnableIfConfigured(
            app, configuration, connectionString, agency, dataMode,
            auditExports, blobStore);

        app.MapGet("/health", () => Results.Ok(new
        {
            status = "ok",
            milestone = "M8",
            ai_enabled = false
        })).WithMetadata(new NoDatabase());

        app.MapGet("/status", () => Results.Ok(new
        {
            ai_enabled = false,
            model_digest = (string?)null,
            milestone = "M8",
            air_gap = true,
            demo_mode = demoMode,
            authentication = demoMode
                ? "demo_session"
                : "local_client_certificate"
        })).WithMetadata(new NoDatabase());

        app.MapPost(
            "/cases/{id}/events",
            (HttpContext http, string id, AppendEventBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        if (body.BusinessEffectiveAt == default ||
                            body.Facts is null)
                            throw new ArgumentException(
                                "Event facts and effective time required.");

                        var request = new AppendEventRequest(
                            id,
                            body.Kind,
                            body.ParticipantId,
                            body.Channel,
                            body.Start,
                            body.End,
                            body.Facts,
                            body.SourceBlobId,
                            body.BusinessEffectiveAt,
                            body.PreviousEventId);

                        var result =
                            await DocumentationAgent.ExecuteAsync(
                                events,
                                context,
                                new DocumentationCommand(
                                    request,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion,
                                    body.Followup),
                                http.RequestAborted);

                        return Results.Ok(
                            new EventResponse(
                                result.Event,
                                result.DerivedTaskId));
                    }));

        app.MapPost(
            "/cases/{id}/tasks/{taskId}/close",
            (HttpContext http,
             string id,
             string taskId,
             TaskCloseBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await CaseTaskAgent.ExecuteAsync(
                                events,
                                context,
                                new TaskCloseCommand(
                                    id,
                                    taskId,
                                    body.EvidenceEventId,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapGet(
            "/cases/{id}/transition/readiness",
            (HttpContext http, string id, string transitionId) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context => Results.Ok(
                        await TransitionAgent.ReadReadinessAsync(
                            events, context, id, transitionId,
                            http.RequestAborted))));

        app.MapPost(
            "/cases/{id}/plan",
            (HttpContext http,
             string id,
             DocumentEvidenceBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await ReviewAgent.ExecuteAsync(
                                events,
                                context,
                                new DocumentWriteCommand(
                                    id,
                                    body.EvidenceId,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapPost(
            "/cases/{id}/consents",
            (HttpContext http,
             string id,
             DocumentEvidenceBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await EvaluationAgent.ExecuteAsync(
                                events,
                                context,
                                new DocumentWriteCommand(
                                    id,
                                    body.EvidenceId,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapPost(
            "/cases/{id}/services/{serviceId}/staffing",
            (HttpContext http,
             string id,
             string serviceId,
             StaffingActionBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await StaffingAgent.ExecuteWriteAsync(
                                events,
                                context,
                                new StaffingActionCommand(
                                    id,
                                    serviceId,
                                    body.Operation,
                                    body.EvidenceEventId,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapPost(
            "/cases/referrals",
            (HttpContext http, ReferralAdmissionBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await IntakeAgent.AdmitReferralAsync(
                                events,
                                context,
                                new ReferralAdmissionCommand(
                                    body.EvidenceId,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        var dispatcher = new DeterministicDispatchService(
            events, accounts);

        app.MapPost(
            "/cases/{id}/workflow/jobs",
            (HttpContext http,
             string id,
             WorkflowAdmissionBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result = await dispatcher.EnqueueAsync(
                            context,
                            new WorkflowAdmissionCommand(
                                id,
                                body.Operation,
                                write.IdempotencyKey,
                                write.ExpectedVersion),
                            http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapGet(
            "/cases/{id}/workflow/jobs/{jobId}",
            (HttpContext http,
             string id,
             string jobId) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                        Results.Ok(
                            await dispatcher.ReadStatusAsync(
                                context, id, jobId,
                                http.RequestAborted))));

        app.MapPost(
            "/cases/{id}/workflow/intake/tasks",
            (HttpContext http, string id) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await IntakeAgent.StartReferralClockAsync(
                                events,
                                context,
                                new StageTaskCommand(
                                    id,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapPost(
            "/cases/{id}/workflow/evaluation/followup",
            (HttpContext http, string id) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await EvaluationAgent.AssignFollowupAsync(
                                events,
                                context,
                                new StageTaskCommand(
                                    id,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapPost(
            "/cases/{id}/workflow/completion",
            (HttpContext http,
             string id,
             CompletionBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var command = new CompletionCommand(
                            id,
                            body.Operation,
                            body.EvidenceId,
                            write.IdempotencyKey,
                            write.ExpectedVersion);

                        var result =
                            body.Operation == "link_prior_visit"
                                ? await ReviewAgent.CompleteAsync(
                                    events, context, command,
                                    http.RequestAborted)
                                : await TransitionAgent.CompleteAsync(
                                    events, context, command,
                                    http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapGet(
            "/cases/{id}/transition/status",
            (HttpContext http,
             string id,
             DateTimeOffset asOf) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var result =
                            await TransitionAgent.ReadClosureAsync(
                                events,
                                context,
                                new ClosureHistoryCommand(
                                    id, asOf),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapPost(
            "/cases/{id}/authorizations/approve",
            (HttpContext http,
             string id,
             AuthorizationApprovalBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await ReviewAgent.RegisterApprovalAsync(
                                events,
                                context,
                                new AuthorizationApprovalCommand(
                                    id,
                                    body.ApprovalId,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapGet(
            "/cases/{id}/services/{serviceId}/authorization",
            (HttpContext http,
             string id,
             string serviceId,
             DateOnly businessDate,
             DateTimeOffset asOf) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var result =
                            await ReviewAgent.ReadAuthorizationAsync(
                                events,
                                context,
                                new AuthorizationHistoryCommand(
                                    id, serviceId,
                                    businessDate, asOf),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapPost(
            "/cases/{id}/workflow/actions",
            (HttpContext http,
             string id,
             ReviewTransitionBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var command =
                            new ReviewTransitionCommand(
                                id,
                                body.Operation,
                                body.ServiceId,
                                body.EvidenceId,
                                write.IdempotencyKey,
                                write.ExpectedVersion);

                        var result =
                            body.Operation == "plan_transition"
                                ? await TransitionAgent.ExecuteActionAsync(
                                    events, context, command,
                                    http.RequestAborted)
                                : await ReviewAgent.ExecuteActionAsync(
                                    events, context, command,
                                    http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapGet(
            "/cases/{id}/workflow/{stage}",
            (HttpContext http,
             string id,
             string stage) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var result =
                            await CaseStageAgent.ExecuteAsync(
                                events,
                                context,
                                stage,
                                new StageReadCommand(id),
                                http.RequestAborted);

                        return Results.Ok(result);
                    }));

        app.MapGet(
            "/cases/{id}",
            (HttpContext http, string id, DateTimeOffset? asOf) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Coordination,
                    async context =>
                    {
                        var cutoff = asOf ?? DateTimeOffset.UtcNow;

                        var history =
                            await CaseHistoryAgent.ExecuteAsync(
                                events,
                                context,
                                id,
                                cutoff,
                                http.RequestAborted);

                        return Results.Ok(history);
                    }));

        app.MapPost(
            "/billing/{caseId}/days/{localDay}",
            (HttpContext http,
             string caseId,
             string localDay,
             BillingDayBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Billing,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        if (!DateOnly.TryParseExact(
                                localDay,
                                "yyyy-MM-dd",
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.None,
                                out var day))
                            throw new ArgumentException(
                                "Invalid local day.");

                        ArgumentException.ThrowIfNullOrWhiteSpace(
                            body.ServiceId);

                        ArgumentException.ThrowIfNullOrWhiteSpace(
                            body.LineId);

                        ArgumentException.ThrowIfNullOrWhiteSpace(
                            body.PolicyId);

                        ArgumentException.ThrowIfNullOrWhiteSpace(
                            body.RateId);

                        if (body.PolicyVersion < 1 ||
                            body.RateVersion < 1)
                            throw new ArgumentException(
                                "Explicit policy and rate versions required.");

                        var revision =
                            ParseRevision(write.ExpectedVersion);

                        var operation =
                            revision == 0 ? "create" : "refresh";

                        var command = new RevenueCommand(
                            caseId,
                            body.ServiceId,
                            body.LineId,
                            operation,
                            revision,
                            write.IdempotencyKey,
                            day,
                            body.PolicyId,
                            body.PolicyVersion,
                            body.RateId,
                            body.RateVersion);


                        var result =
                            await BillingAgent.ExecuteAsync(
                                revenue,
                                context,
                                command,
                                http.RequestAborted);

                        return FinancialResponse(result);
                    }));

        foreach (var operation in new[]
        {
            "hold", "release", "submit", "correct"
        })
        {
            var selectedOperation = operation;

            app.MapPost(
                "/billing/lines/{id}/" + selectedOperation,
                (HttpContext http,
                 string id,
                 RevenueTransitionBody body) =>
                    AuthorizedAsync(
                        http,
                        authenticator,
                        ToolPurpose.Billing,
                        async context =>
                        {
                            var write =
                                ReadWriteIdentity(http);

                            var revision = ParseRevision(
                                write.ExpectedVersion);

                            if (revision < 1)
                                throw new ArgumentException(
                                    "Existing revision required.");

                            var result =
                                await RevenueAgent.ExecuteAsync(
                                    revenue,
                                    context,
                                    new RevenueCommand(
                                        body.CaseId,
                                        body.ServiceId,
                                        id,
                                        selectedOperation,
                                        revision,
                                        write.IdempotencyKey,
                                        EvidenceId: body.EvidenceId,
                                        ApprovalId: body.ApprovalId,
                                        NewLineId: body.NewLineId,
                                        Reason: body.Reason),
                                    http.RequestAborted);

                            return FinancialResponse(result);
                        }));
        }

        app.MapPost(
            "/exports/audit-packet",
            (HttpContext http, AuditPacketBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Audit,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result = await AuditAgent.ExecuteAsync(
                            events,
                            context,
                            new AdministrativeBoundaryCommand(
                                "audit_packet",
                                body.CaseId,
                                null,
                                null,
                                write.IdempotencyKey,
                                write.ExpectedVersion),
                            http.RequestAborted);

                            if (result.StatusCode == 501 &&
                                result.AuditChainValid == true &&
                                auditExports is not null)
                            {
                                var exported = await auditExports.WriteAsync(
                                    new(context.AgencyId,
                                        context.ActorId,
                                        body.CaseId,
                                        write.IdempotencyKey,
                                        body.Purpose,
                                        body.Recipient),
                                    http.RequestAborted);
                                return Results.Json(exported, statusCode: 200);
                            }

                            return Results.Json(result, statusCode: result.StatusCode);
                    }));

        app.MapPost(
            "/admin/corpus/import",
            (HttpContext http, CorpusImportBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Administration,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await AdministrativeBoundary.ExecuteAsync(
                                events,
                                context,
                                new AdministrativeBoundaryCommand(
                                    "corpus_import",
                                    null,
                                    body.BundleSha256,
                                    null,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Json(
                            result,
                            statusCode: result.StatusCode);
                    }));

        app.MapPost(
            "/admin/features/ai",
            (HttpContext http, ConfigureAiBody body) =>
                AuthorizedAsync(
                    http,
                    authenticator,
                    ToolPurpose.Administration,
                    async context =>
                    {
                        var write = ReadWriteIdentity(http);

                        var result =
                            await AdministrativeBoundary.ExecuteAsync(
                                events,
                                context,
                                new AdministrativeBoundaryCommand(
                                    "configure_ai",
                                    null,
                                    null,
                                    body.Enabled,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                http.RequestAborted);

                        return Results.Json(
                            result,
                            statusCode: result.StatusCode);
                    }));

        return app;
    }

    private static string Required(
        IConfiguration configuration,
        string name)
    {
        var value = configuration[name];

        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException(
                $"Required configuration missing: {name}");

        return value;
    }

    private static IResult FinancialResponse(
        RevenueResult result)
    {
        // Never return another request's retained financial
        // body as the response to conflicting key reuse.
        if (result.Reason ==
            "conflicting_request_retransmission")
            return Results.Conflict(new
            {
                code = "idempotency_conflict"
            });

        return Results.Ok(
            new RevenueResponse(
                result.Line,
                result.Outcome,
                result.Reason));
    }

    private static int ParseRevision(string value)
    {
        if (!int.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var revision) ||
            revision < 0)
            throw new ArgumentException(
                "Invalid expected revision.");

        return revision;
    }

    internal static WriteIdentity ReadWriteIdentity(
        HttpContext http)
    {
        var keys =
            http.Request.Headers["Idempotency-Key"];

        var versions =
            http.Request.Headers["If-Match"];

        if (keys.Count != 1 ||
            string.IsNullOrWhiteSpace(keys[0]))
            throw new RequestRejected(
                400, "idempotency_key_required");

        if (versions.Count == 0)
            throw new RequestRejected(
                428, "if_match_required");

        if (versions.Count != 1)
            throw new RequestRejected(
                400, "invalid_if_match");

        var key = keys[0]!;
        var version = versions[0]!;

        if (key.Length > 200 ||
            key.Any(char.IsControl) ||
            key.Contains(','))
            throw new RequestRejected(
                400, "invalid_idempotency_key");

        // Require a single strong quoted entity tag.
        // Wildcard and weak validators are not accepted.
        if (version.Length < 3 ||
            version.Length > 202 ||
            version[0] != '"' ||
            version[^1] != '"')
            throw new RequestRejected(
                400, "invalid_if_match");

        version = version[1..^1];

        if (version.Contains('"') ||
            version.Contains(',') ||
            version.Contains('*') ||
            version.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(version))
            throw new RequestRejected(
                400, "invalid_if_match");

        return new WriteIdentity(key, version);
    }

    private static async Task<IResult> AuthorizedAsync(
        HttpContext http,
        CallContextAuthenticator authenticator,
        ToolPurpose purpose,
        Func<CallContext, Task<IResult>> operation)
    {
        try
        {
            // No forwarded certificates, identity headers,
            // cookies or caller-supplied claims are trusted.
            var certificate =
                await http.Connection.GetClientCertificateAsync(
                    http.RequestAborted);

            if (certificate is null)
                return Results.Unauthorized();

            if (BrowserRequestBoundary.HasCredentials(http))
                return Results.StatusCode(403);

            var context =
                await authenticator.AuthenticateAsync(
                    certificate,
                    purpose,
                    http.RequestAborted);

            return await operation(context);
        }
        catch (RequestRejected rejected)
        {
            return Results.Json(
                new { code = rejected.Code },
                statusCode: rejected.StatusCode);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(403);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new
            {
                code = "invalid_request"
            });
        }
        catch (InvalidOperationException)
        {
            return Results.Conflict(new
            {
                code = "operation_conflict"
            });
        }
        catch (PostgresException error)
            when (error.SqlState == "23505")
        {
            return Results.Conflict(new
            {
                code = "operation_conflict"
            });
        }
        catch (DbUpdateException error)
            when (error.InnerException is PostgresException
                  { SqlState: "23505" })
        {
            return Results.Conflict(new
            {
                code = "operation_conflict"
            });
        }
    }
}
