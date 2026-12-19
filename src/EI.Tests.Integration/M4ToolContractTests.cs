using System.Text.Json;
using System.Text.Json.Nodes;
using EI.Agents;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M4ToolContractTests
{
    private static string InstructionDirectory =>
        Path.Combine(
            AppContext.BaseDirectory, "Prompts");

    private static JsonObject CurrentSnapshot() =>
        M4ToolContracts.CreateSnapshot(
            InstructionDirectory);

    [Fact]
    public void Compiled_tool_contracts_match_committed_lock()
    {
        var actual = CurrentSnapshot();

        // Explicit initial creation only. No normal test
        // or CI run is allowed to regenerate the lock.
        var initialCreation = Environment.GetEnvironmentVariable(
            "EISC_M4_CREATE_CONTRACT_LOCK");

        if (!string.IsNullOrWhiteSpace(initialCreation))
        {
            using var stream = new FileStream(
                initialCreation,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);

            using var writer = new Utf8JsonWriter(
                stream,
                new JsonWriterOptions
                {
                    Indented = true
                });

            actual.WriteTo(writer);
            writer.Flush();

            return;
        }

        var expectedPath = Path.Combine(
            AppContext.BaseDirectory,
            "Schemas",
            M4ToolContracts.Version + ".json");

        Assert.True(
            File.Exists(expectedPath),
            "Committed M4 tool contract lock is missing.");

        var expected = JsonNode.Parse(
            File.ReadAllText(expectedPath));

        Assert.True(
            JsonNode.DeepEquals(expected, actual),
            "M4 tool contract drift detected. " +
            "Review and explicitly version the changed contract.");
    }

    [Fact]
    public void Catalog_covers_all_required_agent_names()
    {
        var snapshot = CurrentSnapshot();
        var tools = snapshot["tools"]!.AsArray();

        var expectedAgents = new[]
        {
            "IntakeAgent",
            "EvaluationAgent",
            "StaffingAgent",
            "DocumentationAgent",
            "BillingAgent",
            "RevenueAgent",
            "ReviewAgent",
            "TransitionAgent",
            "AuditAgent",
            "DraftingAgent"
        };

        var represented = tools
            .Select(t => t!["agent"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);

        Assert.All(
            expectedAgents,
            name => Assert.Contains(name, represented));

        var identifiers = tools
            .Select(t => t!["id"]!.GetValue<string>())
            .ToArray();

        Assert.Equal(
            identifiers.Length,
            identifiers.Distinct(
                StringComparer.Ordinal).Count());

        Assert.All(tools, tool =>
        {
            Assert.NotNull(tool!["outputSchema"]);
            Assert.NotNull(tool["inputs"]);
            Assert.NotNull(tool["instructionSha256"]);

            if (tool["purpose"]!.GetValue<string>() !=
                "internal_policy")
                Assert.True(
                    tool["requiresCallContext"]!
                        .GetValue<bool>());
        });

        Assert.False(
            snapshot["modelInvocation"]!.GetValue<bool>());
    }

    [Fact]
    public void Privileged_context_is_not_an_input_schema()
    {
        var snapshot = CurrentSnapshot();

        foreach (var tool in snapshot["tools"]!.AsArray())
        {
            foreach (var input in tool!["inputs"]!.AsArray())
            {
                var clrType =
                    input!["clrType"]!.GetValue<string>();

                Assert.DoesNotContain("CallContext", clrType);
                Assert.DoesNotContain("Repository", clrType);
                Assert.DoesNotContain(
                    "CancellationToken", clrType);
            }
        }
    }

    [Fact]
    public void Contract_drift_comparison_detects_changed_schema()
    {
        var original = CurrentSnapshot();
        var changed = original.DeepClone();

        var first = changed["tools"]!
            .AsArray()[0]!.AsObject();

        first["outputSchema"] = new JsonObject
        {
            ["type"] = "string"
        };

        Assert.False(
            JsonNode.DeepEquals(original, changed));
    }

    [Fact]
    public async Task Disabled_drafting_matches_strict_locked_shape()
    {
        var actual = await DraftingAgent.EvaluateDisabledAsync(
            "synthetic-contract-check");

        var json = JsonSerializer.SerializeToNode(actual)!;

        Assert.Single(json.AsObject());

        Assert.True(
            json["ai_disabled"]!.GetValue<bool>());

        var catalog = CurrentSnapshot()["tools"]!.AsArray();

        var disabled = catalog.Single(t =>
            t!["id"]!.GetValue<string>() ==
                "drafting.disabled_policy");

        Assert.True(
            disabled!["outputSchema"]!
                ["properties"]!
                ["ai_disabled"]!
                ["const"]!.GetValue<bool>());
    }
}