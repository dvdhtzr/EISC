namespace EI.Data.Records;

public sealed class EventRequestRow : IIdentifiedAgencyRow
{
    public string AgencyId { get; set; } = "";
    public string Id { get; set; } = "";
    public string ActorId { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public string ResultEventId { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
