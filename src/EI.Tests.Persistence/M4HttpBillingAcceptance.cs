using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static Task<RevenueResult> CreateRevenueThroughApiAsync(
        NpgsqlConnection admin,
        string password,
        RevenueCommand command) =>
        WithM4ApiAsync(
            password,
            async (coordinator, biller, anonymous) =>
            {
                var path =
                    $"/billing/{command.CaseId}/days/" +
                    command.ServiceDate!.Value
                        .ToString("yyyy-MM-dd");

                var body = new BillingDayBody(
                    command.ServiceId,
                    command.LineId,
                    command.PolicyId!,
                    command.PolicyVersion,
                    command.RateId!,
                    command.RateVersion);

                var before = await Count(
                    admin,
                    "SELECT count(*) FROM revenue_line");

                var noCertificate = await ApiPostAsync(
                    anonymous,
                    path,
                    body,
                    command.IdempotencyKey,
                    "0");

                Check(
                    noCertificate.Status ==
                        HttpStatusCode.Unauthorized,
                    "Anonymous billing request was not denied.");

                var wrongRole = await ApiPostAsync(
                    coordinator,
                    path,
                    body,
                    command.IdempotencyKey,
                    "0");

                Check(
                    wrongRole.Status ==
                        HttpStatusCode.Forbidden,
                    "Coordinator billing request was not denied.");

                var missingKey = await ApiPostAsync(
                    biller, path, body, null, "0");

                Check(
                    missingKey.Status ==
                        HttpStatusCode.BadRequest,
                    "Missing billing idempotency key accepted.");

                var missingVersion = await ApiPostAsync(
                    biller,
                    path,
                    body,
                    command.IdempotencyKey,
                    null);

                Check(
                    (int)missingVersion.Status == 428,
                    "Missing billing expected version accepted.");

                var wrongScope = await ApiPostAsync(
                    biller,
                    "/billing/DEMO-001/days/2026-10-26",
                    body,
                    "M4-UNAUTHORIZED-SCOPE",
                    "0");

                Check(
                    wrongScope.Status ==
                        HttpStatusCode.Forbidden,
                    "Cross-case billing request accepted.");

                Check(
                    await Count(
                        admin,
                        "SELECT count(*) FROM revenue_line")
                        == before,
                    "Rejected requests changed financial state.");

                // Actual concurrent HTTP calls through Kestrel,
                // certificate authentication, MAF and repository.
                var responses = await Task.WhenAll(
                    Enumerable.Range(0, 3)
                        .Select(_ => ApiPostAsync(
                            biller,
                            path,
                            body,
                            command.IdempotencyKey,
                            "0")));

                Check(
                    responses.All(r =>
                        r.Status == HttpStatusCode.OK),
                    "Billing API failed: " +
                    string.Join(
                        " | ",
                        responses.Select(r =>
                            $"{(int)r.Status}:{r.Body}")));

                Check(
                    responses.Select(r => r.Body)
                        .Distinct(StringComparer.Ordinal)
                        .Count() == 1,
                    "Billing HTTP replay response changed.");

                var response =
                    JsonSerializer.Deserialize<RevenueResponse>(
                        responses[0].Body,
                        ApiJson)
                    ?? throw new InvalidOperationException(
                        "Billing response missing.");

                Check(
                    response.Outcome == "Applied" &&
                    response.Line.TraceCount == 5 &&
                    response.Line.CountedMinutes == 16m &&
                    response.Line.Units == 2 &&
                    response.Line.Amount == 38.18m,
                    "T04 API billing calculation is incorrect.");

                var conflict = await ApiPostAsync(
                    biller,
                    path,
                    body with
                    {
                        RateVersion = body.RateVersion + 1
                    },
                    command.IdempotencyKey,
                    "0");

                Check(
                    conflict.Status ==
                        HttpStatusCode.Conflict,
                    "Conflicting billing retransmission accepted.");

                Check(
                    await Count(
                        admin,
                        "SELECT count(*) FROM revenue_line")
                        == before + 1,
                    "Billing API duplicated the financial line.");

                Check(await Scalar(
                    admin,
                    """
                    SELECT count(*) = 1
                    FROM revenue_revision
                    WHERE line_id = @line
                    """,
                    ("line", command.LineId)) is true,
                    "Billing API duplicated revenue revisions.");

                Check(await Scalar(
                    admin,
                    """
                    SELECT count(*) = 0
                    FROM revenue_line r
                    JOIN service s
                      ON s.agency_id = r.agency_id
                     AND s.id = r.service_id
                    WHERE r.case_id = @case_id
                      AND r.service_date = @day
                      AND s.discipline = 'speech'
                    """,
                    ("case_id", command.CaseId),
                    ("day", command.ServiceDate.Value))
                    is true,
                    "Billing API generated a speech line.");

                Console.WriteLine("T04_HTTP_MAF_PASS");

                // Continue the previously accepted M3
                // transitions using the actual committed
                // result returned by the HTTP workflow.
                return new RevenueResult(
                    response.Line,
                    response.Outcome,
                    response.Reason);
            });
}