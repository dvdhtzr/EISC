namespace EI.Data;

public sealed record BillingWorkspaceItem(
    string LineId,string CaseId,string ServiceId,
    DateOnly ServiceDate,int Revision,string State);

public sealed partial class ScopedRevenueRepository
{
    private static Task<List<BillingWorkspaceItem>> ReadBillingItemsAsync(
        Session s,string lineId) =>
        s.Query(
            """
            SELECT l.id,l.case_id,l.service_id,l.service_date,
                   r.revision,r.state
            FROM revenue_line l
            JOIN service v
              ON v.agency_id=l.agency_id AND v.id=l.service_id
             AND v.case_id=l.case_id
            JOIN LATERAL (
                SELECT revision,state FROM revenue_revision x
                WHERE x.agency_id=l.agency_id AND x.line_id=l.id
                ORDER BY revision DESC LIMIT 1
            ) r ON true
            WHERE l.agency_id=@agency
              AND v.discipline='service_coordination'
              AND (@line='' OR l.id=@line)
              AND EXISTS (
                  SELECT 1 FROM assignment a
                  WHERE a.agency_id=l.agency_id
                    AND a.case_id=l.case_id
                    AND a.agency_user_id=@actor
                    AND a.role='biller' AND a.scope='billing'
                    AND a."start"<=@now
                    AND (a."end" IS NULL OR a."end">@now)
              )
            ORDER BY l.service_date DESC,l.id
            """,
            r => new BillingWorkspaceItem(
                r.GetString(0),r.GetString(1),r.GetString(2),
                r.GetFieldValue<DateOnly>(3),r.GetInt32(4),r.GetString(5)),
            ("agency",s.Identity.AgencyId),
            ("actor",s.Identity.ActorId),
            ("now",s.Now),("line",lineId));

    private static async Task<BillingWorkspaceItem> ResolveBillingItemAsync(
        Session s,string lineId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lineId);

        var rows = await ReadBillingItemsAsync(s,lineId);
        if (rows.Count!=1)
            throw new UnauthorizedAccessException("Billing line unavailable.");

        var item = rows[0];
        await RequireBillingScopeAsync(s,item.CaseId,item.ServiceId);
        return item;
    }

    public Task<object> ReadBillingLineAsync(
        RepositoryIdentity identity,string lineId,
        CancellationToken ct = default) =>
        BillingTransaction<object>(identity,async s =>
        {
            var binding = await ResolveBillingItemAsync(s,lineId);

            var line = await Load(
                s,binding.CaseId,binding.ServiceId,binding.LineId);

            var calculation = line.Calculation;

            // Use the immutable calculation snapshot, not
            // today's potentially superseded event versions.
            var traceIds = calculation.Trace
                .Select(t => t.EventId)
                .ToHashSet(StringComparer.Ordinal);

            var sourceEntries = calculation.SourceSnapshot.Events
                .Where(e => traceIds.Contains(e.Id))
                .Select(e => new
                {
                    e.Id,
                    e.Kind,
                    e.Channel,
                    e.AuthorId,
                    e.Start,
                    e.End,
                    e.PreviousEventId,
                    e.SourceBlobId,
                    recordedMinutes =
                        e.Start is { } start &&
                        e.End is { } end &&
                        end >= start
                            ? (decimal?)(end-start).TotalMinutes
                            : null
                }).ToArray();
            var overview = (await ReadOverviewAsync(
                s,[binding])).Single();
            var evidence = await EvidenceFor(
                s,binding.CaseId,binding.ServiceId);

            var registeredEvidence = evidence
                .Where(e => overview.OpenEvidence.Contains(e.Id))
                .Select(e => new {
                    e.Id,e.Kind,sourceBlobId=e.BlobId,
                    e.EventId,e.EffectiveAt,e.CreatedAt,
                    amount=e.Payload.TryGetProperty("amount",out var amount)
                        ? (decimal?)amount.GetDecimal() : null
                }).ToArray();

            var references = (await s.Query(
                """
                SELECT id,source_reference,review_note,created_by
                FROM revenue_evidence
                WHERE case_id=@case AND payload->>'lineId'=@line
                """,
                r => (Id:r.GetString(0),
                    Reference:r.IsDBNull(1) ? null : r.GetString(1),
                    Note:r.IsDBNull(2) ? null : r.GetString(2),
                    Reviewer:r.GetString(3)),
                ("case",binding.CaseId),("line",line.Id)))
                .ToDictionary(x => x.Id,x => new {
                    x.Reference,x.Note,reviewerId=x.Reviewer },StringComparer.Ordinal);

            var history = await s.Query(
                """
                SELECT revision,operation,state,created_at,created_by
                FROM revenue_revision WHERE line_id=@line
                ORDER BY revision DESC
                """,
                r => new { revision=r.GetInt32(0),operation=r.GetString(1),
                    state=r.GetString(2),at=Time(r,3),actorId=r.GetString(4) },
                ("line",line.Id));

            var export = (await s.Query(
                """
                SELECT id,created_at,created_by FROM audit_export_receipt
                WHERE case_id=@case ORDER BY created_at DESC,id LIMIT 1
                """,
                r => new { id=r.GetString(0),at=Time(r,1),actorId=r.GetString(2),
                    includesLastChange=Time(r,1)>=history[0].at },
                ("case",binding.CaseId))).SingleOrDefault();

            var current = CurrentChecks(evidence,line);

            s.Audit("billing_workspace_read",line.Id,
                Hash(new { lineId,line.Revision }));

            return new {
                line=View(line),
                policyId=calculation.PolicySnapshot.Id,
                policyVersion=calculation.PolicySnapshot.Version,
                rateId=calculation.RateSnapshot.Id,
                rateVersion=calculation.RateSnapshot.Version,
                knownAsOf=calculation.KnownAsOf,
                timeZone=calculation.IanaTimeZone,
                currency="USD",
                registeredEvidence,
                nextStep=overview.NextStep,
                netPaidAmount=line.NetPaidAmount,
                reversedAmount=line.ReversedAmount,
                difference=line.ReconciliationDifference,
                correctionLineId=overview.CorrectionLineId,
                transfers=line.Transfers.Select(t => new {
                    t.AttemptId,destination=t.DestinationReference,
                    status=t.Status.ToString(),t.ReceiptReference,t.Reason,t.KnownAt }),
                payments=line.Payments.Select(p => new {
                    p.RemittanceId,p.Amount,p.EffectiveAt,p.KnownAt,p.EvidenceId }),
                reversals=line.Reversals.Select(x => new {
                    x.ReversalId,x.Amount,x.Reason,x.EffectiveAt,x.KnownAt,x.EvidenceId }),
                resolution=line.Resolution is { } resolved ? new {
                    resolved.Disposition,resolved.Reason,resolved.KnownAt,resolved.EvidenceId } : null,
                references,history,auditExport=export,
                trace=calculation.Trace,
                sourceEntries,
                calculationHolds=calculation.Holds,
                authority=await Authority(s,line),
                checks=ReleaseCheckKinds.Select(kind => current.TryGetValue(kind,out var check)
                    ? (object)new { kind,result=Text(check.Payload,"result"),
                        reference=references.GetValueOrDefault(check.Id)?.Reference,
                        note=references.GetValueOrDefault(check.Id)?.Note,
                        reviewerId=references.GetValueOrDefault(check.Id)?.reviewerId,at=check.CreatedAt }
                    : new { kind,result=(string?)null }),
                filing=await Filing(s,line),
                outcomes=await Outcomes(s,line),
                money=LineMoney(line,evidence),
                deposits=await Deposits(s,line)
            };
        },ct);

    public Task<BillingWorkspaceItem> ResolveBillingLineAsync(
        RepositoryIdentity identity,string lineId,
        CancellationToken ct = default) =>
        BillingTransaction(identity,async s =>
        {
            var binding = await ResolveBillingItemAsync(s,lineId);

            s.Audit("billing_binding_read",binding.LineId,
                Hash(new { lineId,binding.Revision }));

            return binding;
        },ct);

    public Task<object> ReadBillingQueueAsync(
        RepositoryIdentity identity,CancellationToken ct = default) =>
        BillingTransaction<object>(identity,async s =>
        {
            var lines = await ReadOverviewAsync(
                s,await ReadBillingItemsAsync(s,""));
            var candidates = await ReadCandidatesAsync(s);

            foreach (var line in lines)
                s.Audit("billing_queue_read",line.LineId,
                    Hash(new { line.LineId,line.Revision }));

            return new { lines,candidates,currency="USD",knownAt=s.Now };
        },ct);
}
