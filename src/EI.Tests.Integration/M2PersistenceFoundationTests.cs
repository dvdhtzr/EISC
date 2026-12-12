using EI.Data;
using EI.Data.Records;
using EI.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M2PersistenceFoundationTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 26, 13, 0, 0, TimeSpan.Zero);

    private static EiscDbContext Context(string agency = "AGY-A")
    {
        var options =
            new DbContextOptionsBuilder<EiscDbContext>()
                .UseNpgsql(
                    "Host=127.0.0.1;Port=1;Database=offline_model_only")
                .Options;

        return new EiscDbContext(options, agency);
    }

    [Fact]
    public void Model_contains_core_persistence_tables()
    {
        using var db = Context();

        var tables = db.Model.GetEntityTypes()
            .Select(t => t.GetTableName())
            .ToArray();

        Assert.Contains("agency", tables);
        Assert.Contains("person", tables);
        Assert.Contains("case", tables);
        Assert.Contains("event", tables);
        Assert.Contains("task", tables);
    }

    [Fact]
    public void Agency_filters_are_bound_to_context_instances()
    {
        using var a = Context("AGY-A");
        using var b = Context("AGY-B");

        var queryA = a.Events.ToQueryString();
        var queryB = b.Events.ToQueryString();

        Assert.Contains("agency_id", queryA);
        Assert.Contains("AGY-A", queryA);
        Assert.Contains("AGY-B", queryB);
        Assert.NotEqual(queryA, queryB);
    }

    [Fact]
    public void Cross_agency_insert_is_rejected_before_database_access()
    {
        using var db = Context();

        db.People.Add(new PersonRow
        {
            AgencyId = "AGY-B",
            Id = "PERSON-001",
            Kind = "child",
            CreatedAt = Now,
            CreatedBy = "OSC-001"
        });

        var error = Assert.Throws<InvalidOperationException>(
            () => db.SaveChanges());

        Assert.Contains(
            "Cross-agency persistence", error.Message);
    }

    private static EventRow Event() => new()
    {
        AgencyId = "AGY-A",
        Id = "E01",
        CaseId = "DEMO-001",
        Kind = "contact",
        AuthorId = "OSC-001",
        Channel = "live_phone",
        StartTs = Now,
        EndTs = null,
        BtEffectiveAt = Now,
        StKnownAt = Now.AddMinutes(1),
        CreatedAt = Now,
        CreatedBy = "OSC-001"
    };

    [Fact]
    public void Existing_events_cannot_be_updated_through_context()
    {
        using var db = Context();

        var row = Event();

        db.Events.Attach(row);

        row.Channel = "written";

        var error = Assert.Throws<InvalidOperationException>(
            () => db.SaveChanges());

        Assert.Contains("append-only", error.Message);
    }

    [Fact]
    public async Task Existing_events_cannot_be_deleted_through_context()
    {
        using var db = Context();

        var row = Event();

        db.Events.Attach(row);
        db.Events.Remove(row);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.SaveChangesAsync());

        Assert.Contains("append-only", error.Message);
    }

    [Fact]
    public void Domain_mapping_preserves_distinct_times_and_evidence()
    {
        var stamp = new RecordStamp(
            "AGY-A", Now, "OSC-001");

        var original = new CaseEvent(
            "E02",
            "DEMO-001",
            "staffing_call",
            "OSC-001",
            "STAFFER-001",
            "live_phone",
            Now,
            null,
            new[]
            {
                new ConfirmedFact(
                    "F1",
                    "Synthetic staffing fact",
                    "staffer")
            },
            "BLOB-001",
            Now,
            Now.AddDays(1),
            "E01",
            stamp);

        var restored = EventMapping.ToDomain(
            EventMapping.ToRow(original));

        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.CaseId, restored.CaseId);
        Assert.Equal(original.Stamp, restored.Stamp);
        Assert.Equal(original.Start, restored.Start);
        Assert.Null(restored.End);
        Assert.Equal(original.SourceBlobId, restored.SourceBlobId);
        Assert.Equal(original.PreviousEventId, restored.PreviousEventId);

        Assert.Equal(
            original.BusinessEffectiveAt,
            restored.BusinessEffectiveAt);

        Assert.Equal(
            original.SystemKnownAt,
            restored.SystemKnownAt);

        Assert.NotEqual(
            restored.BusinessEffectiveAt,
            restored.SystemKnownAt);

        Assert.Equal(
            original.ConfirmedFacts.ToArray(),
            restored.ConfirmedFacts.ToArray());
    }

    [Fact]
    public void Generated_migrations_include_database_history_guards()
    {
        using var db = Context();

        // Generates SQL without contacting PostgreSQL.
        // Actual execution is a separate M2 acceptance gate.
        var sql = db.GetService<IMigrator>().GenerateScript();

        Assert.Contains("CREATE TABLE agency", sql);
        Assert.Contains("CREATE TABLE event", sql);
        Assert.Contains("FORCE ROW LEVEL SECURITY", sql);
        Assert.Contains("event_no_update_delete", sql);
        Assert.Contains("event_no_truncate", sql);
        Assert.Contains("event_correction_known_order", sql);
        Assert.Contains("CREATE FUNCTION effective_as_of", sql);
        Assert.Contains("SECURITY INVOKER", sql);
        Assert.Contains(
            "current_setting('eisc.agency_id', true)", sql);
    }
}
