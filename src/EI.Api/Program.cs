// EISC API host. Minimal API endpoints are wired starting in M4.
// For M0 this only exposes /health so the compose stack reports green.

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok", milestone = "M0" }));
app.MapGet("/status", () => Results.Ok(new
{
    ai_enabled = false,
    model_digest = (string?)null,
    air_gap = true,
    milestone = "M0"
}));

app.Run();
