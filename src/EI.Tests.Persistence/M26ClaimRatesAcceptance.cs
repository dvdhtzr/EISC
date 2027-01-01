using System.Net;
using System.Text.Json;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Rates for evaluations and visits, and the modifier, are proposed and approved like other policy values
    // (design page 12). A modifier that names coordination or telehealth is refused. Every value is invented.
    private static async Task VerifyM26ClaimRatesAsync(NpgsqlConnection admin, string password)
    {
        const string proposer = "M26-SUPERVISOR-A", approver = "M26-SUPERVISOR-B", coordinator = "M26-COORDINATOR";
        await using var host = await BrowserHost.StartAsync(password,
            [(proposer, "supervisor"), (approver, "supervisor"), (coordinator, "coordinator")]);
        const string proposals = PolicyPath + "/proposals";
        static string NewId() => Guid.NewGuid().ToString("N");
        object Value(string id, string rule, string activity, object value) => new
        {
            id, ruleId = rule, activity, source = "Synthetic rate schedule", section = "NYC row",
            effectiveFrom = "2038-10-01", effectiveTo = (string?)null, basis = "invented", value
        };
        var evaluation = new { currency = "USD", coreAmount = 517.52m, supplementalAmount = 310.50m };
        var visits = new
        {
            currency = "USD",
            visits = new[]
            {
                new { discipline = "speech", mode = "home", amountPerVisit = 83.78m, caregiverLogRequired = true },
                new { discipline = "speech", mode = "telehealth", amountPerVisit = 70.00m, caregiverLogRequired = false }
            }
        };
        object Modifier(string[] activities, string[] modes) =>
            new { percent = 4m, zipCodes = new[] { "10451", "10452" }, activities, modes };

        await host.ExpectAsync(HttpStatusCode.Forbidden, coordinator, proposals,
            Value(NewId(), "M26-EVALUATION", "evaluation_rate", evaluation), "A coordinator proposed a rate");
        foreach (var invalid in new[]
        {
            Value(NewId(), "M26-MODIFIER", "rate_modifier", Modifier(["service_coordination"], ["home"])),
            Value(NewId(), "M26-MODIFIER", "rate_modifier", Modifier(["speech"], ["telehealth"])),
            Value(NewId(), "M26-EVALUATION", "evaluation_rate", new { currency = "USD", coreAmount = 517.52m }),
            Value(NewId(), "M26-VISITS", "direct_service_rate", new { currency = "USD", visits = Array.Empty<object>() })
        })
            await host.ExpectAsync(HttpStatusCode.BadRequest, proposer, proposals, invalid, "An unusable rate was accepted");

        // Each value takes effect only once another supervisor approves it.
        var approved = new Dictionary<string, JsonElement>();
        foreach (var (rule, activity, value) in new (string, string, object)[]
        {
            ("M26-EVALUATION", "evaluation_rate", evaluation),
            ("M26-VISITS", "direct_service_rate", visits),
            ("M26-MODIFIER", "rate_modifier", Modifier(["core_evaluation", "speech"], ["home", "community"]))
        })
        {
            var id = NewId();
            await host.ExpectAsync(HttpStatusCode.OK, proposer, proposals, Value(id, rule, activity, value), "Not proposed");
            Check(await Count(admin, $"SELECT count(*) FROM policy_rule WHERE id='{rule}'") == 0, rule + " took effect early.");
            await host.ExpectAsync(HttpStatusCode.Forbidden, proposer, $"{proposals}/{id}/decision",
                new { decision = "approved", reason = "Checked my own value" }, "The proposer approved");
            var view = await host.ExpectAsync(HttpStatusCode.OK, approver, $"{proposals}/{id}/decision",
                new { decision = "approved", reason = "Checked against the synthetic schedule" }, "Not approved");
            approved[activity] = view.GetProperty("rules").EnumerateArray().Single(r => r.GetProperty("id").GetString() == rule);
        }

        Check(approved["evaluation_rate"].GetProperty("value").GetProperty("coreAmount").GetDecimal() == 517.52m &&
            approved["direct_service_rate"].GetProperty("value").GetProperty("visits")[0]
                .GetProperty("caregiverLogRequired").GetBoolean() &&
            approved["rate_modifier"].GetProperty("value").GetProperty("percent").GetDecimal() == 4m,
            "An approved rate lost its value.");
        // A second rule for the same activity and dates is refused, as for every value.
        await host.ConflictAsync("policy_period_overlaps", proposer, proposals,
            Value(NewId(), "M26-OTHER", "evaluation_rate", evaluation));

        Console.WriteLine("M26_CLAIM_RATES_PASS");
    }
}
