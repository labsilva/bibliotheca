using System.Net;
using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Extractors;
using Bibliotheca.Backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;

namespace Bibliotheca.Backend.Tests;

public class ExtractorArchitectureTests
{
    [Fact]
    public async Task MigrationQualifiesOnlyKnownOpenLibraryKeys()
    {
        var options = new DbContextOptionsBuilder<BibliothecaDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        await using var database = new BibliothecaDbContext(options);
        await database.Database.OpenConnectionAsync();
        await database.GetService<IMigrator>().MigrateAsync("20261122180000_AuthorDuplicateReview");
        await database.Database.ExecuteSqlRawAsync("""
            INSERT INTO Authors (AuthorName, AuthorSearch, SourceAuthorKey)
            VALUES ('Known', 'known', '/authors/OL12A'),
                   ('Unknown', 'unknown', '/authors/OL12nA'),
                   ('Empty', 'empty', NULL)
            """);

        await database.Database.MigrateAsync();

        var authors = await database.Authors.AsNoTracking().ToDictionaryAsync(author => author.AuthorSearch);
        Assert.Equal("openLibrary", authors["known"].SourceAuthorProviderId);
        Assert.Equal("/authors/OL12A", authors["known"].SourceAuthorKey);
        Assert.Null(authors["unknown"].SourceAuthorProviderId);
        Assert.Equal("/authors/OL12nA", authors["unknown"].SourceAuthorKey);
        Assert.Null(authors["empty"].SourceAuthorProviderId);
    }

    [Fact]
    public void QualifiedAuthorIdentityRejectsSameKeyFromAnotherProvider()
    {
        var author = new Author { SourceAuthorKey = "123" };
        var profile = new AuthorProfile("123", null, null, null) { SourceAuthorProviderId = "first" };
        Assert.True(profile.ApplyTo(author));
        Assert.Equal("first", author.SourceAuthorProviderId);

        var conflicting = profile with { SourceAuthorProviderId = "second", PhotoUrl = "https://example.org/photo" };
        Assert.False(conflicting.ApplyTo(author));
        Assert.Null(author.PhotoUrl);
    }

    [Fact]
    public async Task RequestBudgetCountsRedirectsBeforeSendingThem()
    {
        using var policy = new ExtractorExecutionPolicy(new ConfigurationBuilder().Build());
        using var handler = new RedirectHandler();
        using var client = new HttpClient(handler);
        var url = new Uri("https://example.org/start");

        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractorTransport.SendAsync(
            client, url, ["https://example.org"], policy.ResponseBytes, HttpMethod.Get, null, null,
            default, requestGate: policy.RequestGate("test", 1)));

        Assert.Equal(1, handler.Requests);
    }

    [Theory]
    [InlineData(null, 15)]
    [InlineData("30", 30)]
    [InlineData("60", 60)]
    [InlineData("120", 120)]
    [InlineData("121", null)]
    public void BrowserTimeoutKeepsItsDefaultAndAcceptsUpToTwoMinutes(string? value, int? expected)
    {
        var settings = new Dictionary<string, string?>();
        if (value is not null) settings["BrowserTimeoutSeconds"] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        if (expected is null)
        {
            Assert.Throws<InvalidDataException>(() => new ExtractorExecutionPolicy(configuration));
            return;
        }
        using var policy = new ExtractorExecutionPolicy(configuration);
        Assert.Equal(TimeSpan.FromSeconds(expected.Value), policy.BrowserTimeout);
    }

    [Fact]
    public async Task SharedExecutionLimitAppliesAcrossCallers()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConcurrentExecutions"] = "1"
        }).Build();
        using var policy = new ExtractorExecutionPolicy(configuration);
        using var lease = await policy.EnterExecutionAsync(default);
        using var cancellation = new CancellationTokenSource();
        var waiting = policy.EnterExecutionAsync(cancellation.Token);
        Assert.False(waiting.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.AsTask());
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers = { Location = new Uri("/next", UriKind.Relative) }
            });
        }
    }
}
