using System.Security.Cryptography;
using System.Text;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Api;

internal static class LocalAccountProvisioningCommand
{
    private static string Prompt(string label)
    {
        Console.Write(label+": ");

        var value = Console.ReadLine();

        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException(
                "Required operator input missing.");

        return value.Trim();
    }

    private static string ReadSecret(string label)
    {
        Console.Write(label+": ");

        var value = new StringBuilder();

        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept:true);

                if (key.Key == ConsoleKey.Enter)
                    break;

                if (key.Key == ConsoleKey.Backspace)
                {
                    if (value.Length>0)
                        value.Length--;

                    continue;
                }

                if (!char.IsControl(key.KeyChar))
                {
                    if (value.Length >= 1024)
                        throw new InvalidOperationException(
                            "Secret input too long.");

                    value.Append(key.KeyChar);
                }
            }

            return value.ToString();
        }
        finally
        {
            for (var i=0;i<value.Length;i++)
                value[i]='\0';

            value.Clear();
            Console.WriteLine();
        }
    }

    private static string Base32(
        ReadOnlySpan<byte> input)
    {
        const string alphabet =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        var result = new StringBuilder();

        uint buffer=0;
        var bits=0;

        foreach (var value in input)
        {
            buffer=(buffer<<8)|value;
            bits+=8;

            while (bits>=5)
            {
                bits-=5;

                result.Append(
                    alphabet[(int)((buffer>>bits)&31)]);
            }
        }

        if (bits>0)
            result.Append(
                alphabet[(int)((buffer<<(5-bits))&31)]);

        return result.ToString();
    }

    public static async Task RunAsync()
    {
        if (Console.IsInputRedirected ||
            Console.IsOutputRedirected ||
            Console.IsErrorRedirected)
        {
            throw new InvalidOperationException(
                "An interactive private operator terminal is required.");
        }

        Console.WriteLine(
            "EISC offline account provisioning");

        Console.WriteLine(
            "Do not run in a recorded terminal or transcription session.");

        Console.WriteLine(
            "This command does not create case assignments.");

        var mode = Prompt("Mode (create or enroll)");

        if (mode is not ("create" or "enroll"))
            throw new ArgumentException(
                "Invalid provisioning mode.");

        var agency = Prompt("Agency ID");
        var actor = Prompt("Account ID");
        var username = Prompt("Username");

        var role = mode=="create"
            ? Prompt(
                "Role (admin/coordinator/evaluator/supervisor/biller/privacy_lead)")
            : null;

        var host = Prompt(
            "Local database host (localhost/127.0.0.1/db)");

        if (host is not ("localhost" or "127.0.0.1" or "db"))
            throw new ArgumentException(
                "Unsupported database host.");

        if (!int.TryParse(
            Prompt("Database port"),out var port)
            || port<1 || port>65535)
        {
            throw new ArgumentException(
                "Invalid database port.");
        }

        var database = Prompt("Database name");
        var dbUser = Prompt("Offline database operator");
        var dbPassword = ReadSecret("Database password");

        var keyPath = Prompt(
            "Absolute path of protected 32-byte TOTP key file");

        if (!Path.IsPathFullyQualified(keyPath))
            throw new ArgumentException(
                "An absolute key path is required.");

        if (new FileInfo(keyPath).Length != 32)
            throw new ArgumentException(
                "Invalid authentication key file.");

        if (!OperatingSystem.IsWindows())
        {
            var permissions = File.GetUnixFileMode(keyPath);

            const UnixFileMode shared =
                UnixFileMode.GroupRead |
                UnixFileMode.GroupWrite |
                UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead |
                UnixFileMode.OtherWrite |
                UnixFileMode.OtherExecute;

            if ((permissions & shared)!=0)
                throw new UnauthorizedAccessException(
                    "Authentication key permissions are too broad.");
        }

        var key = await File.ReadAllBytesAsync(keyPath);
        var secret = LocalCredentialCrypto.NewTotpSecret();

        try
        {
            var password = ReadSecret("New account password");
            var confirmation = ReadSecret("Confirm account password");

            if (password.Length<15 ||
                !string.Equals(
                    password,confirmation,StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Passwords must match and contain at least 15 characters.");
            }

            Console.WriteLine();
            Console.WriteLine(
                "Enter this secret in your authenticator application:");

            Console.WriteLine(Base32(secret));

            Console.WriteLine(
                "TOTP: SHA-1, 6 digits, 30-second period.");

            Console.WriteLine(
                "Do not retain this secret in logs or source files.");

            var code = ReadSecret("Authenticator verification code");

            if (LocalCredentialCrypto.MatchTotp(
                secret,code,DateTimeOffset.UtcNow) is null)
            {
                throw new UnauthorizedAccessException(
                    "Authenticator enrollment verification failed.");
            }

            var expected = mode=="create"
                ? "CREATE "+actor
                : "REENROLL "+actor;

            Console.WriteLine(
                "Enrollment activates the account and invalidates old credentials.");

            if (!string.Equals(
                Prompt("Type "+expected+" to confirm"),
                expected,StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Operator confirmation did not match.");
            }

            var connection =
                new NpgsqlConnectionStringBuilder
                {
                    Host=host,
                    Port=port,
                    Database=database,
                    Username=dbUser,
                    Password=dbPassword,
                    Pooling=false,
                    IncludeErrorDetail=false,
                    Timeout=10,
                    CommandTimeout=30
                };

            await LocalAccountProvisioner.ProvisionAsync(
                connection.ConnectionString,
                agency,actor,username,role,
                password,secret,key);

            Console.WriteLine(
                "LOCAL_ACCOUNT_PROVISIONED");

            Console.WriteLine(
                "No clinical or financial assignment was granted.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
