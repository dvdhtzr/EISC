using System.Text;
using EI.Blobs;
using Npgsql;

namespace EI.Ingest;

internal static class Program
{
    private static string Ask(string prompt)
    {
        Console.Write(prompt);
        return Console.ReadLine()?.Trim()
            ?? throw new InvalidOperationException(
                "Input cancelled.");
    }

    private static string Secret(string prompt)
    {
        Console.Write(prompt);
        var value=new StringBuilder();

        while (true)
        {
            var key=Console.ReadKey(intercept:true);

            if (key.Key==ConsoleKey.Enter)
            {
                Console.WriteLine();
                return value.ToString();
            }

            if (key.Key==ConsoleKey.Backspace)
            {
                if (value.Length>0)
                    value.Length--;

                continue;
            }

            if (key.Key==ConsoleKey.Escape)
                throw new OperationCanceledException();

            if (!char.IsControl(key.KeyChar))
                value.Append(key.KeyChar);
        }
    }

    private static void Help()
    {
        Console.WriteLine("""
            EISC offline packet document operator

            Commands:
              receive  - register a new document or correction
              inspect  - retrieve the exact verified object
              review   - record an explicit independent decision
              staffing-review - independently inspect and review staffing evidence
              papone-signing-review - independently inspect external signing evidence
              referral-identity-review - independently inspect referral identity evidence
              decision-authority-review - independently inspect authority evidence
              intake-milestone-review - independently inspect an exact intake report
              intake-reconciliation - independently review corrected closed-milestone evidence
              stage-evidence-review - independently register first-visit, health, opt-out, CPSE notification or EI closure evidence
              referral-exception-review - independently review exact referral exception evidence
              coverage-candidates - inspect exact case planning facts
              coverage-inspect - inspect an exact historical proposal
              coverage-propose - record a proposal only (no assignment changes)
              coverage-activate - activate bounded temporary task coverage
              coverage-reassign - explicitly activate an exact permanent assignment handover
              applicability - review a conditional packet requirement
              evaluation-team - record team members and discipline coverage from a verified plan
              evaluation-access - record specialist, language, interpreter and feasibility evidence
              family-choice - record an explicit voluntary family-directed assessment choice
              evaluation-domain-review - record one immutable MDE domain review
              evaluation-source-review - record one immutable source-specific finding
              evaluation-team-conclusion - record one immutable human team conclusion
              evaluation-packet-receipt - record an explicit manual transfer or return receipt
              corpus-verify-and-install - verify and install an offline signed corpus bundle

            Credentials are requested interactively.
            Never supply credentials as command arguments.

            Use only the authorized isolated environment.
            Do not use database owners or blob-store administrator credentials.
            Review copies require protected local storage.

            This tool does not submit a packet, close a task,
            transmit a document externally or process AI jobs.
            """);
    }

    private static async Task<int> CorpusInstallAsync()
    {
        var manifestPath = Ask("Manifest path: ");
        var signaturePath = Ask("Signature path: ");
        var publicKeyPath = Ask("ECDSA public key path: ");
        var filesRoot = Ask("Corpus files root: ");
        var blobRoot = Ask("Native blob root: ");

        var manifest = await File.ReadAllBytesAsync(manifestPath);
        var signature = await File.ReadAllBytesAsync(signaturePath);
        var publicKey = await File.ReadAllBytesAsync(publicKeyPath);
        using var document = System.Text.Json.JsonDocument.Parse(manifest);
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        foreach (var entry in document.RootElement.GetProperty("files").EnumerateArray())
        {
            var relative = entry.GetProperty("path").GetString()
                ?? throw new InvalidDataException("Corpus manifest path is missing.");
            var full = Path.GetFullPath(Path.Combine(filesRoot, relative));
            var root = Path.GetFullPath(filesRoot) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Corpus file escapes the bundle root.");
            files.Add(relative, await File.ReadAllBytesAsync(full));
        }

        var result = await new OfflineCorpusInstaller(new WindowsFileBlobStore(blobRoot))
            .InstallAsync(manifest, signature, publicKey, files);
        Console.WriteLine($"M6_CORPUS_INSTALL_PASS bundle={result.BundleId} version={result.Version} files={result.Files.Length}");
        return 0;
    }

    private static async Task<int> StaffingReviewAsync()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return 2;

        try
        {
            if (Ask("Protected environment confirmed? Type YES: ")!="YES")
                return 2;

            var host=Ask("Local database host: ");

            if (host is not ("db" or "localhost" or "127.0.0.1"))
                throw new ArgumentException("Local database required.");

            var settings=new NpgsqlConnectionStringBuilder
            {
                Host=host,
                Port=int.Parse(Ask("Database port: ")),
                Database=Ask("Database name: "),
                Username=Ask("Dedicated independent reviewer login: "),
                Password=Secret("Database password: "),
                Pooling=false,
                IncludeErrorDetail=false
            };

            using var store=new LocalBlobStore(
                new Uri(Ask("Local native blob endpoint URL: "),UriKind.Absolute),
                Secret("Restricted object-store access key: "),
                Secret("Restricted object-store secret key: "));

            var client=new PacketDocumentClient(
                settings.ConnectionString,store);

            var caseId=Ask("Case ID: ");
            var serviceId=Ask("Service ID: ");
            var target=Ask("Exact reported source event ID: ");

            Console.WriteLine("""
                Review classifications:
                  parent_signature
                  written_consent
                  projected_initiation
                  later_projection
                  device_applicability
                  exception_disposition
                  delivery
                """);

            var kind=Ask("Classification: ");

            if (kind=="exception_disposition")
                Console.WriteLine(
                    "Review the exact exception decision document. " +
                    "VERIFY confirms supporting document evidence only. " +
                    "REJECT records that the exception is not established. " +
                    "Neither operation changes an ordinary deadline or grants an extension.");

            var id=Ask("Review request ID (blank for a new request): ");

            if (id.Length==0)
                id=Guid.NewGuid().ToString("N");

            var version=int.Parse(
                Ask("Expected previous review version (0 if none): "));

            Console.WriteLine("Retain request ID: "+id);

            var original=Ask("Protected original source file: ");
            var copy=Ask("New file in protected review directory: ");

            var result=await client.ReviewStaffingReportAsync(
                caseId,serviceId,target,kind,id,version,
                original,copy,(report,hash)=>
                {
                    Console.WriteLine("Exact immutable report:");
                    Console.WriteLine(report);
                    Console.WriteLine("Review copy: "+copy);
                    Console.WriteLine("Source SHA256: "+hash);

                    Console.WriteLine(
                        "Inspect the protected copy with an approved offline viewer.");

                    Console.WriteLine(
                        "Compare the actual document, identity, dates and facts " +
                        "against this exact report. Do not infer missing evidence.");

                    var decision=Ask(
                        "Type VERIFY or REJECT after independent inspection: ")
                        switch
                        {
                            "VERIFY"=>"verified",
                            "REJECT"=>"rejected",
                            _=>throw new OperationCanceledException()
                        };

                    return (decision,Ask("Review finding (12-500 characters): "));
                });

            Console.WriteLine("Independent review recorded: "+result);
            Console.WriteLine(
                "No authorization, deadline, task or financial record changed.");

            return 0;
        }
        catch (PostgresException error)
        {
            await Console.Error.WriteLineAsync(
                "Staffing review not confirmed. SQLSTATE: "+error.SqlState);
            return 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync(
                "Staffing review not confirmed: "+error.GetType().Name);
            return 1;
        }
    }

    private static async Task<int> PaponeSigningReviewAsync()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return 2;

        try
        {
            if (Ask("Protected environment confirmed? Type YES: ")!="YES")
                return 2;

            var host=Ask("Local database host: ");

            if (host is not ("db" or "localhost" or "127.0.0.1"))
                throw new ArgumentException("Local database required.");

            var settings=new NpgsqlConnectionStringBuilder
            {
                Host=host,
                Port=int.Parse(Ask("Database port: ")),
                Database=Ask("Database name: "),
                Username=Ask("Dedicated independent reviewer login: "),
                Password=Secret("Database password: "),
                Pooling=false,
                IncludeErrorDetail=false
            };

            using var store=new LocalBlobStore(
                new Uri(Ask("Local native blob endpoint URL: "),UriKind.Absolute),
                Secret("Restricted object-store access key: "),
                Secret("Restricted object-store secret key: "));

            var client=new PacketDocumentClient(
                settings.ConnectionString,store);

            var caseId=Ask("Case ID: ");
            var target=Ask("Exact current PAPONE event ID: ");
            var id=Ask("Review request ID (blank for new): ");
            if (id.Length==0) id=Guid.NewGuid().ToString("N");
            var version=int.Parse(Ask("Expected prior review version: "),System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine("Retain request ID: "+id);
            var original=Ask("Protected external signing receipt: ");
            var copy=Ask("New protected inspection copy: ");
            var result=await client.ReviewPaponeSigningAsync(caseId,target,id,version,original,copy,(note,hash)=>
            {
                Console.WriteLine(note);
                Console.WriteLine("Receipt source SHA256: "+hash);
                Console.WriteLine("Inspect the protected copy in an approved offline viewer. Verify exact note digest, author, signing time and approved signing system from actual evidence.");
                var decision=Ask("Type VERIFY or REJECT: ");
                if (decision=="REJECT") return new PaponeSigningDecision("rejected",Ask("Finding: "));
                if (decision!="VERIFY") throw new OperationCanceledException();
                var receiptHash=Ask("Exact note digest established by receipt: ");
                var signer=Ask("Actual signer account ID: ");
                var time=Ask("Actual signing timestamp (ISO 8601 with explicit offset): ");
                if (!System.Text.RegularExpressions.Regex.IsMatch(time,@"(?:Z|[+-][0-9]{2}:[0-9]{2})$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)))
                    throw new ArgumentException("Explicit source timestamp offset required.");
                var signed=DateTimeOffset.Parse(time,System.Globalization.CultureInfo.InvariantCulture);
                return new PaponeSigningDecision("verified",Ask("Finding: "),receiptHash,signer,signed,
                    Ask("Approved system: "),Ask("External receipt reference: "),
                    Ask("Approved policy ID: "),int.Parse(Ask("Policy version: "),System.Globalization.CultureInfo.InvariantCulture));
            });
            Console.WriteLine("Independent signing evidence review recorded: "+result);
            Console.WriteLine("No signature created, task closed, bill approved or external submission made.");
            return 0;
        }
        catch (PostgresException error)
        {
            await Console.Error.WriteLineAsync("Signing evidence review not confirmed. SQLSTATE: "+error.SqlState);
            return 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync("Signing evidence review not confirmed: "+error.GetType().Name);
            return 1;
        }
    }

    private static async Task<int> DecisionAuthorityReviewAsync()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return 2;

        try
        {
            if (Ask("Protected environment confirmed? Type YES: ")!="YES")
                return 2;

            var host=Ask("Local database host: ");

            if (host is not ("db" or "localhost" or "127.0.0.1"))
                throw new ArgumentException("Local database required.");

            var settings=new NpgsqlConnectionStringBuilder
            {
                Host=host,
                Port=int.Parse(Ask("Database port: ")),
                Database=Ask("Database name: "),
                Username=Ask("Dedicated independent reviewer login: "),
                Password=Secret("Database password: "),
                Pooling=false,
                IncludeErrorDetail=false
            };

            using var store=new LocalBlobStore(
                new Uri(Ask("Local native blob endpoint URL: "),UriKind.Absolute),
                Secret("Restricted object-store access key: "),
                Secret("Restricted object-store secret key: "));

            var client=new PacketDocumentClient(
                settings.ConnectionString,store);

            var caseId=Ask("Case ID: ");
            var person=Ask("Exact decision-maker person ID: ");
            var service=Ask("Exact service ID: ");
            var purpose=Ask("Exact consent purpose: ");
            var id=Ask("Request ID (blank for new): ");
            if (id.Length==0) id=Guid.NewGuid().ToString("N");
            var version=int.Parse(Ask("Expected previous review version: "),System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine("Retain request ID: "+id);
            var original=Ask("Protected original authority evidence: ");
            var copy=Ask("New protected inspection copy: ");
            var result=await client.ReviewDecisionAuthorityAsync(caseId,person,service,purpose,id,version,original,copy,(target,hash)=>
            {
                Console.WriteLine(target);
                Console.WriteLine("Source SHA256: "+hash);
                Console.WriteLine("Inspect the protected copy using an approved offline viewer. A caregiver relationship alone does not establish consent authority. Confirm exact scope, effective dates and actual authority evidence.");
                var decision=Ask("Type AUTHORIZE, HOLD or REVOKE: ") switch
                {
                    "AUTHORIZE"=>"authorized", "HOLD"=>"hold", "REVOKE"=>"revoked",
                    _=>throw new OperationCanceledException()
                };
                var relationship=Ask("Relationship (parent, guardian, foster_caregiver, other_caregiver, authorized_representative, unknown): ");
                static DateTimeOffset ParseSourceTime(string time)
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(time,@"(?:Z|[+-][0-9]{2}:[0-9]{2})$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)))
                        throw new ArgumentException("Explicit source timestamp offset required.");
                    return DateTimeOffset.Parse(time,System.Globalization.CultureInfo.InvariantCulture);
                }
                var from=ParseSourceTime(Ask("Effective from (ISO 8601 with offset): "));
                var to=Ask("Effective until (ISO 8601 with offset, blank if no end recorded): ");
                return new DecisionAuthorityDecision(relationship,decision,from,to.Length==0 ? null : ParseSourceTime(to),Ask("Independent finding: "));
            });
            Console.WriteLine("Independent authority review recorded: "+result);
            Console.WriteLine("No consent, signature, assignment or external transfer created.");
            return 0;
        }
        catch (PostgresException error)
        {
            await Console.Error.WriteLineAsync("Authority review not confirmed. SQLSTATE: "+error.SqlState);
            return 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync("Authority review not confirmed: "+error.GetType().Name);
            return 1;
        }
    }

    private static async Task<int> IntakeMilestoneReviewAsync(bool reconciliation=false)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return 2;

        try
        {
            if (Ask("Protected environment confirmed? Type YES: ")!="YES")
                return 2;

            var host=Ask("Local database host: ");

            if (host is not ("db" or "localhost" or "127.0.0.1"))
                throw new ArgumentException("Local database required.");

            var settings=new NpgsqlConnectionStringBuilder
            {
                Host=host,
                Port=int.Parse(Ask("Database port: ")),
                Database=Ask("Database name: "),
                Username=Ask("Dedicated independent reviewer login: "),
                Password=Secret("Database password: "),
                Pooling=false,
                IncludeErrorDetail=false
            };

            using var store=new LocalBlobStore(
                new Uri(Ask("Local native blob endpoint URL: "),UriKind.Absolute),
                Secret("Restricted object-store access key: "),
                Secret("Restricted object-store secret key: "));

            var client=new PacketDocumentClient(
                settings.ConnectionString,store);

            var caseId=Ask("Case ID: ");
            var taskId=Ask("Exact intake task ID: ");
            var eventId=Ask(reconciliation ? "Exact current corrected event ID: " : "Exact reported milestone event ID: ");
            var id=Ask("Request ID (blank for new): ");
            if (id.Length==0) id=Guid.NewGuid().ToString("N");
            var version=int.Parse(Ask("Expected previous review version: "),System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine("Retain request ID: "+id);
            var original=Ask("Protected original intake evidence: ");
            var copy=Ask("New protected inspection copy: ");
            var result=await client.ReviewIntakeMilestoneAsync(caseId,taskId,eventId,id,version,original,copy,(target,hash)=>
            {
                Console.WriteLine(target);
                Console.WriteLine("Source SHA256: "+hash);
                Console.WriteLine(reconciliation ? "Inspect the corrected report and original closure context. Confirm or reject whether the corrected evidence still supports the historical milestone. This never reopens or re-closes the task." : "Inspect the protected copy using an approved offline viewer. Confirm identity, actual milestone, and original occurrence time against the exact report.");
                var decision=Ask("Type VERIFY or REJECT: ") switch
                {
                    "VERIFY"=>"verified", "REJECT"=>"rejected",
                    _=>throw new OperationCanceledException()
                };
                return (decision,Ask("Independent finding: "));
            },reconciliation:reconciliation);
            Console.WriteLine("Independent intake review recorded: "+result);
            Console.WriteLine("No task closure, deadline change, consent, signature or external transfer created.");
            return 0;
        }
        catch (PostgresException error)
        {
            await Console.Error.WriteLineAsync("Intake review not confirmed. SQLSTATE: "+error.SqlState);
            return 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync("Intake review not confirmed: "+error.GetType().Name);
            return 1;
        }
    }

    private static async Task<int> StageEvidenceReviewAsync()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return 2;

        try
        {
            if (Ask("Protected environment confirmed? Type YES: ")!="YES")
                return 2;

            var host=Ask("Local database host: ");

            if (host is not ("db" or "localhost" or "127.0.0.1"))
                throw new ArgumentException("Local database required.");

            var settings=new NpgsqlConnectionStringBuilder
            {
                Host=host,
                Port=int.Parse(Ask("Database port: ")),
                Database=Ask("Database name: "),
                Username=Ask("Dedicated independent reviewer login: "),
                Password=Secret("Database password: "),
                Pooling=false,
                IncludeErrorDetail=false
            };

            using var store=new LocalBlobStore(
                new Uri(Ask("Local native blob endpoint URL: "),UriKind.Absolute),
                Secret("Restricted object-store access key: "),
                Secret("Restricted object-store secret key: "));

            var client=new PacketDocumentClient(
                settings.ConnectionString,store);

            var caseId=Ask("Case ID: ");

            Console.WriteLine("""
                Evidence classifications:
                  verified_first_visit        - a completed first therapy visit
                  signed_health_evidence      - signed health evidence was received
                  written_opt_out             - the family's written CPSE notification opt-out
                  verified_cpse_notification  - CPSE was actually notified
                  verified_ei_closure         - EI closure was explicitly approved
                """);

            var kind=Ask("Classification: ");
            var firstVisit=kind=="verified_first_visit";
            var serviceId=firstVisit ? Ask("Exact service ID: ") : null;
            var id=Ask("Request ID (blank for new): ");
            if (id.Length==0) id=Guid.NewGuid().ToString("N");
            var version=int.Parse(Ask("Expected previous review version (0 if none): "),System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine("Retain request ID: "+id);
            var original=Ask("Protected original evidence: ");
            var copy=Ask("New protected inspection copy: ");
            var notes=new List<string>();
            await client.ReviewStageEvidenceAsync(caseId,kind,serviceId,id,version,original,copy,(target,hash)=>
            {
                Console.WriteLine(target);
                Console.WriteLine("Source SHA256: "+hash);
                Console.WriteLine("Inspect the protected copy using an approved offline viewer. Confirm the child, the exact classification and the actual occurrence time from the document. Do not infer missing evidence. If a registration is already shown, VERIFY replaces it.");
                static DateTimeOffset ParseSourceTime(string time)
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(time,@"(?:Z|[+-][0-9]{2}:[0-9]{2})$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)))
                        throw new ArgumentException("Explicit source timestamp offset required.");
                    return DateTimeOffset.Parse(time,System.Globalization.CultureInfo.InvariantCulture);
                }
                var decision=Ask("Type VERIFY or REJECT: ");
                if (decision=="REJECT") return new StageEvidenceDecision("rejected",Ask("Independent finding: "));
                if (decision!="VERIFY") throw new OperationCanceledException();
                notes.Add("Evidence ID for the coordinator: "+PacketDocumentClient.StageEvidenceId(id));
                return new StageEvidenceDecision("verified",Ask("Independent finding (shown in the case history): "),
                    ParseSourceTime(Ask(firstVisit ? "Actual visit start (ISO 8601 with offset): " : "Actual occurrence time (ISO 8601 with offset): ")),
                    firstVisit ? ParseSourceTime(Ask("Actual visit end (ISO 8601 with offset): ")) : null);
            });
            Console.WriteLine("Independent evidence review recorded: "+id);
            foreach (var note in notes) Console.WriteLine(note);
            Console.WriteLine("No task or case closed. The assigned coordinator completes that separately.");
            return 0;
        }
        catch (PostgresException error)
        {
            await Console.Error.WriteLineAsync("Evidence review not confirmed. SQLSTATE: "+error.SqlState);
            return 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync("Evidence review not confirmed: "+error.GetType().Name);
            return 1;
        }
    }

    private static async Task<int> ReferralExceptionReviewAsync()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return 2;

        try
        {
            if (Ask("Protected environment confirmed? Type YES: ")!="YES")
                return 2;

            var host=Ask("Local database host: ");

            if (host is not ("db" or "localhost" or "127.0.0.1"))
                throw new ArgumentException("Local database required.");

            var settings=new NpgsqlConnectionStringBuilder
            {
                Host=host,
                Port=int.Parse(Ask("Database port: ")),
                Database=Ask("Database name: "),
                Username=Ask("Dedicated independent reviewer login: "),
                Password=Secret("Database password: "),
                Pooling=false,
                IncludeErrorDetail=false
            };

            using var store=new LocalBlobStore(
                new Uri(Ask("Local native blob endpoint URL: "),UriKind.Absolute),
                Secret("Restricted object-store access key: "),
                Secret("Restricted object-store secret key: "));

            var client=new PacketDocumentClient(
                settings.ConnectionString,store);

            var caseId=Ask("Case ID: ");
            var reportId=Ask("Exact current exception report revision ID: ");
            var id=Ask("Request ID (blank for new): ");
            if (id.Length==0) id=Guid.NewGuid().ToString("N");
            var version=int.Parse(Ask("Expected previous review version: "),System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine("Retain request ID: "+id);
            var original=Ask("Protected original exception evidence: ");
            var copy=Ask("New protected inspection copy: ");
            var result=await client.ReviewReferralExceptionAsync(caseId,reportId,id,version,original,copy,(target,hash)=>
            {
                Console.WriteLine(target);
                Console.WriteLine("Source SHA256: "+hash);
                Console.WriteLine("Inspect the protected original against the exact report and source events. Confirm or reject the reported barrier, unsuccessful efforts and any clearance. This review is not an extension or approval of an interim plan.");
                var decision=Ask("Type VERIFY or REJECT: ") switch
                {
                    "VERIFY"=>"verified", "REJECT"=>"rejected",
                    _=>throw new OperationCanceledException()
                };
                return (decision,Ask("Independent finding: "));
            });
            Console.WriteLine("Independent exception review recorded: "+result);
            Console.WriteLine("No task closure, deadline change, consent, signature or external transfer created.");
            return 0;
        }
        catch (PostgresException error)
        {
            await Console.Error.WriteLineAsync("Exception review not confirmed. SQLSTATE: "+error.SqlState);
            return 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync("Exception review not confirmed: "+error.GetType().Name);
            return 1;
        }
    }

    private static async Task<int> ReferralIdentityReviewAsync()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return 2;

        try
        {
            if (Ask("Protected environment confirmed? Type YES: ")!="YES")
                return 2;

            var host=Ask("Local database host: ");

            if (host is not ("db" or "localhost" or "127.0.0.1"))
                throw new ArgumentException("Local database required.");

            var settings=new NpgsqlConnectionStringBuilder
            {
                Host=host,
                Port=int.Parse(Ask("Database port: ")),
                Database=Ask("Database name: "),
                Username=Ask("Dedicated independent reviewer login: "),
                Password=Secret("Database password: "),
                Pooling=false,
                IncludeErrorDetail=false
            };

            using var store=new LocalBlobStore(
                new Uri(Ask("Local native blob endpoint URL: "),UriKind.Absolute),
                Secret("Restricted object-store access key: "),
                Secret("Restricted object-store secret key: "));

            var client=new PacketDocumentClient(
                settings.ConnectionString,store);

            var evidence=Ask("Exact referral evidence ID: ");
            var id=Ask("Request ID (blank for new): ");
            if (id.Length==0) id=Guid.NewGuid().ToString("N");
            var version=int.Parse(Ask("Expected previous review version: "),System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine("Retain request ID: "+id);
            var original=Ask("Protected original identity evidence: ");
            var copy=Ask("New protected inspection copy: ");
            var result=await client.ReviewReferralIdentityAsync(evidence,id,version,original,copy,(target,hash)=>
            {
                Console.WriteLine(target);
                Console.WriteLine("Source SHA256: "+hash);
                Console.WriteLine("Inspect the protected copy offline. Verify the exact child and official number; hold incomplete or conflicting evidence. No automatic merge.");
                var decision=Ask("Type VERIFY or HOLD: ") switch
                {
                    "VERIFY"=>"verified", "HOLD"=>"hold", _=>throw new OperationCanceledException()
                };
                string? number=decision=="verified" ? Ask("Official EI number: ") : null;
                var peers=new Dictionary<string,string>(StringComparer.Ordinal);
                if (decision=="verified")
                {
                    while (true)
                    {
                        var peer=Ask("Independently distinguished peer person ID (blank to finish): ");
                        if (peer.Length==0) break;
                        peers.Add(peer,Ask("Peer official EI number: "));
                    }
                }
                return new ReferralIdentityDecision(decision,number,peers,Ask("Independent finding: "));
            });
            Console.WriteLine("Independent identity review recorded: "+result);
            Console.WriteLine("No case, assignment, consent or external submission created.");
            return 0;
        }
        catch (PostgresException error)
        {
            await Console.Error.WriteLineAsync("Identity review not confirmed. SQLSTATE: "+error.SqlState);
            return 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync("Identity review not confirmed: "+error.GetType().Name);
            return 1;
        }
    }

    private static async Task<int> CoverageOperatorAsync(string verb)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected) return 2;
        try
        {
            if (Ask("Protected environment confirmed? Type YES: ")!="YES") return 2;
            return await CoordinatorCoverageOperator.RunAsync(verb,Console.In,Console.Out,()=>
            {
                var host=Ask("Local database host: ");
                if (host is not ("db" or "localhost" or "127.0.0.1"))
                    throw new ArgumentException("Local database required.");
                return new NpgsqlConnectionStringBuilder
                {
                    Host=host,Port=int.Parse(Ask("Database port: "),System.Globalization.CultureInfo.InvariantCulture),
                    Database=Ask("Database name: "),Username=Ask("Dedicated coverage operator login: "),
                    Password=Secret("Database password: "),Pooling=false,IncludeErrorDetail=false
                }.ConnectionString;
            });
        }
        catch(PostgresException error)
        {
            await Console.Error.WriteLineAsync("Coverage operation not confirmed. SQLSTATE: "+error.SqlState);
            return 1;
        }
        catch(Exception error)
        {
            await Console.Error.WriteLineAsync("Coverage operation not confirmed: "+error.GetType().Name);
            return 1;
        }
    }

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "corpus-verify-and-install")
            return await CorpusInstallAsync();
        if (args.Length==1 && args[0] is ("coverage-candidates" or "coverage-inspect" or "coverage-propose" or "coverage-activate" or "coverage-reassign"))
            return await CoverageOperatorAsync(args[0]);
        if (args.Length==1 && args[0]=="referral-identity-review")
            return await ReferralIdentityReviewAsync();
        if (args.Length==1 && args[0]=="referral-exception-review")
            return await ReferralExceptionReviewAsync();
        if (args.Length==1 && args[0]=="intake-reconciliation")
            return await IntakeMilestoneReviewAsync(reconciliation:true);
        if (args.Length==1 && args[0]=="intake-milestone-review")
            return await IntakeMilestoneReviewAsync();
        if (args.Length==1 && args[0]=="stage-evidence-review")
            return await StageEvidenceReviewAsync();
        if (args.Length==1 && args[0]=="decision-authority-review")
            return await DecisionAuthorityReviewAsync();
        if (args.Length==1 && args[0]=="papone-signing-review")
            return await PaponeSigningReviewAsync();
        if (args.Length==1 && args[0]=="staffing-review")
            return await StaffingReviewAsync();

        if (args.Length==0 ||
            (args.Length==1 && args[0]=="--help"))
        {
            Help();
            return 0;
        }

        if (args.Length!=1 ||
            args[0] is not ("receive" or "inspect" or "review" or "applicability" or "evaluation-team" or "evaluation-access" or "family-choice" or "evaluation-domain-review" or "evaluation-source-review" or "evaluation-team-conclusion" or "evaluation-packet-receipt") ||
            Console.IsInputRedirected ||
            Console.IsOutputRedirected)
        {
            await Console.Error.WriteLineAsync(
                "An interactive offline operator session is required.");

            return 2;
        }

        try
        {
            Console.WriteLine(
                "Use the authorized isolated operator environment only.");

            if (Ask("Protected environment confirmed? Type YES: ")
                !="YES")
                return 2;

            var host=Ask("Local database host: ");

            if (host is not (
                "db" or "localhost" or "127.0.0.1"))
                throw new ArgumentException(
                    "Local database host required.");

            var settings=new NpgsqlConnectionStringBuilder
            {
                Host=host,
                Port=int.Parse(Ask("Database port: ")),
                Database=Ask("Database name: "),
                Username=Ask("Dedicated packet login: "),
                Password=Secret("Database password: "),
                Pooling=false,
                IncludeErrorDetail=false
            };

            var endpoint=new Uri(
                Ask("Local native blob endpoint URL: "),
                UriKind.Absolute);

            using var store=new LocalBlobStore(
                endpoint,
                Secret("Restricted object-store access key: "),
                Secret("Restricted object-store secret key: "));

            var client=new PacketDocumentClient(
                settings.ConnectionString,store);

            var caseId=Ask("Case ID: ");

            if (args[0]=="family-choice")
            {
                var document=Ask("Independently reviewed family assessment document ID: ");
                var copy=Ask("Previously inspected protected family assessment copy: ");
                var choice=Ask("Explicit family choice (accepted/declined): ").ToLowerInvariant();
                var finding=Ask("Independent evidence finding: ");
                if (Ask("Confirm exact source and voluntary choice? Type RECORD: ")!="RECORD")
                    throw new OperationCanceledException();
                var result=await client.RecordFamilyAssessmentChoiceAsync(caseId,document,copy,choice,finding);
                Console.WriteLine("Recorded family-directed assessment choice: "+result);
                Console.WriteLine("No eligibility, pathway transition, signature or submission authorized.");
                return 0;
            }

            if (args[0]=="evaluation-domain-review")
            {
                var report=Ask("Independently reviewed current MDE report document ID: ");
                var copy=Ask("Previously inspected protected MDE report copy: ");
                var domain=Ask("Domain (physical/cognitive/communication/social-emotional/adaptive): ").ToLowerInvariant();
                var disposition=Ask("Disposition (verified/insufficient/conflicting/not_assessed): ").ToLowerInvariant();
                var finding=Ask("Independent domain evidence finding: ");
                if (Ask("Confirm exact current report and domain disposition? Type RECORD: ")!="RECORD")
                    throw new OperationCanceledException();
                var result=await client.RecordEvaluationDomainEvidenceAsync(caseId,report,copy,domain,disposition,finding);
                Console.WriteLine("Recorded evaluation domain review: "+result);
                Console.WriteLine("No clinical conclusion, eligibility inference, signature or submission authorized.");
                return 0;
            }

            if (args[0]=="evaluation-source-review")
            {
                var report=Ask("Independently reviewed current MDE report document ID: ");
                var copy=Ask("Previously inspected protected MDE report copy: ");
                var sourceKind=Ask("Source kind (family_report/direct_observation/measurement/qualified_interpretation): ").ToLowerInvariant();
                var disposition=Ask("Disposition (verified/insufficient/conflicting/not_assessed): ").ToLowerInvariant();
                var finding=Ask("Independent source-specific finding: ");
                var detail=Ask("Detail JSON object ({} if none; measurement requires instrument and unit): ");
                if (Ask("Confirm exact current report and source-specific finding? Type RECORD: ")!="RECORD")
                    throw new OperationCanceledException();
                var result=await client.RecordEvaluationSourceEvidenceAsync(
                    caseId,report,copy,sourceKind,disposition,finding,detail);
                Console.WriteLine("Recorded evaluation source review: "+result);
                Console.WriteLine("No clinical conclusion, eligibility inference, signature or submission authorized.");
                return 0;
            }

            if (args[0]=="evaluation-team-conclusion")
            {
                var report=Ask("Independently reviewed current MDE report document ID: ");
                var team=Ask("Current independently reviewed team plan document ID: ");
                var copy=Ask("Previously inspected protected MDE report copy: ");
                var disposition=Ask("Team conclusion disposition (verified/insufficient/conflicting/not_concluded): ").ToLowerInvariant();
                var finding=Ask("Independent human team conclusion finding: ");
                if (Ask("Confirm exact report, team plan and human conclusion? Type RECORD: ")!="RECORD")
                    throw new OperationCanceledException();
                var result=await client.RecordEvaluationTeamConclusionAsync(
                    caseId,report,team,copy,disposition,finding);
                Console.WriteLine("Recorded evaluation team conclusion: "+result);
                Console.WriteLine("No eligibility inference, signature, packet approval or submission authorized.");
                return 0;
            }

            if (args[0]=="evaluation-packet-receipt")
            {
                var report=Ask("Independently reviewed current MDE report document ID: ");
                var team=Ask("Current independently reviewed team plan document ID: ");
                var copy=Ask("Previously inspected protected MDE report copy: ");
                var receiptKind=Ask("Receipt kind (transfer/return): ").ToLowerInvariant();
                var reference=Ask("External receipt reference: ");
                var receiptHash=Ask("External receipt SHA-256: ").ToLowerInvariant();
                var finding=Ask("Independent receipt finding: ");
                if (Ask("Confirm manual receipt only; no submission or eligibility action? Type RECORD: ")!="RECORD")
                    throw new OperationCanceledException();
                var result=await client.RecordEvaluationPacketReceiptAsync(
                    caseId,report,team,copy,receiptKind,reference,receiptHash,finding);
                Console.WriteLine("Recorded evaluation packet receipt: "+result);
                Console.WriteLine("Manual transfer/return evidence recorded. No automatic submission, signature or eligibility inference authorized.");
                return 0;
            }

            if (args[0]=="evaluation-access")
            {
                var document=Ask("Independently reviewed access plan document ID: ");
                var teamDocument=Ask("Current reviewed team plan document ID: ");
                var copy=Ask("Previously inspected protected access plan copy: ");
                var preferredLanguage=Ask("Documented family language (blank if unknown): ");
                var evaluationLanguage=Ask("Planned evaluation language (blank if unknown): ");
                var languageReference=Ask("Language evidence reference in the inspected plan: ");
                var specialistStatus=Ask("Specialist status (confirmed/not_required/pending/undetermined): ");
                var specialistReference=Ask("Specialist qualification or non-applicability evidence reference: ");
                var interpreterStatus=Ask("Interpreter status (confirmed/not_required/pending/undetermined): ");
                var interpreterReference=Ask("Interpreter arrangement or non-applicability evidence reference: ");
                var feasibilityStatus=Ask("Feasibility status (confirmed/hold/undetermined): ");
                var feasibilityReference=Ask("Feasibility evidence reference: ");
                var finding=Ask("Independent evidence finding: ");
                if (Ask("Confirm exact plan and explicit evidence dispositions? Type RECORD: ")!="RECORD")
                    throw new OperationCanceledException();
                var plan=System.Text.Json.JsonSerializer.Serialize(new {preferredLanguage,evaluationLanguage,languageReference,
                    specialistStatus,specialistReference,interpreterStatus,interpreterReference,feasibilityStatus,feasibilityReference});
                var access=await client.RecordEvaluationAccessAsync(caseId,document,teamDocument,copy,plan,finding);
                Console.WriteLine("Recorded evaluation access review: "+access);
                Console.WriteLine("No eligibility, signature or submission authorized.");
                return 0;
            }

            if (args[0]=="evaluation-team")
            {
                var document=Ask("Independently reviewed team plan document ID: ");
                var copy=Ask("Previously inspected protected team plan copy: ");
                var disciplines=Ask("Required disciplines, comma-separated lowercase identifiers: ")
                    .Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
                var members=new List<object>();
                while (true)
                {
                    var actorId=Ask("Assigned evaluator account ID (blank to finish): ");
                    if (actorId.Length==0) break;
                    var discipline=Ask("Discipline: ");
                    var qualificationReference=Ask("Qualification reference in the inspected plan: ");
                    members.Add(new {actorId,discipline,qualificationReference});
                }
                var finding=Ask("Independent qualification and discipline coverage finding: ");
                if (Ask("Confirm exact reviewed plan and member credentials? Type RECORD: ")!="RECORD")
                    throw new OperationCanceledException();
                var team=await client.RecordEvaluationTeamAsync(caseId,document,copy,
                    System.Text.Json.JsonSerializer.Serialize(disciplines),
                    System.Text.Json.JsonSerializer.Serialize(members),finding);
                Console.WriteLine("Recorded team review: "+team);
                Console.WriteLine("No eligibility, signature or submission authorized.");
                return 0;
            }

            Console.WriteLine("""
                Evidence classifications:
                  1. Submission checklist
                  2. Signed evaluation consent
                  3. EI-Hub summary
                  4. Health assessment
                  5. MDE report
                  6. MDE summary
                  7. Telehealth consent
                  8. Delay documentation
                  9. Outside evaluation
                 10. Family-directed assessment
                 11. Screening pathway plan
                 12. Signed screening consent
                 13. Screening report
                 14. Diagnosed-condition pathway evidence
                 15. Evaluation team plan and credential evidence
                 16. Evaluation specialist, language, interpreter and feasibility evidence
                """);

            var kind=Ask("Classification (1-16): ") switch
            {
                "1"=>"mde_submission_checklist",
                "2"=>"mde_signed_evaluation_consent",
                "3"=>"mde_eihub_summary",
                "4"=>"signed_health_evidence",
                "5"=>"mde_report",
                "6"=>"mde_summary",
                "7"=>"mde_telehealth_consent",
                "8"=>"mde_delay_documentation",
                "9"=>"mde_outside_evaluation",
                "10"=>"mde_family_assessment",
                "11"=>"screening_plan",
                "12"=>"screening_consent",
                "13"=>"screening_report",
                "14"=>"diagnosed_condition_pathway",
                "15"=>"evaluation_team_plan",
                "16"=>"evaluation_access_plan",
                _=>throw new ArgumentException(
                    "Invalid classification.")
            };

            if (args[0]=="applicability")
            {
                var version=await client.ReadApplicabilityVersionAsync(
                    caseId,kind);

                Console.WriteLine(
                    "Current recorded version: "+version);

                var expected=int.Parse(Ask(
                    "Expected version (use original version on retry): "));

                var request=Ask(
                    "Decision request ID (blank for new): ");

                if (request.Length==0)
                    request=Guid.NewGuid().ToString("N");

                Console.WriteLine("Request ID: "+request);

                var checklistId=Ask(
                    "Current independently verified checklist ID: ");

                var inspectedPath=Ask(
                    "Previously inspected protected checklist copy: ");

                var applicability=Ask(
                    "Type REQUIRED or NOT_APPLICABLE: ") switch
                {
                    "REQUIRED"=>"required",
                    "NOT_APPLICABLE"=>"not_applicable",
                    _=>throw new OperationCanceledException()
                };

                var finding=Ask(
                    "Evidence-based reason (12-500 characters): ");

                if (Ask("Confirm this applicability decision? Type YES: ")
                    !="YES")
                    return 2;

                var recorded=await client.RecordApplicabilityAsync(
                    caseId,kind,request,expected,checklistId,
                    inspectedPath,applicability,finding);

                Console.WriteLine(
                    "Recorded applicability: "+recorded);

                Console.WriteLine(
                    "Refresh the evaluation workspace. " +
                    "No packet submission is authorized.");

                return 0;
            }

            var id=Ask("Document request ID (32 lowercase hex): ");

            if (args[0]=="receive" && id.Length==0)
                id=Guid.NewGuid().ToString("N");

            if (args[0]=="receive")
            {
                // Display the stable identifier before any
                // mutation so uncertain outcomes can be retried.
                Console.WriteLine("Request ID: "+id);

                var previous=Ask(
                    "Predecessor document ID (blank for original): ");

                var path=Ask("Protected local source file: ");

                var result=await client.ReceiveAsync(
                    caseId,kind,id,
                    previous.Length==0 ? null : previous,
                    path);

                Console.WriteLine(
                    "Document registered: "+result);

                Console.WriteLine(
                    "Pending independent review. No submission authorized.");
            }
            else if (args[0]=="inspect")
            {
                var path=Ask(
                    "New file in protected local review directory: ");

                var source=await client.InspectAsync(
                    caseId,kind,id,path);

                Console.WriteLine(
                    "Verified source retrieved: "+source.Id);

                Console.WriteLine(
                    "SHA256: "+source.Address.Sha256);

                Console.WriteLine(
                    "Inspect with an approved offline viewer.");

                Console.WriteLine(
                    "Object integrity is not clinical verification.");
            }
            else
            {
                var path=Ask(
                    "Previously inspected protected local file: ");

                Console.WriteLine(
                    "Confirm the document's content, signature, " +
                    "case association and required clinical details.");

                var decision=Ask(
                    "Type VERIFY or REJECT after independent review: ")
                    switch
                    {
                        "VERIFY"=>"verified",
                        "REJECT"=>"rejected",
                        _=>throw new OperationCanceledException()
                    };

                var reason=Ask(
                    "Review finding and reason (12-500 characters): ");

                var result=await client.DecideAsync(
                    caseId,kind,id,path,decision,reason);

                Console.WriteLine(
                    "Recorded review decision: "+result);

                Console.WriteLine(
                    "Refresh the evaluation workspace. " +
                    "The referral clock and submission hold remain.");
            }

            Console.WriteLine(
                "Retain source documents in the approved store. " +
                "Handle review copies under local retention policy.");

            return 0;
        }
        catch (PostgresException error)
        {
            // Do not echo SQL parameters, patient details,
            // connection strings or database error details.
            await Console.Error.WriteLineAsync(
                "Packet operation not confirmed. SQLSTATE: "+
                error.SqlState);

            return 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync(
                "Packet operation not confirmed: "+
                error.GetType().Name);

            return 1;
        }
    }
}
