using EI.Domain;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5PaponeContractTests
{
    private static PaponeContent Empty() => new(null,null,null,null,null,null,null,null,null);

    [Fact]
    public void Missing_sections_remain_missing()
    {
        var content=Empty();
        content.Validate();
        Assert.Null(content.Purpose);
        Assert.Null(content.ParticipantResponse);
        Assert.Null(content.EvidenceEventId);
    }

    [Fact]
    public void Response_requires_actual_participant()
    {
        Assert.Throws<ArgumentException>(() => (Empty() with { ParticipantResponse="Reported" }).Validate());
        (Empty() with { ParticipantResponse="Reported",ParticipantId="P01" }).Validate();
    }

    [Fact]
    public void Text_and_reference_bounds_fail_closed()
    {
        Assert.Throws<ArgumentException>(() => (Empty() with { Purpose=" " }).Validate());
        Assert.Throws<ArgumentException>(() => (Empty() with { Evidence=new string('x',4001) }).Validate());
        Assert.Throws<ArgumentException>(() => (Empty() with { EvidenceEventId="a\nb" }).Validate());
        Assert.Throws<ArgumentException>(() => (Empty() with { ParticipantId=new string('p',201) }).Validate());
    }

    [Fact]
    public void Manual_note_has_no_signature()
    {
        var note=new PaponeNote(Empty(),"CHD",null,null,null,null,"Service coordinator",null,null);
        Assert.Equal("unsigned",note.SignatureStatus);
        Assert.Null(note.SignedAt);
    }
}
