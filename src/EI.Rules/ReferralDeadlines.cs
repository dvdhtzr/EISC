using EI.Domain;

namespace EI.Rules;

/// <summary>
/// NYC referral clock; the referral local calendar date is day one.
/// </summary>
public static class ReferralDeadlines
{
    public static DateOnly Day45(CaseSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // Consent, assignment and later contacts do not reset the clock.
        return snapshot.Case.ReferralDate.AddDays(44);
    }
}
