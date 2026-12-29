namespace EI.Agents;

/// <summary>
/// The fixed synthetic identity of loopback Demo Mode. It must match
/// tests/seed/DEMO-001.sql. The database still authorizes every read.
/// </summary>
public static class DemoIdentity
{
    public const string AgencyId = "AGY-A";
    public const string ActorId = "OSC-001";

    public static string[] Roles =>
        ["coordinator", "supervisor", "biller", "evaluator"];
}
