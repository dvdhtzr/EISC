using EI.Agents;
using EI.Data;
using EI.Worker;

var builder = Host.CreateApplicationBuilder(args);

if (builder.Configuration.GetValue<bool>(
        "Features:AiEnabled"))
    throw new InvalidOperationException(
        "AI cannot be enabled during M4.");

var connectionString =
    builder.Configuration.GetConnectionString("RuntimeDb")
    ?? throw new InvalidOperationException(
        "Runtime database configuration is required.");

var agencyId = builder.Configuration["Agency:Id"];

var workerActorId =
    builder.Configuration["Worker:ActorId"];

ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);
ArgumentException.ThrowIfNullOrWhiteSpace(workerActorId);

builder.Services.AddSingleton(
    new ScopedDraftQueue(connectionString, agencyId));

builder.Services.AddSingleton<DisabledDraftingService>();

builder.Services.AddHostedService<DraftJobWorker>(
    services => new DraftJobWorker(
        services.GetRequiredService<DisabledDraftingService>(),
        workerActorId));

var host = builder.Build();
await host.RunAsync();