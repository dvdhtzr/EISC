// EISC background worker. Hosts MAF orchestrations and cron jobs from M4 onward.
// For M0 the worker starts and idles so compose reports it healthy.

var builder = Host.CreateApplicationBuilder(args);
var host = builder.Build();
await host.RunAsync();
