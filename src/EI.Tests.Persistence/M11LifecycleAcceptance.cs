using System.Diagnostics;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM11LifecycleAcceptanceAsync(NpgsqlConnection admin, string password)
    {
        Check(await True(admin, "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL"), "Migration history is missing.");
        Check(await Count(admin, "SELECT count(*) FROM \"__EFMigrationsHistory\"") > 0, "No migrations were recorded.");
        Check(await True(admin, "SELECT EXISTS (SELECT 1 FROM synthetic_fixture WHERE id='DEMO-001')"), "DEMO-001 is missing before reset.");

        var root = Directory.GetParent(AppContext.BaseDirectory)!.Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
        var script = Path.Combine(root, "deploy", "windows-native", "Reset-EiscRuntime.ps1");
        var backupRoot = Path.Combine(Path.GetTempPath(), "eisc-m11-backups-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backupRoot);
        try
        {
            // PostgreSQL cannot drop a database while this acceptance
            // connection is still attached to it.
            await admin.CloseAsync();
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute=false, RedirectStandardOutput=true, RedirectStandardError=true };
            psi.ArgumentList.Add("-NoProfile"); psi.ArgumentList.Add("-File"); psi.ArgumentList.Add(script);
            psi.ArgumentList.Add("-AdminPassword"); psi.ArgumentList.Add(password); psi.ArgumentList.Add("-RuntimePassword"); psi.ArgumentList.Add(password);
            psi.ArgumentList.Add("-Database"); psi.ArgumentList.Add(Environment.GetEnvironmentVariable("EISC_ACCEPTANCE_DATABASE")!);
            psi.ArgumentList.Add("-Confirmation"); psi.ArgumentList.Add("RESET-DISPOSABLE-DATABASE"); psi.ArgumentList.Add("-BackupRoot"); psi.ArgumentList.Add(backupRoot); psi.ArgumentList.Add("-DisposableOnly");
            using var process = Process.Start(psi)!;
            var output = await process.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0 && output.Contains("WINDOWS_NATIVE_RESET_PASS", StringComparison.Ordinal),
                "Disposable reset did not complete: " + (error.Length > 1000 ? error[..1000] : error));
            Check(!error.Contains(password, StringComparison.Ordinal), "Lifecycle output leaked a credential.");
        }
        finally { if (Directory.Exists(backupRoot)) Directory.Delete(backupRoot, true); }

        await using var rebuilt = new NpgsqlConnection(Connection("postgres", password));
        await rebuilt.OpenAsync();
        Check(await True(rebuilt, "SELECT EXISTS (SELECT 1 FROM synthetic_fixture WHERE id='DEMO-001')"), "DEMO-001 reseed failed.");
        Check(await True(rebuilt, "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL AND count(*) > 0 FROM \"__EFMigrationsHistory\""), "Rebuilt migration history is missing.");
        Console.WriteLine("M11_DATABASE_LIFECYCLE_ACCEPTANCE_PASS");
    }
}
