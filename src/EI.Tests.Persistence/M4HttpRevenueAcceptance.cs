using System.Globalization;
using System.Net;
using System.Text.Json;
using EI.Api;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static Task<RevenueResult> ExecuteRevenueThroughApiAsync(
        NpgsqlConnection admin,
        string password,
        RevenueCommand command) =>
        WithM4ApiAsync(
            password,
            async (coordinator, biller, anonymous) =>
            {
                var refresh = command.Operation == "refresh";

                var path = refresh
                    ? $"/billing/{command.CaseId}/days/" +
                        command.ServiceDate!.Value.ToString(
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture)
                    : $"/billing/lines/{command.LineId}/" +
                        command.Operation;

                object body = refresh
                    ? new BillingDayBody(
                        command.ServiceId,
                        command.LineId,
                        command.PolicyId!,
                        command.PolicyVersion,
                        command.RateId!,
                        command.RateVersion)
                    : new RevenueTransitionBody(
                        command.CaseId,
                        command.ServiceId,
                        command.EvidenceId,
                        command.ApprovalId,
                        command.NewLineId,
                        command.Reason);

                var version =
                    command.ExpectedRevision.ToString(
                        CultureInfo.InvariantCulture);

                var key = command.IdempotencyKey;

                var revisionsBefore = await Count(
                    admin,
                    "SELECT count(*) FROM revenue_revision");

                var paymentsBefore = await Count(
                    admin,
                    "SELECT count(*) FROM revenue_payment");

                var consumptionBefore = await Count(
                    admin,
                    "SELECT count(*) FROM revenue_unit_consumption");

                var anonymousResult = await ApiPostAsync(
                    anonymous, path, body, key, version);

                Check(
                    anonymousResult.Status ==
                        HttpStatusCode.Unauthorized,
                    $"{command.Operation}: anonymous write accepted.");

                var roleResult = await ApiPostAsync(
                    coordinator, path, body, key, version);

                Check(
                    roleResult.Status ==
                        HttpStatusCode.Forbidden,
                    $"{command.Operation}: unauthorized role accepted.");

                var missingKey = await ApiPostAsync(
                    biller, path, body, null, version);

                Check(
                    missingKey.Status ==
                        HttpStatusCode.BadRequest,
                    $"{command.Operation}: missing key accepted.");

                var missingVersion = await ApiPostAsync(
                    biller, path, body, key, null);

                Check(
                    (int)missingVersion.Status == 428,
                    $"{command.Operation}: missing version accepted.");

                var staleVersion = await ApiPostAsync(
                    biller,
                    path,
                    body,
                    key + "-STALE",
                    (command.ExpectedRevision + 1)
                        .ToString(CultureInfo.InvariantCulture));

                Check(
                    staleVersion.Status ==
                        HttpStatusCode.Conflict,
                    $"{command.Operation}: stale version accepted.");

                if (refresh)
                {
                    var refreshBody = (BillingDayBody)body;

                    var wrongDay = await ApiPostAsync(
                        biller,
                        $"/billing/{command.CaseId}/days/" +
                            command.ServiceDate!.Value.AddDays(1)
                                .ToString(
                                    "yyyy-MM-dd",
                                    CultureInfo.InvariantCulture),
                        body,
                        key + "-WRONG-DAY",
                        version);

                    Check(
                        wrongDay.Status ==
                            HttpStatusCode.Conflict,
                        "Refresh accepted a different local day.");

                    var wrongPolicy = await ApiPostAsync(
                        biller,
                        path,
                        refreshBody with
                        {
                            PolicyVersion =
                                refreshBody.PolicyVersion + 1
                        },
                        key + "-WRONG-POLICY",
                        version);

                    Check(
                        wrongPolicy.Status ==
                            HttpStatusCode.Conflict,
                        "Refresh accepted a different policy version.");

                    var wrongRate = await ApiPostAsync(
                        biller,
                        path,
                        refreshBody with
                        {
                            RateVersion =
                                refreshBody.RateVersion + 1
                        },
                        key + "-WRONG-RATE",
                        version);

                    Check(
                        wrongRate.Status ==
                            HttpStatusCode.Conflict,
                        "Refresh accepted a different rate version.");
                }
                else
                {
                    var transitionBody =
                        (RevenueTransitionBody)body;

                    var wrongCase = await ApiPostAsync(
                        biller,
                        path,
                        transitionBody with
                        {
                            CaseId = "DEMO-001"
                        },
                        key + "-WRONG-CASE",
                        version);

                    Check(
                        wrongCase.Status ==
                            HttpStatusCode.Forbidden,
                        $"{command.Operation}: cross-case write accepted.");
                }

                Check(
                    await Count(
                        admin,
                        "SELECT count(*) FROM revenue_revision")
                        == revisionsBefore &&
                    await Count(
                        admin,
                        "SELECT count(*) FROM revenue_payment")
                        == paymentsBefore &&
                    await Count(
                        admin,
                        "SELECT count(*) FROM revenue_unit_consumption")
                        == consumptionBefore,
                    $"{command.Operation}: rejected requests " +
                    "changed financial state.");

                // Exercise concurrent retransmission at the
                // actual transport, MAF and persistence boundaries.
                var responses = await Task.WhenAll(
                    Enumerable.Range(0, 3)
                        .Select(_ => ApiPostAsync(
                            biller,
                            path,
                            body,
                            key,
                            version)));

                Check(
                    responses.All(r =>
                        r.Status == HttpStatusCode.OK),
                    $"{command.Operation}: HTTP operation failed: " +
                    string.Join(
                        " | ",
                        responses.Select(r =>
                            $"{(int)r.Status}:{r.Body}")));

                Check(
                    responses.Select(r => r.Body)
                        .Distinct(StringComparer.Ordinal)
                        .Count() == 1,
                    $"{command.Operation}: HTTP replay body changed.");

                var response =
                    JsonSerializer.Deserialize<RevenueResponse>(
                        responses[0].Body,
                        ApiJson)
                    ?? throw new InvalidOperationException(
                        "Revenue HTTP response missing.");

                Check(
                    response.Outcome == "Applied",
                    $"{command.Operation}: expected applied outcome.");

                // Change the request while retaining its key.
                // The committed response must not be disclosed
                // as if it belonged to this conflicting command.
                object conflictingBody = refresh
                    ? ((BillingDayBody)body) with
                    {
                        RateVersion = command.RateVersion + 1
                    }
                    : ((RevenueTransitionBody)body) with
                    {
                        Reason = "Conflicting retransmission"
                    };

                var conflict = await ApiPostAsync(
                    biller,
                    path,
                    conflictingBody,
                    key,
                    version);

                Check(
                    conflict.Status ==
                        HttpStatusCode.Conflict,
                    $"{command.Operation}: conflicting replay accepted.");

                Check(
                    await Count(
                        admin,
                        "SELECT count(*) FROM revenue_revision")
                        == revisionsBefore + 1,
                    $"{command.Operation}: expected one new revision.");

                Check(
                    await Count(
                        admin,
                        "SELECT count(*) FROM revenue_payment")
                        == paymentsBefore,
                    $"{command.Operation}: unexpected payment posting.");

                var expectedConsumption =
                    consumptionBefore +
                    (command.Operation == "submit" ? 1 : 0);

                Check(
                    await Count(
                        admin,
                        "SELECT count(*) FROM revenue_unit_consumption")
                        == expectedConsumption,
                    $"{command.Operation}: incorrect unit consumption.");

                Check(
                    await True(
                        admin,
                        "SELECT eisc_verify_audit_chain()"),
                    $"{command.Operation}: audit chain invalid.");

                Console.WriteLine(
                    "M4_REVENUE_HTTP_" +
                    command.Operation.ToUpperInvariant() +
                    "_PASS");

                return new RevenueResult(
                    response.Line,
                    response.Outcome,
                    response.Reason);
            });
}