using EI.Data.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EI.Data;

public sealed partial class EiscDbContext
{
    public DbSet<UserAccountRow> UserAccounts => Set<UserAccountRow>();
    public DbSet<BlobRow> Blobs => Set<BlobRow>();
    public DbSet<PlanRow> Plans => Set<PlanRow>();
    public DbSet<ServiceRow> Services => Set<ServiceRow>();
    public DbSet<AuthorizationRow> Authorizations => Set<AuthorizationRow>();
    public DbSet<ConsentRow> Consents => Set<ConsentRow>();
    public DbSet<AssignmentRow> Assignments => Set<AssignmentRow>();
    public DbSet<PolicyRuleRow> PolicyRules => Set<PolicyRuleRow>();
    public DbSet<BillingLineRow> BillingLines => Set<BillingLineRow>();
    public DbSet<AuditEventRow> AuditEvents => Set<AuditEventRow>();

    private EntityTypeBuilder<T> Versioned<T>(
        ModelBuilder model, string table)
        where T : class, IIdentifiedAgencyRow
    {
        var entity = model.Entity<T>();

        ConfigureColumns(entity, table);

        entity.HasKey("AgencyId", "Id", "Version");

        entity.HasOne<AgencyRow>()
            .WithMany()
            .HasForeignKey("AgencyId")
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable(table, t =>
            t.HasCheckConstraint(
                "ck_" + table + "_version",
                "version >= 1"));

        return entity;
    }

    private static void Link<T, TPrincipal>(
        EntityTypeBuilder<T> entity,
        string[] foreign,
        string[] principal)
        where T : class
        where TPrincipal : class
    {
        entity.HasOne<TPrincipal>()
            .WithMany()
            .HasForeignKey(foreign)
            .HasPrincipalKey(principal)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private void ConfigureWorkflowRows(ModelBuilder model)
    {
        string[] agencyKey = ["AgencyId", "Id"];

        var users = ConfigureTenantRow<UserAccountRow>(
            model, "user_account");

        Link<UserAccountRow, PersonRow>(
            users, ["AgencyId", "PersonId"], agencyKey);

        users.HasIndex(x => new { x.AgencyId, x.Username })
            .IsUnique();

        users.ToTable("user_account", t =>
            t.HasCheckConstraint(
                "ck_user_disabled_or_credentials",
                "disabled_at IS NOT NULL OR " +
                "(argon2_hash IS NOT NULL AND totp_secret IS NOT NULL)"));

        var blobs = ConfigureTenantRow<BlobRow>(
            model, "blob");

        blobs.HasIndex(x => new { x.AgencyId, x.Bucket, x.Hash })
            .IsUnique();

        blobs.ToTable("blob", t =>
        {
            t.HasCheckConstraint(
                "ck_blob_hash",
                "hash ~ '^[0-9a-f]{64}$'");

            t.HasCheckConstraint(
                "ck_blob_length",
                "length_bytes >= 0");

            t.HasCheckConstraint(
                "ck_blob_bucket",
                "bucket IN ('originals','exports','corpus','backups')");
        });

        var plans = Versioned<PlanRow>(model, "plan");

        plans.HasAlternateKey(
            "AgencyId", "CaseId", "Id", "Version");

        Link<PlanRow, CaseRow>(
            plans, ["AgencyId", "CaseId"], agencyKey);

        Link<PlanRow, BlobRow>(
            plans, ["AgencyId", "DocumentBlobId"], agencyKey);

        plans.ToTable("plan", t =>
            t.HasCheckConstraint(
                "ck_plan_period",
                "effective_to IS NULL OR effective_to >= effective_from"));

        var services = ConfigureTenantRow<ServiceRow>(
            model, "service");

        services.HasAlternateKey("AgencyId", "CaseId", "Id");

        Link<ServiceRow, PlanRow>(
            services,
            ["AgencyId", "CaseId", "PlanId", "PlanVersion"],
            ["AgencyId", "CaseId", "Id", "Version"]);

        Link<ServiceRow, EventRow>(
            services,
            ["AgencyId", "CaseId", "FirstVisitEvidenceEventId"],
            ["AgencyId", "CaseId", "Id"]);

        services.ToTable("service", t =>
        {
            t.HasCheckConstraint(
                "ck_service_duration",
                "duration_minutes > 0");

            t.HasCheckConstraint(
                "ck_service_authorization_pointer",
                "(authorization_id IS NULL) = " +
                "(authorization_version IS NULL)");

            t.HasCheckConstraint(
                "ck_service_first_visit_evidence",
                "(first_visit_on IS NULL) = " +
                "(first_visit_evidence_event_id IS NULL)");
        });

        var authorizations = Versioned<AuthorizationRow>(
            model, "authorization");

        authorizations.HasAlternateKey(
            "AgencyId", "ServiceId", "Id", "Version");

        Link<AuthorizationRow, ServiceRow>(
            authorizations,
            ["AgencyId", "ServiceId"],
            agencyKey);

        Link<ServiceRow, AuthorizationRow>(
            services,
            ["AgencyId", "Id", "AuthorizationId", "AuthorizationVersion"],
            ["AgencyId", "ServiceId", "Id", "Version"]);

        authorizations.ToTable("authorization", t =>
        {
            t.HasCheckConstraint(
                "ck_authorization_period",
                "end_date >= start_date");

            t.HasCheckConstraint(
                "ck_authorization_balance",
                "balance_units >= 0");
        });

        var consents = Versioned<ConsentRow>(model, "consent");

        Link<ConsentRow, ServiceRow>(
            consents,
            ["AgencyId", "CaseId", "ServiceId"],
            ["AgencyId", "CaseId", "Id"]);

        Link<ConsentRow, PersonRow>(
            consents, ["AgencyId", "SignerId"], agencyKey);

        Link<ConsentRow, BlobRow>(
            consents, ["AgencyId", "EvidenceBlobId"], agencyKey);

        consents.ToTable("consent", t =>
        {
            t.HasCheckConstraint(
                "ck_consent_scope",
                "cardinality(recipients) > 0 AND cardinality(fields) > 0");

            t.HasCheckConstraint(
                "ck_consent_revocation",
                "revoked_at IS NULL OR revoked_at >= signed_at");
        });

        var assignments = ConfigureTenantRow<AssignmentRow>(
            model, "assignment");

        Link<AssignmentRow, CaseRow>(
            assignments, ["AgencyId", "CaseId"], agencyKey);

        Link<AssignmentRow, UserAccountRow>(
            assignments, ["AgencyId", "AgencyUserId"], agencyKey);

        Link<AssignmentRow, UserAccountRow>(
            assignments, ["AgencyId", "ApproverId"], agencyKey);

        assignments.ToTable("assignment", t =>
            t.HasCheckConstraint(
                "ck_assignment_period",
                "\"end\" IS NULL OR \"end\" >= \"start\""));

        var policies = Versioned<PolicyRuleRow>(
            model, "policy_rule");

        policies.Property(x => x.RuleJson).HasColumnType("jsonb");

        policies.ToTable("policy_rule", t =>
        {
            t.HasCheckConstraint(
                "ck_policy_period",
                "effective_to IS NULL OR effective_to >= effective_from");

            t.HasCheckConstraint(
                "ck_policy_json",
                "jsonb_typeof(rule_json) = 'object'");
        });

        var billing = ConfigureTenantRow<BillingLineRow>(
            model, "billing_line");

        billing.HasAlternateKey(
            "AgencyId", "CaseId", "ServiceId", "Id");

        Link<BillingLineRow, ServiceRow>(
            billing,
            ["AgencyId", "CaseId", "ServiceId"],
            ["AgencyId", "CaseId", "Id"]);

        Link<BillingLineRow, AuthorizationRow>(
            billing,
            ["AgencyId", "ServiceId", "AuthorizationId",
             "AuthorizationVersion"],
            ["AgencyId", "ServiceId", "Id", "Version"]);

        Link<BillingLineRow, BillingLineRow>(
            billing,
            ["AgencyId", "CaseId", "ServiceId",
             "PreviousBillingLineId"],
            ["AgencyId", "CaseId", "ServiceId", "Id"]);

        billing.Property(x => x.Amount).HasPrecision(18, 2);
        billing.Property(x => x.PaidAmount).HasPrecision(18, 2);

        billing.ToTable("billing_line", t =>
        {
            t.HasCheckConstraint(
                "ck_billing_counts",
                "computed_minutes >= 0 AND " +
                "counted_minutes >= 0 AND units >= 0");

            t.HasCheckConstraint(
                "ck_billing_not_self_correction",
                "previous_billing_line_id IS NULL OR " +
                "previous_billing_line_id <> id");
        });

        var audit = ConfigureTenantRow<AuditEventRow>(
            model, "audit_event");

        Link<AuditEventRow, UserAccountRow>(
            audit, ["AgencyId", "ActorId"], agencyKey);

        audit.HasIndex(x => new { x.AgencyId, x.Sequence })
            .IsUnique();

        audit.Property(x => x.Sequence).ValueGeneratedOnAdd();
        audit.Property(x => x.PrevHash).ValueGeneratedOnAdd();
        audit.Property(x => x.EntryHash).ValueGeneratedOnAdd();

        audit.ToTable("audit_event", t =>
        {
            t.HasCheckConstraint(
                "ck_audit_sequence",
                "sequence > 0");

            t.HasCheckConstraint(
                "ck_audit_hashes",
                "request_hash ~ '^[0-9a-f]{64}$' AND " +
                "entry_hash ~ '^[0-9a-f]{64}$' AND " +
                "(prev_hash IS NULL OR prev_hash ~ '^[0-9a-f]{64}$')");
        });

        Link<CaseRow, UserAccountRow>(
            model.Entity<CaseRow>(),
            ["AgencyId", "AssignedCoordinatorId"], agencyKey);

        Link<EventRow, UserAccountRow>(
            model.Entity<EventRow>(),
            ["AgencyId", "AuthorId"], agencyKey);

        Link<EventRow, BlobRow>(
            model.Entity<EventRow>(),
            ["AgencyId", "SourceBlobId"], agencyKey);

        Link<TaskRow, UserAccountRow>(
            model.Entity<TaskRow>(),
            ["AgencyId", "OwnerId"], agencyKey);

        Link<TaskRow, ServiceRow>(
            model.Entity<TaskRow>(),
            ["AgencyId", "CaseId", "ServiceId"],
            ["AgencyId", "CaseId", "Id"]);
    }
}
