using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Initialization;
using Bibliotheca.Backend.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using System.Data;
using System.Net.Mail;

namespace Bibliotheca.Backend.Commands;

internal static class UserCommand
{
    private const string Usage = """
        Usage: users create [--first-only]
               users reset-password
        Run from the backend directory against an initialized database, in an interactive terminal.
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (args is not (["create"] or ["create", "--first-only"] or ["reset-password"]) || Console.IsInputRedirected)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        try
        {
            var builder = WebApplication.CreateBuilder([]);
            builder.Logging.ClearProviders();
            var connectionString = builder.Configuration.GetConnectionString("SQLiteDefault")
                ?? throw new InvalidOperationException("The SQLite connection is not configured.");
            PrivateStorageValidation.Validate(builder.Environment, connectionString);
            var connection = new SqliteConnectionStringBuilder(connectionString) { Mode = SqliteOpenMode.ReadWrite };
            builder.Services.AddDbContext<BibliothecaDbContext>(options =>
                options.UseSqlite(connection.ToString()).AddInterceptors(new DiacriticsInterceptor()));
            builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
            builder.Services.AddScoped<UserRegistrationService>();
            builder.Services.AddOpenIddict().AddCore(options =>
                options.UseEntityFrameworkCore().UseDbContext<BibliothecaDbContext>());

            await using var app = builder.Build();
            await using var scope = app.Services.CreateAsyncScope();
            return args[0] == "create"
                ? await CreateAsync(scope.ServiceProvider, args.Length == 2)
                : await ResetAsync(scope.ServiceProvider);
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException)
        {
            Console.Error.WriteLine("The database operation failed. Confirm the API initialized the database and that it is writable.");
            return 1;
        }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static async Task<int> CreateAsync(IServiceProvider services, bool firstOnly)
    {
        var db = services.GetRequiredService<BibliothecaDbContext>();
        if (firstOnly && await db.Users.AnyAsync())
            throw new InvalidOperationException("The database already contains users.");

        var username = ReadRequired("Username");
        var name = ReadRequired("Display name");
        var email = ReadRequired("Email");
        if (!MailAddress.TryCreate(email, out var address) || address.Address != email)
            throw new InvalidOperationException("Enter a valid email address.");

        var args = new UserRegistrationServiceArgs("", username, name, email, ReadPassword());
        var registration = services.GetRequiredService<UserRegistrationService>();
        var result = await registration.CreateFromConsoleAsync(args, firstOnly, default);
        if (!result.Success) throw new InvalidOperationException(result.ErrorMessage);

        var id = await db.Users.Where(user => user.Name == username).Select(user => user.Id).SingleAsync();
        Console.WriteLine($"Created {username} (user ID {id}).");
        if (firstOnly)
            Console.WriteLine("Remove Authentication:BootstrapCode and use this ID when assigning roles in appsettings.json.");
        return 0;
    }

    private static async Task<int> ResetAsync(IServiceProvider services)
    {
        var username = ReadRequired("Username");
        var db = services.GetRequiredService<BibliothecaDbContext>();
        if (!await db.Users.AnyAsync(user => user.Name == username))
            throw new InvalidOperationException("No user has that username.");

        await ResetPasswordAsync(services, username, ReadPassword());
        Console.WriteLine($"Reset the password and revoked renewable sessions for {username}.");
        return 0;
    }

    internal static async Task ResetPasswordAsync(IServiceProvider services, string username, string password)
    {
        var db = services.GetRequiredService<BibliothecaDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var user = await db.Users.AsTracking().SingleAsync(user => user.Name == username);
        user.Password = services.GetRequiredService<IPasswordHasher<User>>().HashPassword(user, password);
        await db.SaveChangesAsync();
        await services.GetRequiredService<IOpenIddictAuthorizationManager>().RevokeBySubjectAsync(username);
        await services.GetRequiredService<IOpenIddictTokenManager>().RevokeBySubjectAsync(username);
        await transaction.CommitAsync();
    }

    private static string ReadRequired(string label)
    {
        Console.Write($"{label}: ");
        var value = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 254 || value.Any(char.IsControl))
            throw new InvalidOperationException($"Enter a valid value for {label}.");
        return value;
    }

    private static string ReadPassword()
    {
        var password = ReadSecret("New password");
        if (password.Length < 12)
            throw new InvalidOperationException("Use at least 12 characters.");
        if (password != ReadSecret("Confirm password"))
            throw new InvalidOperationException("Passwords do not match.");
        return password;
    }

    private static string ReadSecret(string label)
    {
        Console.Write($"{label}: ");
        var value = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace && value.Length > 0) value.Length--;
            if (!char.IsControl(key.KeyChar))
            {
                if (value.Length >= 1024) throw new InvalidOperationException("The password is too long.");
                value.Append(key.KeyChar);
            }
        }
        Console.WriteLine();
        return value.ToString();
    }
}
