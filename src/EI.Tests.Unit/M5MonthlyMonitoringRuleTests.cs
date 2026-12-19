using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5MonthlyMonitoringRuleTests
{
    private static readonly DateOnly Today=new(2026,12,14);

    private static readonly DateTimeOffset Now=
        new(2026,12,14,20,0,0,TimeSpan.Zero);

    private static MonitoringServiceBinding[] Roster() =>
        [
            new("SPEECH","PLAN",1,"AUTH-S",1),
            new("SPECIAL","PLAN",1,"AUTH-I",1)
        ];

    private static MonthlyMonitoringBody Conversation() =>
        new("conversation","PARENT",Now,
            "Actual reported family conversation.",
            Roster().Select(s=>new MonitoringServiceResponse(
                s,"receiving","reported_none","satisfied",
                "Synthetic current response.")).ToArray(),
            "Routine facts","Reported strategies",
            "Requested support","Pending service facts",
            "Preschool facts","Coordination facts",
            null,[],Today.AddDays(5),"Family requested follow-up");

    private static MonthlyMonitoringBody Attempt() =>
        new("attempt",null,Now,"No response.",[],
            null,null,null,null,null,null,null,[],
            Today.AddDays(10),"Reported retry commitment");

    private static MonthlyMonitoringResult Result(
        int version,MonthlyMonitoringBody report,
        MonitoringConcern[]? concerns=null,
        DateOnly? month=null) =>
        new(version,month ?? MonthlyMonitoringRules.Month(Today),
            "OSC","EVENT-"+version,Now,Roster(),report,concerns ?? []);

    [Fact]
    public void Entire_exact_roster_is_required()
    {
        MonthlyMonitoringRules.Validate(
            Conversation(),Roster(),Today,Now);

        Assert.Throws<InvalidOperationException>(()=>
            MonthlyMonitoringRules.Validate(
                Conversation() with { Services=[] },
                Roster(),Today,Now));
    }

    [Fact]
    public void Superseded_authority_binding_is_rejected()
    {
        var roster=Roster();

        roster[0]=roster[0] with { AuthorizationVersion=2 };

        Assert.Throws<InvalidOperationException>(()=>
            MonthlyMonitoringRules.Validate(
                Conversation(),roster,Today,Now));
    }

    [Fact]
    public void Attempt_cannot_supply_family_answers()
    {
        MonthlyMonitoringRules.Validate(
            Attempt(),Roster(),Today,Now);

        Assert.Throws<ArgumentException>(()=>
            MonthlyMonitoringRules.Validate(
                Attempt() with { DailyRoutines="Invented answer" },
                Roster(),Today,Now));
    }

    [Fact]
    public void Prior_satisfaction_is_not_this_months_answer()
    {
        var prior=Result(1,Conversation(),month:Today.AddMonths(-1)
            .AddDays(1-Today.Day));

        var current=Result(2,Attempt());

        var projection=MonthlyMonitoringRules.Project(
            [prior,current],Roster(),Today,false);

        Assert.Null(projection.CurrentConversation);

        Assert.Equal("current_month_conversation_missing",
            projection.Status);
    }

    [Fact]
    public void Attempt_cannot_postpone_existing_contact_date()
    {
        var projection=MonthlyMonitoringRules.Project(
            [
                Result(1,Conversation()),
                Result(2,Attempt())
            ],Roster(),Today,false);

        Assert.Equal(Today.AddDays(5),projection.NextContactOn);
        Assert.Equal(1,projection.CurrentConversation?.Version);
    }

    [Fact]
    public void Unanswered_attempt_carries_concerns_forward()
    {
        var open=MonthlyMonitoringRules.AdvanceConcerns(
            [],Conversation() with {
                NewConcern="Is speech actually available?"
            },1);

        var carried=MonthlyMonitoringRules.AdvanceConcerns(
            open,Attempt(),2);

        Assert.Single(carried);
        Assert.Equal(open[0],carried[0]);
    }

    [Fact]
    public void Explicit_resolution_targets_exact_outstanding_concern()
    {
        var open=MonthlyMonitoringRules.AdvanceConcerns(
            [],Conversation() with { NewConcern="Open question" },1);

        var resolved=MonthlyMonitoringRules.AdvanceConcerns(
            open,Conversation() with {
                Resolutions=[
                    new(open[0].Id,"Family reports the issue was resolved.")
                ]
            },2);

        Assert.Empty(resolved);
        Assert.Single(open);

        Assert.Throws<InvalidOperationException>(()=>
            MonthlyMonitoringRules.AdvanceConcerns(
                [],Conversation() with {
                    Resolutions=[new("unknown","Reported resolution")]
                },3));
    }

    [Fact]
    public void Partial_conversation_retains_outstanding_questions()
    {
        var report=Conversation() with { DailyRoutines=null };

        var projection=MonthlyMonitoringRules.Project(
            [Result(1,report)],Roster(),Today,false);

        Assert.Equal("current_month_questions_outstanding",
            projection.Status);
    }

    [Fact]
    public void Corrected_source_prevents_unqualified_current_status()
    {
        var projection=MonthlyMonitoringRules.Project(
            [Result(1,Conversation())],Roster(),Today,true);

        Assert.True(projection.SourceReviewRequired);
        Assert.Equal("source_review_required",projection.Status);
    }

    [Fact]
    public void Contact_review_uses_current_exact_service_roster()
    {
        var roster=Roster();

        roster[0]=roster[0] with { PlanVersion=2 };

        var projection=MonthlyMonitoringRules.Project(
            [Result(1,Conversation())],roster,Today,false);

        Assert.Equal("service_roster_changed",projection.Status);
    }

    [Fact]
    public void Conversation_boundary_and_text_guards_are_enforced()
    {
        var boundary = Conversation() with
        {
            NextContactOn = Today
        };

        MonthlyMonitoringRules.Validate(
            boundary, Roster(), Today, Now);

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    ReportedAt = Now.AddSeconds(1)
                },
                Roster(), Today, Now));

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    ReportedAt = default
                },
                Roster(), Today, Now));

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    ContactFacts = " "
                },
                Roster(), Today, Now));

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    NextContactBasis = " "
                },
                Roster(), Today, Now));

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    ParticipantId = " "
                },
                Roster(), Today, Now));
    }

    [Fact]
    public void Attempt_cannot_contain_any_family_or_service_response()
    {
        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Attempt() with
                {
                    ParticipantId = "PARENT"
                },
                Roster(), Today, Now));

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Attempt() with
                {
                    Services = Conversation().Services
                },
                Roster(), Today, Now));

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Attempt() with
                {
                    Resolutions =
                    [
                        new(
                            "concern-1",
                            "Invented resolution")
                    ]
                },
                Roster(), Today, Now));
    }

    [Theory]
    [InlineData("invalid")]
    public void Invalid_service_delivery_is_rejected(
        string delivery)
    {
        var response = Conversation().Services[0] with
        {
            Delivery = delivery
        };

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    Services = [response, Conversation().Services[1]]
                },
                Roster(), Today, Now));
    }

    [Theory]
    [InlineData("invalid")]
    public void Invalid_service_missed_visit_value_is_rejected(
        string missedVisits)
    {
        var response = Conversation().Services[0] with
        {
            MissedVisits = missedVisits
        };

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    Services = [response, Conversation().Services[1]]
                },
                Roster(), Today, Now));
    }

    [Theory]
    [InlineData("invalid")]
    public void Invalid_service_satisfaction_value_is_rejected(
        string satisfaction)
    {
        var response = Conversation().Services[0] with
        {
            Satisfaction = satisfaction
        };

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    Services = [response, Conversation().Services[1]]
                },
                Roster(), Today, Now));
    }
    [Fact]
    public void Text_boundaries_are_enforced()
    {
        var validText = Conversation() with
        {
            ContactFacts = new string('c', 2000),
            NextContactBasis = new string('b', 500),
            ParticipantId = new string('p', 200)
        };

        MonthlyMonitoringRules.Validate(
            validText, Roster(), Today, Now);

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                validText with
                {
                    ContactFacts = new string('c', 2001)
                },
                Roster(), Today, Now));

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                validText with
                {
                    NextContactBasis = new string('b', 501)
                },
                Roster(), Today, Now));

        Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                validText with
                {
                    ParticipantId = new string('p', 201)
                },
                Roster(), Today, Now));
    }
[Fact]
    public void Each_required_completion_field_is_independently_guarded()
    {
        foreach (var body in new[]
        {
            Conversation() with { DailyRoutines = null },
            Conversation() with { FamilyStrategies = null },
            Conversation() with { RequestedSupport = null },
            Conversation() with { PendingServices = null },
            Conversation() with { PreschoolPlanning = null },
            Conversation() with { CoordinationConcerns = null }
        })
        {
            var projection = MonthlyMonitoringRules.Project(
                [Result(1, body)],
                Roster(),
                Today,
                false);

            Assert.Equal(
                "current_month_questions_outstanding",
                projection.Status);
        }
    }

    [Fact]
    public void Service_response_requires_all_three_discussion_dimensions()
    {
        var baseResponse = Conversation().Services[0];

        foreach (var response in new[]
        {
            baseResponse with { Delivery = "not_discussed" },
            baseResponse with { MissedVisits = "not_discussed" },
            baseResponse with { Satisfaction = "not_discussed" }
        })
        {
            var services = Conversation().Services;
            services[0] = response;

            var projection = MonthlyMonitoringRules.Project(
                [
                    Result(
                        1,
                        Conversation() with
                        {
                            Services = services
                        })
                ],
                Roster(),
                Today,
                false);

            Assert.Equal(
                "current_month_questions_outstanding",
                projection.Status);
        }
    }

    [Fact]
    public void Concern_history_is_ordered_by_opened_version()
    {
        var later = MonthlyMonitoringRules.AdvanceConcerns(
            [],
            Conversation() with
            {
                NewConcern = "Later concern"
            },
            2);

        var earlier = MonthlyMonitoringRules.AdvanceConcerns(
            later,
            Conversation() with
            {
                NewConcern = "Earlier concern"
            },
            1);

        Assert.Equal(
            new[] { "concern-1", "concern-2" },
            earlier.Select(item => item.Id));
    }
    [Fact]
    public void Monthly_surviving_validation_branches_are_observable()
    {
        var textError = Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    ContactFacts = " "
                },
                Roster(), Today, Now));

        Assert.Equal(
            "Actual contact facts and explicit follow-up required.",
            textError.Message);

        var controlError = Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    ContactFacts = "\0ordinary text"
                },
                Roster(), Today, Now));

        Assert.Equal(
            "Actual contact facts and explicit follow-up required.",
            controlError.Message);

        var familyError = Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    DailyRoutines = " ",
                    FamilyStrategies = "Valid family strategy"
                },
                Roster(), Today, Now));

        Assert.Equal(
            "Invalid reported family response.",
            familyError.Message);

        var services = Conversation().Services;
        services[0] = services[0] with
        {
            Binding = null
        };

        var bindingError = Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    Services = services
                },
                Roster(), Today, Now));

        Assert.Equal(
            "Invalid service response.",
            bindingError.Message);

        var deliveryErrorServices = Conversation().Services;
        deliveryErrorServices[0] =
            deliveryErrorServices[0] with
            {
                Delivery = "invalid"
            };

        var deliveryError = Assert.Throws<ArgumentException>(() =>
            MonthlyMonitoringRules.Validate(
                Conversation() with
                {
                    Services = deliveryErrorServices
                },
                Roster(), Today, Now));

        Assert.Equal(
            "Invalid service monitoring response.",
            deliveryError.Message);
    }

    [Fact]
    public void Attempt_responses_and_new_concerns_are_independently_guarded()
    {
        var concernOnly = Assert.Throws<InvalidOperationException>(() =>
            MonthlyMonitoringRules.AdvanceConcerns(
                [],
                Attempt() with
                {
                    NewConcern = "A concern introduced by the attempt."
                },
                1));

        Assert.Equal(
            "Attempt cannot resolve family concerns.",
            concernOnly.Message);

        var resolutionOnly = Assert.Throws<InvalidOperationException>(() =>
            MonthlyMonitoringRules.AdvanceConcerns(
                [],
                Conversation() with
                {
                    Resolutions =
                    [
                        new("unknown", "Resolution")
                    ]
                },
                1));

        Assert.Equal(
            "Resolved concern is not currently outstanding.",
            resolutionOnly.Message);
    }}









