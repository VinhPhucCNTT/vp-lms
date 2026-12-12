using System.Text;
using Backend.Api.Core.Validators;
using Backend.Persistence.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Backend.Api.Services.Users;

internal static class InitialAdminCommand
{
    internal static async Task<int> RunAsync(IConfiguration configuration, IDbContextFactory<AppDbContext> factory)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if (string.IsNullOrWhiteSpace(connection) || connection != configuration.GetConnectionString("DefaultConnection"))
            return Fail(2, "Set ConnectionStrings__DefaultConnection explicitly for the intended migrated database.");
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return Fail(2, "Administrator provisioning requires an interactive console.");

        try
        {
            var target = new NpgsqlConnectionStringBuilder(connection);
            if (string.IsNullOrWhiteSpace(target.Host) || string.IsNullOrWhiteSpace(target.Database) ||
                target.Host.Any(char.IsControl) || target.Database.Any(char.IsControl))
                return Fail(2, "Configure an explicit database host and database name.");

            Console.WriteLine($"Database target: {target.Host}:{target.Port} / {target.Database}");
            Console.Write("Type PROVISION to confirm this database: ");
            if (Console.ReadLine() != "PROVISION")
                return Fail(2, "Provisioning cancelled.");

            Console.Write("Administrator email: ");
            var email = Console.ReadLine();
            Console.Write("First name: ");
            var firstName = Console.ReadLine();
            Console.Write("Last name: ");
            var lastName = Console.ReadLine();
            var password = ReadPassword("Password: ");
            if (password is null)
                return Fail(2, "Provisioning cancelled or password input exceeded the limit.");
            if (password != ReadPassword("Confirm password: "))
                return Fail(2, "Password confirmation did not match.");

            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler cancel = (_, args) =>
            {
                args.Cancel = true;
                cancellation.Cancel();
            };
            Console.CancelKeyPress += cancel;
            try
            {
                var result = await AccountProvisioning.CreateInitialAdminAsync(
                    factory, new AccountCredentials(email, firstName, lastName, password), cancellation.Token);
                if (!result.IsSuccess)
                    return Fail(2, result.Error!.Message);

                Console.WriteLine("Initial administrator created.");
                return 0;
            }
            finally
            {
                Console.CancelKeyPress -= cancel;
            }
        }
        catch (Exception)
        {
            // A lost commit reply can leave the outcome unconfirmed. Never print connection or database exceptions.
            return Fail(1, "Could not confirm administrator provisioning. Verify the target configuration and database state before retrying.");
        }
    }

    private static string? ReadPassword(string label)
    {
        Console.Write(label);
        var password = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            switch (key.Key)
            {
                case ConsoleKey.Enter:
                    Console.WriteLine();
                    return password.ToString();
                case ConsoleKey.Escape:
                    Console.WriteLine();
                    return null;
                case ConsoleKey.Backspace:
                    if (password.Length > 0)
                    {
                        password.Length--;
                        Console.Write("\b \b");
                    }
                    break;
                default:
                    if (key.KeyChar == '\0')
                        break;
                    if (password.Length == 256)
                    {
                        Console.WriteLine();
                        return null;
                    }
                    password.Append(key.KeyChar);
                    Console.Write('*');
                    break;
            }
        }
    }

    private static int Fail(int code, string message)
    {
        Console.Error.WriteLine(message);
        return code;
    }
}
