using System.Text.RegularExpressions;
using EI.Data.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EI.Data;

// Infrastructure context only. Runtime repositories must derive
// the agency from trusted install configuration and independently
// enforce role, assignment, record-kind and purpose authorization.
// The context alone is not an authentication boundary.

public sealed partial class EiscDbContext : DbContext
{
    public EiscDbContext(
        DbContextOptions<EiscDbContext> options,
        string agencyId) : base(options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);
        AgencyId = agencyId;
    }

    public string AgencyId { get; }

    public DbSet<AgencyRow> Agencies => Set<AgencyRow>();
    public DbSet<PersonRow> People => Set<PersonRow>();
    public DbSet<CaseRow> Cases => Set<CaseRow>();
    public DbSet<EventRow> Events => Set<EventRow>();
    public DbSet<TaskRow> Tasks => Set<TaskRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var agency = model.Entity<AgencyRow>();

        ConfigureColumns(agency, "agency");

        agency.HasKey(x => x.Id);

        agency.HasIndex(x => x.Singleton)
            .IsUnique();

        agency.ToTable("agency", t =>
        {
            t.HasCheckConstraint(
                "ck_agency_singleton",
                "singleton = true");

            t.HasCheckConstraint(
                "ck_agency_identity",
                "agency_id = id");
        });

        var person = ConfigureTenantRow<PersonRow>(
            model, "person");

        var cases = ConfigureTenantRow<CaseRow>(
            model, "case");

        cases.HasOne<PersonRow>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.AgencyId,
                x.ChildId
            })
            .OnDelete(DeleteBehavior.Restrict);

        var events = ConfigureTenantRow<EventRow>(
            model, "event");

        events.Property(x => x.ConfirmedFacts)
            .HasColumnType("jsonb");

        events.Property(x => x.PaponeJson).HasColumnType("jsonb");

        events.HasOne<CaseRow>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.AgencyId,
                x.CaseId
            })
            .OnDelete(DeleteBehavior.Restrict);

        events.HasOne<PersonRow>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.AgencyId,
                x.ParticipantId
            })
            .OnDelete(DeleteBehavior.Restrict);

        // Corrections cannot link to another case or agency.
        events.HasAlternateKey(x => new
        {
            x.AgencyId,
            x.CaseId,
            x.Id
        });

        events.HasOne<EventRow>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.AgencyId,
                x.CaseId,
                x.PrevEventId
            })
            .HasPrincipalKey(x => new
            {
                x.AgencyId,
                x.CaseId,
                x.Id
            })
            .OnDelete(DeleteBehavior.Restrict);

        // Linear correction history: only one successor.
        events.HasIndex(x => new
        {
            x.AgencyId,
            x.CaseId,
            x.PrevEventId
        })
        .IsUnique()
        .HasFilter("prev_event_id IS NOT NULL");

        events.HasIndex(x => new
        {
            x.AgencyId,
            x.CaseId,
            x.StKnownAt
        });

        events.ToTable("event", t =>
        {
            t.HasCheckConstraint(
                "ck_event_not_self_correction",
                "prev_event_id IS NULL OR prev_event_id <> id");

            t.HasCheckConstraint(
                "ck_event_facts_array",
                "jsonb_typeof(confirmed_facts) = 'array'");
        });

        var tasks = ConfigureTenantRow<TaskRow>(
            model, "task");

        tasks.HasOne<CaseRow>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.AgencyId,
                x.CaseId
            })
            .OnDelete(DeleteBehavior.Restrict);

        tasks.HasOne<EventRow>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.AgencyId,
                x.CaseId,
                x.ClosingEvidenceEventId
            })
            .HasPrincipalKey(x => new
            {
                x.AgencyId,
                x.CaseId,
                x.Id
            })
            .OnDelete(DeleteBehavior.Restrict);

        ConfigureWorkflowRows(model);
        ConfigureEventRequests(model);
    }

    private EntityTypeBuilder<T> ConfigureTenantRow<T>(
        ModelBuilder model,
        string table)
        where T : class, IIdentifiedAgencyRow
    {
        var entity = model.Entity<T>();

        ConfigureColumns(entity, table);

        entity.HasKey(
            nameof(IAgencyRow.AgencyId),
            nameof(IIdentifiedAgencyRow.Id));

        entity.HasOne<AgencyRow>()
            .WithMany()
            .HasForeignKey(nameof(IAgencyRow.AgencyId))
            .OnDelete(DeleteBehavior.Restrict);

        return entity;
    }

    private void ConfigureColumns<T>(
        EntityTypeBuilder<T> entity,
        string table)
        where T : class, IIdentifiedAgencyRow
    {
        entity.ToTable(table);

        foreach (var property in entity.Metadata.GetProperties())
        {
            var name = Regex.Replace(
                property.Name, "([a-z0-9])([A-Z])", "$1_$2")
                .ToLowerInvariant();

            property.SetColumnName(name);
        }

        entity.HasQueryFilter(
            row => EF.Property<string>(
                row, nameof(IAgencyRow.AgencyId)) == AgencyId);

        entity.Property(x => x.AgencyId).IsRequired();
        entity.Property(x => x.Id).IsRequired();
        entity.Property(x => x.CreatedBy).IsRequired();

        entity.Property(x => x.CreatedAt)
            .HasColumnType("timestamp with time zone");
    }

    private void ValidateChanges()
    {
        ChangeTracker.DetectChanges();

        foreach (var entry in ChangeTracker.Entries<IAgencyRow>())
        {
            if (entry.State is not (
                EntityState.Added or
                EntityState.Modified or
                EntityState.Deleted))
                continue;

            var row = entry.Entity;

            if (!StringComparer.Ordinal.Equals(
                row.AgencyId, AgencyId))
                throw new InvalidOperationException(
                    "Cross-agency persistence is forbidden.");

            if (entry.State != EntityState.Added)
            {
                var originalAgency = entry.Property(
                    nameof(IAgencyRow.AgencyId)).OriginalValue;

                if (!Equals(originalAgency, AgencyId))
                    throw new InvalidOperationException(
                        "Agency ownership cannot be changed.");
            }

            if ((row is EventRow or AuditEventRow or EventRequestRow or
                 PlanRow or AuthorizationRow or ConsentRow or PolicyRuleRow) &&
                entry.State != EntityState.Added)
                throw new InvalidOperationException(
                    "Events are append-only; insert a correction.");

            ArgumentException.ThrowIfNullOrWhiteSpace(
                row.CreatedBy);

            if (row.CreatedAt == default ||
                row.CreatedAt.Offset != TimeSpan.Zero)
                throw new InvalidOperationException(
                    "A nondefault UTC creation timestamp is required.");

            if (row is EventRow history)
            {
                if (history.BtEffectiveAt == default ||
                    history.StKnownAt == default ||
                    history.BtEffectiveAt.Offset != TimeSpan.Zero ||
                    history.StKnownAt.Offset != TimeSpan.Zero)
                    throw new InvalidOperationException(
                        "Both event timestamps must be supplied in UTC.");
            }
        }
    }

    public override int SaveChanges(
        bool acceptAllChangesOnSuccess)
    {
        ValidateChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        ValidateChanges();

        return base.SaveChangesAsync(
            acceptAllChangesOnSuccess,
            cancellationToken);
    }
}
