using System.Text;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using EI.Domain;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // The packet and day-45 tasks created at admission must be closable, and
    // only against an independently reviewed report of the actual activity.
    private static async Task VerifyM5ReferralMilestonesAsync(NpgsqlConnection admin,string password,
        LocalBlobStore store,ScopedEventRepository repository,RepositoryIdentity identity)
    {
        const string caseId="R34-UNREVIEWED", login="eisc_r34_milestone_probe";
        async Task<string> TaskId(string kind)=>(string)(await Scalar(admin,
            $"SELECT id FROM task WHERE case_id='{caseId}' AND kind='{kind}'"))!;
        var packetTask=await TaskId("mde_packet");
        var meetingTask=await TaskId("referral_day_45");
        var parent=(string)(await Scalar(admin,
            $"SELECT participant_id FROM event WHERE case_id='{caseId}' AND participant_id IS NOT NULL ORDER BY id LIMIT 1"))!;
        var at=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds());
        var filing=new AppendEventRequest(caseId,"filing",null,"filing",null,null,
            [new ConfirmedFact("intake_mde_packet","Synthetic packet submission","osc")],null,at,null,
            new PaponeContent("Submit evaluation packet","Submitted packet",null,"Submission receipt retained",null,null,null,null,null));
        var meeting=new AppendEventRequest(caseId,"service_coordination",parent,"in_person",null,null,
            [new ConfirmedFact("F1","Synthetic parent attended the plan meeting","parent"),
             new ConfirmedFact("intake_referral_day_45","Synthetic initial plan meeting held","osc")],null,at,null,
            new PaponeContent("Initial plan meeting","Attended the meeting","Agreed to the plan outcomes",
                "Meeting held",null,null,parent,parent,null));

        await Reject<ArgumentException>(()=>repository.AppendAsync(identity,
            meeting with { Facts=[..meeting.Facts,filing.Facts[0]] },"R34-MS-MIXED","new"));
        await Reject<ArgumentException>(()=>repository.AppendAsync(identity,
            filing with { Facts=[meeting.Facts[1]] },"R34-MS-NOFAMILY","new"));
        var packet=(await repository.AppendAsync(identity,filing,"R34-MS-PACKET","new")).Event.Id;
        var plan=(await repository.AppendAsync(identity,meeting,"R34-MS-MEETING","new")).Event.Id;

        Task<TaskCloseResult> Close(string task,string evidence,string key)=>repository.CloseFollowupAsync(identity,
            new TaskCloseCommand(caseId,task,evidence,key,"1"));
        await Reject<InvalidOperationException>(()=>Close(packetTask,packet,"R34-MS-UNREVIEWED"));
        await Reject<InvalidOperationException>(()=>Close(meetingTask,plan,"R34-MS-UNREVIEWED-2"));

        var directory=Path.Combine(Path.GetTempPath(),"eisc-r34-milestone-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        var secret=LocalCredentialCrypto.NewToken();
        await Execute(admin,$"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
            GRANT eisc_packet_operator TO {login};
            INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','R34-REVIEWER');
            """);
        try
        {
            var client=new PacketDocumentClient(Connection(login,secret),store);
            async Task Review(string task,string evidence,string label)
            {
                var original=Path.Combine(directory,label+".pdf");
                await File.WriteAllBytesAsync(original,Encoding.UTF8.GetBytes($"%PDF-1.4\n% SYNTHETIC {label}\n%%EOF\n"));
                await client.ReviewIntakeMilestoneAsync(caseId,task,evidence,Guid.NewGuid().ToString("N"),0,original,
                    Path.Combine(directory,label+"-copy.pdf"),(_,_)=>("verified","Synthetic independently verified milestone"));
            }
            // A report cannot be reviewed against the other task.
            await Reject<PostgresException>(()=>Review(packetTask,plan,"wrong-packet"));
            await Reject<PostgresException>(()=>Review(meetingTask,packet,"wrong-meeting"));
            await Review(packetTask,packet,"packet");
            await Review(meetingTask,plan,"meeting");
        }
        finally
        {
            await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;");
            Directory.Delete(directory,true);
        }

        var ready=(await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!;
        Check(ready.Single(x=>x.TaskId==packetTask) is { Status:"ready" } p && p.ReadyEventIds.SequenceEqual([packet]) &&
            ready.Single(x=>x.TaskId==meetingTask) is { Status:"ready" } m && m.ReadyEventIds.SequenceEqual([plan]),
            "Reviewed milestones not offered for completion.");
        await Reject<InvalidOperationException>(()=>Close(packetTask,plan,"R34-MS-CROSS"));
        var one=await Close(packetTask,packet,"R34-MS-CLOSE-PACKET");
        Check(one==await Close(packetTask,packet,"R34-MS-CLOSE-PACKET") && one.Status=="closed" &&
            (await Close(meetingTask,plan,"R34-MS-CLOSE-MEETING")).Status=="closed" &&
            await True(admin,$"""
                SELECT count(*)=0 FROM task WHERE case_id='{caseId}' AND status='open'
                    AND kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')
                """) && await True(admin,"SELECT eisc_verify_audit_chain()"),
            "Admission tasks could not all be closed.");
        Check((await repository.ReadCoordinatorCaseAsync(identity,caseId)).IntakeCompletion!
            .All(x=>x.Status=="closed_historical"),"Closed milestones offered for another closure.");
        Console.WriteLine("M5_R34_ADMISSION_TASKS_CLOSABLE_PASS");
    }
}
