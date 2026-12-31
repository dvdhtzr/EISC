using System.Text.Json.Serialization;
using EI.Data.Authentication;

namespace EI.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountSetupBeginBody(
    string? Username, string? TemporaryPassword);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountSetupCompleteBody(
    string? ChallengeToken, string? Code, string? NewPassword);

/// <summary>
/// First sign-in and credential reset. The account holder, not the
/// administrator, chooses the password and receives the authenticator key.
/// </summary>
internal static class AccountSetupEndpoints
{
    private static async Task<IResult> RunAsync(
        SemaphoreSlim admission, Func<Task<IResult>> action)
    {
        if (!await admission.WaitAsync(0))
            return Results.StatusCode(429);

        try
        {
            return await action();
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { code = "invalid_new_password" });
        }
        finally
        {
            admission.Release();
        }
    }

    private static IResult Denied() =>
        Results.Json(new { code = "authentication_failed" }, statusCode: 401);

    internal static void Install(
        WebApplication app,
        BrowserAuthenticationRepository authentication,
        SemaphoreSlim admission)
    {
        app.MapPost("/api/auth/setup/begin",
            (HttpContext http, AccountSetupBeginBody body) =>
                RunAsync(admission, async () =>
                    await authentication.BeginSetupAsync(
                        body.Username, body.TemporaryPassword,
                        http.RequestAborted) is { } setup
                        ? Results.Ok(setup) : Denied()));

        app.MapPost("/api/auth/setup/complete",
            (HttpContext http, AccountSetupCompleteBody body) =>
                RunAsync(admission, async () =>
                    await authentication.CompleteSetupAsync(
                        body.ChallengeToken, body.Code, body.NewPassword,
                        http.RequestAborted)
                        ? Results.NoContent() : Denied()));
    }
}
