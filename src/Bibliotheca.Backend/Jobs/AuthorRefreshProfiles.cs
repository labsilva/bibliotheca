using Bibliotheca.Backend.Data;
using Bibliotheca.Backend.Extractors;
using Bibliotheca.Backend.Fetchers;
using Bibliotheca.Backend.Services;
using Microsoft.EntityFrameworkCore;

namespace Bibliotheca.Backend.Jobs;

internal sealed class AuthorRefreshProfiles(ILogger<AuthorRefreshWorker> logger)
{
    public async Task<AuthorRefreshResolution> ResolveAsync(BibliothecaDbContext database, IServiceProvider services,
        Author? author, CancellationToken cancellationToken)
    {
        AuthorProfile? profile = null;
        var biographies = new List<AuthorBiographyCandidate>();
        string? error = author is null ? "The author was deleted." : null;
        if (author is not null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            Exception? profileFailure = null;
            try
            {
                var lookup = services.GetRequiredService<IAuthorProfileLookup>();
                try { profile = await FindProfileAsync(database, lookup, author, timeout.Token); }
                catch (Exception exception) when (!timeout.IsCancellationRequested)
                {
                    profileFailure = exception;
                    logger.LogWarning("API author profile refresh failed for {AuthorId}: {FailureType}", author.AuthorId, exception.GetType().Name);
                }
                var extractors = services.GetServices<IAuthorBiographyLookup>()
                    .OrderBy(extractor => extractor.Refresh.Order).ThenBy(extractor => extractor.Priority)
                    .ThenBy(extractor => extractor.Id, StringComparer.Ordinal);
                var hasBiography = !string.IsNullOrWhiteSpace(author.Biography) ||
                    !string.IsNullOrWhiteSpace(profile?.Biography);
                var foundOptional = false;
                foreach (var extractor in extractors)
                {
                    var policy = extractor.Refresh;
                    if (!policy.RunWithExistingBiography && (hasBiography || foundOptional)) continue;
                    var editions = await database.Books.AsNoTracking()
                        .Where(book => book.Authors!.Any(a => a.AuthorId == author.AuthorId))
                        .OrderBy(book => book.BookId).Select(book => new AuthorBiographyEdition(book.Isbn,
                            database.BookEditionReferences.Where(reference => reference.BookId == book.BookId &&
                                reference.ProviderId == extractor.Id).OrderBy(reference => reference.ExternalId)
                                .Select(reference => reference.ExternalId).FirstOrDefault())).ToArrayAsync(timeout.Token);
                    var prioritized = editions.OrderByDescending(edition => edition.ExternalId is not null)
                        .ThenByDescending(edition => EditionIsbn.Normalize(edition.Isbn) is not null)
                        .Distinct().Take(3).ToArray();
                    var result = await FindBiographyAsync(extractor, author, prioritized, timeout.Token);
                    if (result is null || result.Ambiguous && !policy.ReportAmbiguity) continue;
                    biographies.Add(new(result, policy));
                    hasBiography |= !result.Ambiguous && !string.IsNullOrWhiteSpace(result.Biography);
                    foundOptional |= !policy.RunWithExistingBiography && !result.Ambiguous;
                }
                if (profileFailure is not null && profile is null && biographies.Count == 0)
                    error = "Author profile providers unavailable.";
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not refresh author {AuthorId}", author.AuthorId);
                error = exception is OperationCanceledException ? "Provider request timed out." : "Could not refresh this author.";
            }
        }
        return new(profile, biographies, error);
    }

    private async Task<AuthorBiographyResult?> FindBiographyAsync(IAuthorBiographyLookup? extractor, Author author,
        IReadOnlyList<AuthorBiographyEdition> editions, CancellationToken token)
    {
        if (extractor is null) return null;
        try
        {
            var result = await extractor.FindAsync(author.AuthorName, editions, token);
            logger.LogInformation("Author biography extractor {ExtractorId} for {AuthorId}: {Outcome}",
                extractor.Id, author.AuthorId, result is null ? "no match" : result.Ambiguous ? "ambiguous" : "matched");
            return result;
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            logger.LogWarning("Author biography extractor {ExtractorId} failed for {AuthorId}: {FailureType}",
                extractor.Id, author.AuthorId, exception.GetType().Name);
            return null;
        }
    }

    private async Task<AuthorProfile?> FindProfileAsync(BibliothecaDbContext database, IAuthorProfileLookup lookup,
        Author author, CancellationToken cancellationToken)
    {
        if (author.SourceAuthorKey is { } key)
        {
            var knownProfile = await lookup.FindProfileByReferenceAsync(author.SourceAuthorProviderId, key, author.AuthorName, cancellationToken).WaitAsync(cancellationToken);
            return knownProfile?.SourceAuthorKey == key && (author.SourceAuthorProviderId is null ||
                knownProfile.SourceAuthorProviderId == author.SourceAuthorProviderId) ? knownProfile : null;
        }

        // A legacy profile needs an edition actually linked to this author. Never search by the name alone.
        var providers = lookup.EditionProviderIds.ToArray();
        var books = await database.Books.AsNoTracking().Where(book => book.Authors!.Any(person => person.AuthorId == author.AuthorId))
            .OrderBy(book => book.BookId).Select(book => new
            {
                book.Isbn, book.Title, book.Subtitle,
                References = database.BookEditionReferences.Where(reference => reference.BookId == book.BookId &&
                    providers.Contains(reference.ProviderId)).OrderBy(reference => reference.ProviderId)
                    .ThenBy(reference => reference.ExternalId).Select(reference => new { reference.ProviderId, reference.ExternalId })
                    .ToArray()
            }).ToArrayAsync(cancellationToken);
        var editions = books.Select(book => new
            {
                Isbn = EditionIsbn.Normalize(book.Isbn), book.Title, book.Subtitle,
                Url = book.References.Select(reference => lookup.GetEditionUrl(reference.ProviderId, reference.ExternalId))
                    .FirstOrDefault(url => url is not null)
            }).Where(book => book.Url is not null || book.Isbn is not null)
            .OrderByDescending(book => book.Url is not null).DistinctBy(book => book.Url ?? book.Isbn).Take(3);

        AuthorProfile? found = null;
        Exception? failure = null;
        foreach (var edition in editions)
        {
            try
            {
                var context = new FetchedBook { Isbn = edition.Isbn ?? "", Title = edition.Title, Subtitle = edition.Subtitle,
                    Url = edition.Url ?? "", Authors = [author.AuthorName] };
                var profiles = await lookup.FindProfilesAsync(context, context.Authors, cancellationToken).WaitAsync(cancellationToken);
                if (!profiles.TryGetValue(author.AuthorName, out var candidate) || string.IsNullOrWhiteSpace(candidate.SourceAuthorKey))
                    continue;
                if (found is not null && (found.SourceAuthorProviderId != candidate.SourceAuthorProviderId ||
                    found.SourceAuthorKey != candidate.SourceAuthorKey))
                    return null;
                if (found is null)
                {
                    found = candidate;
                    continue;
                }
                if (string.IsNullOrWhiteSpace(found.PhotoUrl))
                    found = found with { PhotoUrl = candidate.PhotoUrl };
                if (string.IsNullOrWhiteSpace(found.Biography) || string.IsNullOrWhiteSpace(found.BiographySourceUrl))
                    found = found with { Biography = candidate.Biography, BiographySourceUrl = candidate.BiographySourceUrl };
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                failure = exception;
            }
        }

        if (found is null && failure is not null)
            throw new InvalidOperationException("Author profile lookup failed.", failure);
        return found;
    }
}

internal sealed record AuthorBiographyCandidate(AuthorBiographyResult Result, AuthorRefreshSettings Policy);

internal sealed record AuthorRefreshResolution(AuthorProfile? Profile, IReadOnlyList<AuthorBiographyCandidate> Biographies,
    string? Error)
{
    public bool IsAmbiguous => Biographies.Any(candidate => candidate.Result.Ambiguous && candidate.Policy.ReportAmbiguity);

    public bool ApplyTo(Author current)
    {
        var changed = Profile is not null && Profile.ApplyTo(current, refreshBiography: true);
        foreach (var (result, policy) in Biographies)
        {
            if (result.Ambiguous) continue;

            if (string.IsNullOrWhiteSpace(current.PhotoUrl) && !string.IsNullOrWhiteSpace(result.PhotoUrl))
            {
                current.PhotoUrl = result.PhotoUrl;
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(result.Biography) && !string.IsNullOrWhiteSpace(result.SourceUrl) &&
                (string.IsNullOrWhiteSpace(current.Biography) ||
                 policy is { ReplaceShortBiographyUnder: { } length, ReplaceBiographySourceOrigin: { } origin } &&
                    current.Biography.Length < length && result.Biography.Length >= current.Biography.Length * policy.ReplacementLengthMultiplier &&
                    AuthorProfile.MatchesOrigin(current.BiographySourceUrl, origin)))
            {
                current.Biography = result.Biography;
                current.BiographySourceUrl = result.SourceUrl;
                changed = true;
            }
        }
        return changed;
    }
}
