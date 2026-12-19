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
        Console.Error.WriteLine(
            "Local provisioning failed: "+
            exception.GetType().Name);

        Environment.ExitCode=1;
    }

    return;
}

var app = ApiHost.Build(args);
await app.RunAsync();
