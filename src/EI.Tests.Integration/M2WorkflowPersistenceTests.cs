using EI.Data;
using EI.Data.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M2WorkflowPersistenceTests
{
    private static EiscDbContext Context()
    {
        return new EiscDbContext(
            new DbContextOptionsBuilder<EiscDbContext>()
                .UseNpgsql(
                    "Host=127.0.0.1;Port=1;Database=model_only")
                .Options,
            "AGY-A");
    }

    [Fact]
    public void All_core_tables_are_mapped()
    {
        using var db = Context();

        var tables = db.Model.GetEntityTypes()
            .Select(t => t.GetTableName())
            .ToHashSet();

        string[] required =
        [
            "agency", "person", "user_account", "case",
            "consent", "plan", "service", "authorization",
            "assignment", "event", "task", "billing_line",
            "policy_rule", "audit_event", "blob"
        ];

        foreach (var table in required)
            Assert.Contains(table, tables);

        Assert.All(db.Model.GetEntityTypes(), entity =>
            Assert.NotNull(entity.GetQueryFilter()));
    }

    [Theory]
    [InlineData(typeof(PlanRow))]
    [InlineData(typeof(AuthorizationRow))]
    [InlineData(typeof(ConsentRow))]
    [InlineData(typeof(PolicyRuleRow))]
    public void Versioned_rows_have_composite_primary_keys(Type type)
    {
        using var db = Context();

        var entity = db.Model.FindEntityType(type)!;

        Assert.Equal(
            new[] { "AgencyId", "Id", "Version" },
            entity.FindPrimaryKey()!.Properties
                .Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Consent_scope_includes_service_and_case()
    {
        using var db = Context();

        var entity = db.Model.FindEntityType(typeof(ConsentRow))!;

        Assert.Contains(entity.GetForeignKeys(), fk =>
            fk.PrincipalEntityType.ClrType == typeof(ServiceRow) &&
            fk.Properties.Select(p => p.Name).SequenceEqual(
                new[] { "AgencyId", "CaseId", "ServiceId" }));
    }

    [Fact]
    public void Billing_references_exact_authorization_version()
    {
        using var db = Context();

        var entity = db.Model.FindEntityType(typeof(BillingLineRow))!;

        Assert.Contains(entity.GetForeignKeys(), fk =>
            fk.PrincipalEntityType.ClrType ==
                typeof(AuthorizationRow) &&
            fk.Properties.Any(
                p => p.Name == "AuthorizationVersion"));
    }

    [Fact]
    public void Versioned_records_cannot_be_overwritten()
    {
        using var db = Context();

        var row = new AuthorizationRow
        {
            AgencyId = "AGY-A",
            Id = "AUTH-001",
            ServiceId = "SVC-001",
            Version = 1,
            BalanceUnits = 40
        };

        db.Authorizations.Attach(row);
        row.BalanceUnits = 20;

        var error = Assert.Throws<InvalidOperationException>(
            () => db.SaveChanges());

        Assert.Contains("append-only", error.Message);
    }

    [Fact]
    public void Audit_chain_is_present_in_migrations()
    {
        using var db = Context();

        var sql = db.GetService<IMigrator>().GenerateScript();

        Assert.Contains("eisc_audit_hash", sql);
        Assert.Contains("pg_advisory_xact_lock", sql);
        Assert.Contains("audit_chain_insert", sql);
        Assert.Contains("eisc_verify_audit_chain", sql);
        Assert.Contains("history_no_update_delete", sql);
        Assert.Contains("history_no_truncate", sql);
    }
}
