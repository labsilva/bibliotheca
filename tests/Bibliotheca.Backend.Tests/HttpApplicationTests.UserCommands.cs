using Bibliotheca.Backend.Commands;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bibliotheca.Backend.Tests;

public sealed partial class HttpApplicationTests
{
    [Fact]
    public async Task UserCommandsBootstrapOnceAndResetRevokesBrowserSession()
    {
        var directory = Directory.CreateTempSubdirectory("bibliotheca-user-tools-");
        try
        {
            await using var factory = CreateFactory(directory);
            using var browser = CreateClient(factory);
            using var api = CreateApiClient(factory, browser);
            var account = new UserRegistrationServiceArgs("", "alice", "Alice Reader", "alice@example.invalid",
                "private test password");
            using (var scope = factory.Services.CreateScope())
            {
                var registration = scope.ServiceProvider.GetRequiredService<UserRegistrationService>();
                Assert.True((await registration.CreateFromConsoleAsync(account, firstOnly: true, default)).Success);
                Assert.False((await registration.CreateFromConsoleAsync(account with { Username = "bob" }, firstOnly: true, default)).Success);
                Assert.False((await registration.CreateFromConsoleAsync(account, firstOnly: false, default)).Success);
                var db = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
                Assert.Equal("Favorites", (await db.Shelves.SingleAsync()).ShelveName);
            }

            await LoginAsync(browser, "alice");
            var tokens = await GetTokensAsync(browser, api);
            const string replacement = "replacement test password";
            using (var scope = factory.Services.CreateScope())
            {
                await UserCommand.ResetPasswordAsync(scope.ServiceProvider, "alice", replacement);
                var db = scope.ServiceProvider.GetRequiredService<BibliothecaDbContext>();
                var user = await db.Users.SingleAsync();
                var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
                Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(user, user.Password, replacement));
                Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, user.Password, account.Password));
            }

            await AssertBrowserSessionRevokedAsync(api, tokens);
            using var authorize = await browser.GetAsync(CreateBrowserAuthorizationPath());
            Assert.Equal("/account/login", new Uri(browser.BaseAddress!, authorize.Headers.Location!).AbsolutePath);
        }
        finally { directory.Delete(recursive: true); }
    }
}
