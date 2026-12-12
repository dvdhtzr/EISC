using EI.Data.Records;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class EiscDbContext
{
    public DbSet<EventRequestRow> EventRequests =>
        Set<EventRequestRow>();

    private void ConfigureEventRequests(ModelBuilder model)
    {
        var requests = ConfigureTenantRow<EventRequestRow>(
            model, "event_request");

        Link<EventRequestRow, UserAccountRow>(
            requests,
            ["AgencyId", "ActorId"],
            ["AgencyId", "Id"]);

        Link<EventRequestRow, EventRow>(
            requests,
            ["AgencyId", "CaseId", "ResultEventId"],
            ["AgencyId", "CaseId", "Id"]);

        requests.ToTable("event_request", table =>
            table.HasCheckConstraint(
                "ck_event_request_hash",
                "request_hash ~ '^[0-9a-f]{64}$'"));
    }
}
