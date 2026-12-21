using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class JurisdictionPolicySelectorTests
{
    [Fact]
    public void Selects_latest_effective_pack()
    {
        var result = JurisdictionPolicySelector.Select(
            [
                new("NYC-NY", "2026.1", new(2026, 1, 1), new(2026, 5, 31), "a", new Dictionary<string,string>()),
                new("NYC-NY", "2026.2", new(2026, 6, 1), null, "b", new Dictionary<string,string>())
            ], "NYC-NY", new(2026, 8, 1));

        Assert.Equal("2026.2", result.Version);
    }

    [Fact]
    public void Rejects_missing_effective_pack()
    {
        Assert.Throws<InvalidOperationException>(() =>
            JurisdictionPolicySelector.Select([], "NYC-NY", new(2026, 1, 1)));
    }
}
