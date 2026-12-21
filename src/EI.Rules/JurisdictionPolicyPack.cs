namespace EI.Rules;

public sealed record JurisdictionPolicyPack(
    string Jurisdiction,
    string Version,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string SourceBundleId,
    IReadOnlyDictionary<string, string> Rules)
{
    public bool AppliesOn(DateOnly date) =>
        date >= EffectiveFrom && (EffectiveTo is null || date <= EffectiveTo);
}

/// <summary>Deterministically selects the one effective policy pack.</summary>
public static class JurisdictionPolicySelector
{
    public static JurisdictionPolicyPack Select(
        IEnumerable<JurisdictionPolicyPack> packs,
        string jurisdiction,
        DateOnly asOf)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentException.ThrowIfNullOrWhiteSpace(jurisdiction);

        var matches = packs.Where(pack =>
                StringComparer.Ordinal.Equals(pack.Jurisdiction, jurisdiction) &&
                pack.AppliesOn(asOf))
            .OrderByDescending(pack => pack.EffectiveFrom)
            .ThenByDescending(pack => pack.Version, StringComparer.Ordinal)
            .ToArray();

        if (matches.Length == 0)
            throw new InvalidOperationException(
                $"No effective policy pack exists for {jurisdiction} on {asOf:yyyy-MM-dd}.");
        if (matches.Length > 1 && matches[0].EffectiveFrom == matches[1].EffectiveFrom)
            throw new InvalidOperationException(
                $"Ambiguous policy packs exist for {jurisdiction} on {asOf:yyyy-MM-dd}.");
        return matches[0];
    }
}
