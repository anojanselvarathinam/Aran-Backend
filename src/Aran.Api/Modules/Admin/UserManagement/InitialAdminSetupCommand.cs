using System.ComponentModel.DataAnnotations;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Npgsql;

namespace Aran.Api.Services;

public static class InitialAdminSetupCommand
{
    public static async Task<int> RunAsync(AranDbContext db, PasswordHashingService passwordHasher,
        IAuditLogWriter audit, TimeProvider clock, string connectionString,
        CancellationToken cancellationToken = default)
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Admin setup requires an interactive terminal so passwords can be hidden.");
            return 2;
        }

        var target = new NpgsqlConnectionStringBuilder(connectionString);
        Console.WriteLine("Initial Admin account setup");
        Console.WriteLine($"Target database: {target.Host} / {target.Database}");
        Console.Write("Display name: ");
        var displayName = Console.ReadLine()?.Trim() ?? string.Empty;
        Console.Write("Username: ");
        var username = Console.ReadLine()?.Trim() ?? string.Empty;
        Console.Write("Email: ");
        var email = Console.ReadLine()?.Trim() ?? string.Empty;
        Console.Write("Password: ");
        var password = ReadHiddenPassword();
        Console.WriteLine();
        Console.Write("Confirm password: ");
        var confirmation = ReadHiddenPassword();
        Console.WriteLine();

        try
        {
            AdminProvisioningService.ValidatePasswordConfirmation(password, confirmation);
            AdminProvisioningService.ValidateUsername(username);
        }
        catch (ValidationException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }

        try
        {
            var validation = new System.ComponentModel.DataAnnotations.ValidationContext(
                new Aran.Api.DTOs.Authentication.RegisterRequest
                { DisplayName = displayName, Email = email, Password = password, Role = "admin" });
            System.ComponentModel.DataAnnotations.Validator.ValidateObject(validation.ObjectInstance, validation,
                validateAllProperties: true);
        }
        catch (ValidationException)
        {
            Console.Error.WriteLine("Invalid display name, email, or password. Use a valid email, a display name up to 100 characters, and a password of 12 to 128 characters.");
            return 2;
        }

        Console.Write("Type CREATE ADMIN to write this account to the displayed database: ");
        if (!string.Equals(Console.ReadLine(), "CREATE ADMIN", StringComparison.Ordinal))
        {
            Console.WriteLine("Setup cancelled.");
            return 1;
        }

        try
        {
            var result = await new AdminProvisioningService(db, passwordHasher, audit, clock)
                .CreateAsync(displayName, username, email, password, cancellationToken);
            switch (result)
            {
                case AdminProvisioningResult.Created:
                    Console.WriteLine("Admin account created successfully. Sign in through POST /api/auth/login.");
                    return 0;
                case AdminProvisioningResult.MaximumReached:
                    Console.Error.WriteLine(AdminProvisioningService.MaximumReachedMessage);
                    return 1;
                case AdminProvisioningResult.ExistingDataConflict:
                    Console.Error.WriteLine("The database already contains more than two Admin assignments. No accounts were changed; review existing data before provisioning.");
                    return 1;
                case AdminProvisioningResult.DuplicateEmail:
                    Console.Error.WriteLine("An account already uses that email. No existing account or role was changed.");
                    return 1;
                case AdminProvisioningResult.DuplicateUsername:
                    Console.Error.WriteLine("An account already uses that username. No existing account or role was changed.");
                    return 1;
                case AdminProvisioningResult.AdminRoleUnavailable:
                    Console.Error.WriteLine("The existing shared Admin role is unavailable. Apply the approved database migrations and seed data first.");
                    return 1;
                default:
                    Console.Error.WriteLine("Admin setup could not be completed.");
                    return 1;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("Admin setup cancelled.");
            return 1;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Admin setup could not be completed. No credentials or database details were written to the log.");
            return 1;
        }
        finally
        {
            password = string.Empty;
            confirmation = string.Empty;
        }
    }

    private static string ReadHiddenPassword()
    {
        var value = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (value.Length > 0) { value.Length--; Console.Write("\b \b"); }
                continue;
            }
            if (!char.IsControl(key.KeyChar) && value.Length < 128)
            {
                value.Append(key.KeyChar);
                Console.Write('*');
            }
        }
        var result = value.ToString();
        value.Clear();
        return result;
    }
}
