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

    private static JurisdictionPolicyPack Pack(
        string version, DateOnly from, DateOnly? to = null,
        string jurisdiction = "NYC-NY") =>
        new(jurisdiction, version, from, to, "bundle",
            new Dictionary<string, string>());

    [Fact]
    public void Effective_window_includes_both_boundary_days()
    {
        var pack = Pack("2026.1", new(2026, 1, 1), new(2026, 5, 31));

        Assert.False(pack.AppliesOn(new(2025, 12, 31)));
        Assert.True(pack.AppliesOn(new(2026, 1, 1)));
        Assert.True(pack.AppliesOn(new(2026, 5, 31)));
        Assert.False(pack.AppliesOn(new(2026, 6, 1)));
        Assert.True((pack with { EffectiveTo = null })
            .AppliesOn(new(2030, 1, 1)));
    }

    [Fact]
    public void Overlapping_packs_select_most_recently_effective()
    {
        var older = Pack("2026.9", new(2026, 1, 1));
        var newer = Pack("2026.1", new(2026, 6, 1));

        Assert.Same(newer, JurisdictionPolicySelector.Select(
            [older, newer], "NYC-NY", new(2026, 8, 1)));
        Assert.Same(newer, JurisdictionPolicySelector.Select(
            [newer, older], "NYC-NY", new(2026, 8, 1)));
    }

    [Fact]
    public void Same_day_packs_are_ambiguous()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            JurisdictionPolicySelector.Select(
                [
                    Pack("2026.1", new(2026, 1, 1)),
                    Pack("2026.2", new(2026, 1, 1))
                ], "NYC-NY", new(2026, 8, 1)));

        Assert.Contains("Ambiguous", error.Message);
    }

    [Fact]
    public void Another_jurisdiction_is_never_substituted()
    {
        var other = Pack("2026.2", new(2026, 6, 1), jurisdiction: "OTHER");
        var own = Pack("2026.1", new(2026, 1, 1));

        Assert.Same(own, JurisdictionPolicySelector.Select(
            [other, own], "NYC-NY", new(2026, 8, 1)));

        var error = Assert.Throws<InvalidOperationException>(() =>
            JurisdictionPolicySelector.Select(
                [other], "NYC-NY", new(2026, 8, 1)));

        Assert.Contains("NYC-NY", error.Message);
    }

    [Fact]
    public void Selection_requires_packs_and_jurisdiction()
    {
        Assert.Throws<ArgumentNullException>(() =>
            JurisdictionPolicySelector.Select(
                null!, "NYC-NY", new(2026, 1, 1)));
        Assert.Throws<ArgumentException>(() =>
            JurisdictionPolicySelector.Select([], " ", new(2026, 1, 1)));
    }
}
