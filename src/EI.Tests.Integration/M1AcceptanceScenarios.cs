using System.Globalization;
using System.Text.Json;
using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Integration;

internal static class M1AcceptanceScenarios
{
    private static JsonDocument Load() =>
        JsonDocument.Parse(File.ReadAllText(
            Path.Combine(
                AppContext.BaseDirectory,
                "acceptance",
                "EI_Synthetic_Cases.json")));

    private static DateOnly Day(string text) =>
        DateOnly.ParseExact(
            text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset Instant(string text) =>
        DateTimeOffset.Parse(
            text, CultureInfo.InvariantCulture);

    private static string Text(JsonElement element, string name) =>
        element.GetProperty(name).GetString()!;

    private static JsonElement CaseFixture(JsonElement root) =>
        root.GetProperty("cases").EnumerateArray()
            .Single(c => Text(c, "id") == "DEMO-001");

    private static JsonElement Scenario(
        JsonElement root, string test) =>
        root.GetProperty("m1_scenarios").GetProperty(test);

    private static CaseRecord ReadCase(JsonElement root)
    {
        var c = CaseFixture(root);
        var referral = Day(Text(c, "referral_date"));

        var stamp = new RecordStamp(
            Text(root.GetProperty("agency"), "id"),
            new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero),
            "OSC-001");

        return new CaseRecord(
            Text(c, "id"),
            Text(c.GetProperty("child"), "id"),
            null,
            referral,
            "OSC-001",
            "active",
            stamp);
    }

    internal static void T03()
    {
        using var fixture = Load();

        var root = fixture.RootElement;
        var c = ReadCase(root);
        var s = Scenario(root, "T03");

        var health = new HealthEvidence(
            c.Stamp.AgencyId,
            c.Id,
            "HEALTH-001",
            "SYNTHETIC-HEALTH",
            s.GetProperty("health_evidence_signed").GetBoolean(),
            s.GetProperty("health_evidence_verified").GetBoolean());

        var result = EvaluationRules.EvaluateHealthEvidence(
            c, new[] { health }, Text(s, "followup_owner_id"));

        Assert.True(result.Blocked);
        Assert.Equal(
            "missing_signed_health_evidence", result.Reason);
        Assert.Equal(
            Text(s, "followup_owner_id"), result.FollowupOwnerId);

        var verified = health with
        {
            Signed = true,
            Verified = true
        };

        var released = EvaluationRules.EvaluateHealthEvidence(
            c, new[] { verified }, Text(s, "followup_owner_id"));

        Assert.False(released.Blocked);
        Assert.Null(released.FollowupOwnerId);
    }

    internal static void T05()
    {
        using var fixture = Load();

        var root = fixture.RootElement;
        var c = ReadCase(root);
        var s = Scenario(root, "T05");
        var target = Text(s, "missing_end_event_id");

        var events = CaseFixture(root).GetProperty("events")
            .EnumerateArray().Select(e =>
            {
                var id = Text(e, "id");
                var start = Instant(Text(e, "start"));
                DateTimeOffset? end = id == target
                    ? null
                    : Instant(Text(e, "end"));

                return new CaseEvent(
                    id, c.Id, Text(e, "kind"),
                    "OSC-001", null, "recorded",
                    start, end,
                    Array.Empty<ConfirmedFact>(),
                    null, start, start, null, c.Stamp);
            }).ToArray();

        var snapshot = new CaseSnapshot(c, events);

        var first = events.Single(e => e.Id == "E01");
        var incomplete = events.Single(e => e.Id == target);

        var verified = new VerifiedIntervalEvidence(
            c.Stamp.AgencyId, c.Id, first.Id,
            first.Start!.Value, first.End!.Value,
            "SYNTHETIC-VERIFIED-E01", true);

        // A subsequent event and other logged timestamps are
        // available, but cannot establish E02's missing end.
        Assert.Contains(events, e => e.Id == "E03");
        Assert.Null(incomplete.End);

        var decision = BillingHoldRules.Evaluate(
            snapshot,
            new[] { first.Id, incomplete.Id },
            new[] { verified });

        Assert.True(decision.OnHold);
        var hold = Assert.Single(decision.Holds);

        Assert.Equal(target, hold.EventId);
        Assert.Equal(
            Text(s, "expected_hold_reason"), hold.Reason);

        // Pure evaluation must not complete or alter the record.
        Assert.Null(incomplete.End);
    }

    internal static void T07()
    {
        using var fixture = Load();

        var root = fixture.RootElement;
        var c = ReadCase(root);
        var s = Scenario(root, "T07");

        var optOut = new WrittenOptOut(
            c.Stamp.AgencyId,
            c.Id,
            Instant(Text(s, "written_opt_out_received")),
            Text(s, "evidence_blob_id"),
            true);

        var work = new[]
        {
            new TransitionWork(
                "NOTIFY", TransitionWorkKind.CpseNotification),
            new TransitionWork(
                "FAMILY", TransitionWorkKind.FamilyPlanning),
            new TransitionWork(
                "ELIGIBILITY", TransitionWorkKind.EligibilityReview)
        };

        var decision = TransitionRules.EvaluateNotification(
            c,
            Instant(Text(s, "notification_review_at")),
            new[] { optOut },
            work);

        Assert.False(decision.NotificationAllowed);
        Assert.Equal("written_opt_out", decision.Reason);
        Assert.Equal("NOTIFY", Assert.Single(decision.BlockedWork).Id);

        Assert.Equal(
            new[] { "FAMILY", "ELIGIBILITY" },
            decision.ContinuingWork.Select(t => t.Id).ToArray());
    }

    internal static void T10()
    {
        using var fixture = Load();

        var root = fixture.RootElement;
        var c = ReadCase(root);
        var s = Scenario(root, "T10");

        var effective = Day(Text(s, "effective_on"));
        var signed = Instant(Text(s, "parent_signed_at"));
        var approved = Instant(Text(s, "approval_at"));

        var original = new AuthorizationRecord(
            Text(s, "authorization_id"),
            Text(s, "service_id"),
            new DateWindow(
                new DateOnly(2026, 10, 12),
                new DateOnly(2027, 3, 31)),
            s.GetProperty("original_units").GetInt32(),
            s.GetProperty("original_version").GetInt32(),
            c.Stamp);

        var request = new ParentSignedChange(
            c.Stamp.AgencyId,
            original.ServiceId,
            original.Id,
            original.Version,
            signed,
            "PRN-001",
            "SYNTHETIC-SIGNATURE",
            Text(s, "requested_frequency"),
            true,
            true);

        var replacement = new AuthorizationRecord(
            original.Id,
            original.ServiceId,
            new DateWindow(effective, original.Period.End),
            s.GetProperty("replacement_units").GetInt32(),
            original.Version + 1,
            c.Stamp);

        var approval = new ApprovedAuthorizationChange(
            replacement,
            effective,
            approved,
            approved,
            "EIOD-001",
            "SYNTHETIC-APPROVAL",
            true,
            request);

        var signedOnly = AuthorizationRules.Evaluate(
            original, request, null,
            effective, signed.AddDays(1));

        Assert.False(signedOnly.ChangeEffective);
        Assert.Same(original, signedOnly.Current);

        var beforeEffective = AuthorizationRules.Evaluate(
            original, request, approval,
            effective.AddDays(-1), approved.AddDays(1));

        Assert.False(beforeEffective.ChangeEffective);
        Assert.Same(original, beforeEffective.Current);

        var effectiveChange = AuthorizationRules.Evaluate(
            original, request, approval,
            effective, approved.AddDays(4));

        Assert.True(effectiveChange.ChangeEffective);
        Assert.Same(replacement, effectiveChange.Current);

        Assert.Equal(
            s.GetProperty("original_units").GetInt32(),
            original.BalanceUnits);

        Assert.Equal(
            s.GetProperty("replacement_units").GetInt32(),
            effectiveChange.Current.BalanceUnits);

        Assert.Equal(1, original.Version);
        Assert.Equal(2, effectiveChange.Current.Version);
    }
}
