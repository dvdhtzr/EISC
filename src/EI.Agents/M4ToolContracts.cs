using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using EI.Data;

namespace EI.Agents;

/// <summary>
/// Explicit, non-executable M4 tool-contract catalog.
/// Discovery does not grant execution permission.
/// No reflection-based tool invocation is provided.
/// </summary>
public static class M4ToolContracts
{
    // v2 records the reviewed M5 documentation and consent metadata expansion.
    // The original v1 lock and unchanged v1 instruction assets remain historical evidence.
    public const string Version = "m4-tools.v2";

    private sealed record Entry(
        string Id,
        string Agent,
        string Instruction,
        Type Implementation,
        string Method,
        string Purpose,
        string Mode,
        string[] Operations);

    private static readonly Entry[] Catalog =
    [
        new(
            "intake.admit", "IntakeAgent", "intake",
            typeof(IntakeAgent),
            nameof(IntakeAgent.AdmitReferralAsync),
            "coordination", "write",
            ["create_case", "assign_coordinator"]),

        new(
            "intake.schedule", "IntakeAgent", "intake",
            typeof(IntakeAgent),
            nameof(IntakeAgent.StartReferralClockAsync),
            "coordination", "write",
            ["schedule_first_contact", "start_referral_clock"]),

        new(
            "intake.read", "IntakeAgent", "intake",
            typeof(CaseStageAgent),
            nameof(CaseStageAgent.ExecuteAsync),
            "coordination", "read",
            ["intake"]),

        new(
            "evaluation.checklist", "EvaluationAgent", "evaluation",
            typeof(CaseStageAgent),
            nameof(CaseStageAgent.ExecuteAsync),
            "coordination", "read",
            ["evaluation", "checklist_status", "block_packet"]),

        new(
            "evaluation.consent", "EvaluationAgent", "evaluation",
            typeof(EvaluationAgent),
            nameof(EvaluationAgent.ExecuteAsync),
            "coordination", "write",
            ["bind_consent"]),

        new(
            "evaluation.followup", "EvaluationAgent", "evaluation",
            typeof(EvaluationAgent),
            nameof(EvaluationAgent.AssignFollowupAsync),
            "coordination", "write",
            ["assign_health_followup"]),

        new(
            "staffing.read", "StaffingAgent", "staffing",
            typeof(CaseStageAgent),
            nameof(CaseStageAgent.ExecuteAsync),
            "coordination", "read",
            ["staffing"]),

        new(
            "staffing.action", "StaffingAgent", "staffing",
            typeof(StaffingAgent),
            nameof(StaffingAgent.ExecuteWriteAsync),
            "coordination", "write",
            [
                "open_search",
                "record_offer",
                "record_family_choice",
                "open_replacement_search"
            ]),

        new(
            "staffing.first_visit", "StaffingAgent", "staffing",
            typeof(CaseTaskAgent),
            nameof(CaseTaskAgent.ExecuteAsync),
            "coordination", "write",
            ["confirm_first_visit"]),

        new(
            "documentation.append", "DocumentationAgent", "documentation",
            typeof(DocumentationAgent),
            nameof(DocumentationAgent.ExecuteAsync),
            "coordination", "write",
            ["append_event", "derive_task", "bind_source"]),

        new(
            "documentation.close_task", "DocumentationAgent", "documentation",
            typeof(CaseTaskAgent),
            nameof(CaseTaskAgent.ExecuteAsync),
            "coordination", "write",
            ["close_task"]),

        new(
            "documentation.history", "DocumentationAgent", "documentation",
            typeof(CaseHistoryAgent),
            nameof(CaseHistoryAgent.ExecuteAsync),
            "coordination", "read",
            ["read_case_history"]),

        new(
            "billing.calculate", "BillingAgent", "billing",
            typeof(BillingAgent),
            nameof(BillingAgent.ExecuteAsync),
            "billing", "write",
            ["create", "refresh"]),

        new(
            "revenue.transition", "RevenueAgent", "revenue",
            typeof(RevenueAgent),
            nameof(RevenueAgent.ExecuteAsync),
            "billing", "write",
            [
                "validate", "hold", "release", "submit",
                "post_payment", "reconcile", "correct"
            ]),

        new(
            "review.plan", "ReviewAgent", "review",
            typeof(ReviewAgent),
            nameof(ReviewAgent.ExecuteAsync),
            "coordination", "write",
            ["version_plan"]),

        new(
            "review.change", "ReviewAgent", "review",
            typeof(ReviewAgent),
            nameof(ReviewAgent.ExecuteActionAsync),
            "coordination", "write",
            ["record_change_request", "route_to_eiod"]),

        new(
            "review.approval", "ReviewAgent", "review",
            typeof(ReviewAgent),
            nameof(ReviewAgent.RegisterApprovalAsync),
            "coordination", "write",
            ["register_authorization_approval"]),

        new(
            "review.authorization_history", "ReviewAgent", "review",
            typeof(ReviewAgent),
            nameof(ReviewAgent.ReadAuthorizationAsync),
            "coordination", "read",
            ["read_authorization_history"]),

        new(
            "review.prior_visit", "ReviewAgent", "review",
            typeof(ReviewAgent),
            nameof(ReviewAgent.CompleteAsync),
            "coordination", "write",
            ["link_prior_visit"]),

        new(
            "transition.read", "TransitionAgent", "transition",
            typeof(CaseStageAgent),
            nameof(CaseStageAgent.ExecuteAsync),
            "coordination", "read",
            ["transition"]),

        new(
            "transition.plan", "TransitionAgent", "transition",
            typeof(TransitionAgent),
            nameof(TransitionAgent.ExecuteActionAsync),
            "coordination", "write",
            ["plan_transition"]),

        new(
            "transition.complete", "TransitionAgent", "transition",
            typeof(TransitionAgent),
            nameof(TransitionAgent.CompleteAsync),
            "coordination", "write",
            [
                "record_cpse_notification",
                "record_packet_transfer",
                "close_ei"
            ]),

        new(
            "transition.history", "TransitionAgent", "transition",
            typeof(TransitionAgent),
            nameof(TransitionAgent.ReadClosureAsync),
            "coordination", "read",
            ["read_closure_history"]),

        new(
            "audit.preflight", "AuditAgent", "audit",
            typeof(AuditAgent),
            nameof(AuditAgent.ExecuteAsync),
            "audit", "deferred_boundary",
            ["audit_packet"]),

        new(
            "drafting.disabled_policy", "DraftingAgent", "drafting-disabled",
            typeof(DraftingAgent),
            nameof(DraftingAgent.EvaluateDisabledAsync),
            "internal_policy", "disabled",
            ["return_ai_disabled"]),

        new(
            "drafting.reject_admission", "DraftingAgent", "drafting-disabled",
            typeof(DisabledDraftingService),
            nameof(DisabledDraftingService.RejectAdmissionAsync),
            "coordination", "disabled",
            ["reject_draft_admission"]),

        new(
            "administration.boundary", "AdministrativeBoundary", "administration",
            typeof(AdministrativeBoundary),
            nameof(AdministrativeBoundary.ExecuteAsync),
            "administration", "deferred_boundary",
            ["corpus_import", "configure_ai"]),

        new(
            "orchestration.admit", "DeterministicDispatchService", "orchestration",
            typeof(DeterministicDispatchService),
            nameof(DeterministicDispatchService.EnqueueAsync),
            "coordination", "write",
            [
                "start_referral_clock",
                "assign_health_followup",
                "plan_transition"
            ]),

        new(
            "orchestration.status", "DeterministicDispatchService", "orchestration",
            typeof(DeterministicDispatchService),
            nameof(DeterministicDispatchService.ReadStatusAsync),
            "coordination", "read",
            ["read_workflow_status"])
    ];

    private static readonly JsonSerializerOptions WireOptions =
        new(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver =
                new System.Text.Json.Serialization.Metadata
                    .DefaultJsonTypeInfoResolver()
        };

    private static readonly JsonSchemaExporterOptions SchemaOptions =
        new()
        {
            TreatNullObliviousAsNonNullable = true
        };

    private static bool IsInfrastructure(Type type) =>
        type == typeof(CallContext) ||
        type == typeof(ScopedEventRepository) ||
        type == typeof(ScopedRevenueRepository) ||
        type == typeof(CancellationToken);

    private static JsonNode Schema(Type type) =>
        WireOptions.GetJsonSchemaAsNode(
            type, SchemaOptions);

    public static JsonObject CreateSnapshot(
        string instructionDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            instructionDirectory);

        var entries = new JsonArray();

        foreach (var entry in Catalog.OrderBy(
                     e => e.Id, StringComparer.Ordinal))
        {
            var method = entry.Implementation.GetMethods(
                    BindingFlags.Public |
                    BindingFlags.Static |
                    BindingFlags.Instance |
                    BindingFlags.DeclaredOnly)
                .Single(m => m.Name == entry.Method);

            var returnType = method.ReturnType;

            if (!returnType.IsGenericType ||
                returnType.GetGenericTypeDefinition() !=
                    typeof(Task<>))
                throw new InvalidOperationException(
                    $"Unsupported result contract: {entry.Id}");

            var parameters = method.GetParameters();

            var authenticated = parameters.Any(
                p => p.ParameterType == typeof(CallContext));

            if (entry.Purpose != "internal_policy" &&
                !authenticated)
                throw new InvalidOperationException(
                    $"Missing trusted context: {entry.Id}");

            var inputs = new JsonArray();

            foreach (var parameter in parameters.Where(
                         p => !IsInfrastructure(p.ParameterType)))
            {
                inputs.Add(new JsonObject
                {
                    ["name"] = parameter.Name,
                    ["clrType"] = parameter.ParameterType.FullName,
                    ["optional"] = parameter.IsOptional,
                    ["schema"] = Schema(parameter.ParameterType)
                });
            }

            var resultType =
                returnType.GetGenericArguments()[0];

            var instructionFile =
                entry.Instruction + ".v1.md";

            var instruction = File.ReadAllText(
                Path.Combine(
                    instructionDirectory, instructionFile))
                .Replace("\r\n", "\n");

            var instructionHash = Convert.ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(instruction)))
                .ToLowerInvariant();

            var outputSchema = Schema(resultType);

            if (resultType == typeof(DisabledDraftingResult))
            {
                // The disabled result is stronger than a
                // general bool serialization contract.
                outputSchema = JsonNode.Parse(
                    """
                    {
                      "type": "object",
                      "properties": {
                        "ai_disabled": {
                          "type": "boolean",
                          "const": true
                        }
                      },
                      "required": ["ai_disabled"],
                      "additionalProperties": false
                    }
                    """)!;
            }

            entries.Add(new JsonObject
            {
                ["id"] = entry.Id,
                ["agent"] = entry.Agent,
                ["implementation"] =
                    entry.Implementation.FullName,
                ["method"] = entry.Method,
                ["purpose"] = entry.Purpose,
                ["mode"] = entry.Mode,
                ["requiresCallContext"] = authenticated,
                ["instructionFile"] = instructionFile,
                ["instructionSha256"] = instructionHash,
                ["operations"] =
                    JsonSerializer.SerializeToNode(
                        entry.Operations),
                ["inputs"] = inputs,
                ["outputClrType"] = resultType.FullName,
                ["outputSchema"] = outputSchema
            });
        }

        return new JsonObject
        {
            ["contractVersion"] = Version,
            ["executionMode"] = "deterministic",
            ["modelInvocation"] = false,
            ["tools"] = entries
        };
    }
}