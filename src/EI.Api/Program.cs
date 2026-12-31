using EI.Api;

if (args.Length == 1 &&
    args[0] == "--provision-local-account")
{
    try
    {
        await LocalAccountProvisioningCommand.RunAsync();
    }
    catch (Exception exception)
    {
        // Never print connection strings, credential values,
        // provider details or an operator terminal stack trace.
        await Console.Error.WriteLineAsync(
            "Local provisioning failed: "+
            exception.GetType().Name);

        Environment.ExitCode=1;
    }

    return;
}

if (args.Length == 1 && args[0] == "--prepare-demo-billing")
{
    // The connection string stays out of the process arguments.
    await DemoBillingPreparation.RunAsync(
        Environment.GetEnvironmentVariable("ConnectionStrings__RuntimeDb")
        ?? throw new InvalidOperationException(
            "Runtime database configuration is required."));

    Console.WriteLine("DEMO_BILLING_PREPARED");
    return;
}

var app = ApiHost.Build(args);
await app.RunAsync();
