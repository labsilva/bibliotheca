using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Bibliotheca.Backend.Fetchers;

namespace Bibliotheca.Backend.Services;

internal static partial class LegacyWookSnapshot
{
    private const string AuthorsSelector = ".authors, .author, .product-author, [itemprop='author'], [class*='product-author']";
    private const string IllustratorsSelector = "[itemprop='illustrator'], [data-role='illustrator' i], .illustrator";
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-PT");

    internal static FetchedBook ParseSavedProduct(string url, string content)
    {
        var document = new HtmlParser().ParseDocument(content);
        if (WookSource.Matches(url) && new Uri(url).AbsolutePath.TrimEnd('/') is "/pesquisa" or "/en/pesquisa")
        {
            if (EmptyResultsPattern().IsMatch(document.Body?.TextContent ?? ""))
                return new FetchedBook { Success = false, Url = url };
            throw new InvalidDataException("A saved Wook import requires a product page.");
        }

        var detail = ReadProduct(document);
        var book = new FetchedBook
        {
            Title = detail.Title,
            Subtitle = detail.Subtitle!,
            Isbn = detail.Isbn ?? "",
            Authors = detail.Authors,
            HasStructuredAuthors = detail.HasStructuredAuthors,
            PublishedBy = detail.Publisher!,
            PublishedOn = detail.PublishedOn,
            Url = url,
            Success = detail.Isbn is not null
        };
        book.Metadata.AddNonNull(FetchedBook.FetchedBookMetadataCollection, detail.Collection);
        book.Metadata.AddNonNull(FetchedBook.FetchedBookMetadataTotalPages, detail.Pages);
        book.Metadata.AddNonNull(FetchedBook.FetchedBookMetadataLanguage, detail.Language);
        book.Metadata.AddNonNull(FetchedBook.FetchedBookMetadataSynopsis, detail.Synopsis);
        book.Metadata.AddNonNull(FetchedBook.FetchedBookMetadataGenres, detail.Genres);
        return book;
    }

    private static SnapshotMetadata ReadProduct(IDocument document)
    {
        var table = document.QuerySelector("table:has(caption p.font-medium)") ??
            document.QuerySelector("table:has(caption p.authors)") ??
            document.QuerySelector("table:has(tr td:first-child:contains('ISBN'))");
        var caption = table?.QuerySelector("caption");
        var title = Value(caption, "p.font-medium, [itemprop='name']") ??
            Value(document, "h1.product-title, h1[itemprop='name'], h1");
        // A heading by itself also occurs on Wook challenge and error pages.
        if (title is null || (table is null && document.QuerySelector("#synopsis-toggle-collapse, [itemtype$='/Book']") is null))
            throw new InvalidDataException("Wook product metadata could not be recognized.");

        var classification = TableValue(table, "classificação temática", "classificação");
        var classificationParts = classification?.Split('>', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var (authors, hasStructuredAuthors) = ReadAuthors(caption?.QuerySelector(AuthorsSelector) is null ? document : caption);
        return new SnapshotMetadata(
            title,
            Value(caption, ".subtitle") ?? Value(document, ".product-subtitle"),
            authors,
            TableValue(table, "isbn") ?? Value(document, "[itemprop='isbn']", "book:isbn"),
            TableValue(table, "idioma", "língua") ?? Value(document, "[itemprop='inLanguage']"),
            TableValue(table, "editor", "editora") ?? Value(document, "[itemprop='publisher']"),
            ReadDate(TableValue(table, "data de lançamento", "lançamento") ?? Value(document, "[itemprop='datePublished']")),
            TableValue(table, "coleção"),
            TableValue(table, "páginas"),
            Value(document, "#synopsis-toggle-collapse, [itemprop='description']"),
            classificationParts is { Length: > 0 } ? [classificationParts[^1]] : null, hasStructuredAuthors);
    }

    private static string? TableValue(IElement? table, params string[] labels)
    {
        foreach (var row in table?.QuerySelectorAll("tr").AsEnumerable() ?? [])
        {
            var cells = row.Children;
            if (cells.Length >= 2 && Clean(cells[0].TextContent)?.TrimEnd(':') is { } label &&
                labels.Contains(label, StringComparer.OrdinalIgnoreCase))
                return Clean(cells[1].TextContent);
        }
        return null;
    }

    private static (string[] Authors, bool IsStructured) ReadAuthors(IParentNode root)
    {
        var bylines = root.QuerySelectorAll(AuthorsSelector)
            .Where(element => element.ParentElement?.Closest(AuthorsSelector) is null &&
                element.Closest(IllustratorsSelector) is null)
            .Select(ReadByline).ToArray();
        return (bylines.SelectMany(byline => byline.Authors).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            bylines.Length > 0 && bylines.All(byline => byline.IsStructured));
    }

    private static (IEnumerable<string> Authors, bool IsStructured) ReadByline(IElement element)
    {
        var segments = ReadBylineSegments(element).ToArray();
        var byline = string.Concat(segments.Select(segment => segment.Text));
        var annotation = WookSource.IllustrationCredit().Match(byline);
        var endOfAuthors = annotation.Success ? annotation.Index : byline.Length;
        var offset = 0;
        var linkedAuthors = new List<string>();
        foreach (var (segmentText, isAuthor) in segments)
        {
            if (offset >= endOfAuthors)
                break;
            if (isAuthor && Clean(segmentText) is { } name)
                linkedAuthors.Add(name);
            offset += segmentText.Length;
        }
        if (linkedAuthors.Count > 0)
            return (linkedAuthors, true);
        var text = Clean(byline[..endOfAuthors]) ?? Clean(element.GetAttribute("content"));
        if (text is null)
            return ([], false);
        if (text.StartsWith("de ", StringComparison.OrdinalIgnoreCase))
            text = text[3..];
        var names = text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return (names.SelectMany(name =>
        {
            var conjunction = name.Split(" e ", StringSplitOptions.TrimEntries);
            return conjunction.All(part => part.Contains(' ')) ? conjunction : [name];
        }), false);
    }

    private static IEnumerable<(string Text, bool IsAuthor)> ReadBylineSegments(INode node)
    {
        if (node is IElement element)
        {
            if (element.Matches(IllustratorsSelector))
                yield break;
            if (element.Matches("a[href*='/autor/']"))
            {
                yield return (element.TextContent, true);
                yield break;
            }
        }
        if (node is IText text)
            yield return (text.Data, false);
        foreach (var child in node.ChildNodes)
            foreach (var segment in ReadBylineSegments(child))
                yield return segment;
    }

    private static string? Value(IParentNode? parent, string selector, string? metaProperty = null)
    {
        if (metaProperty is not null && parent?.QuerySelector($"meta[property='{metaProperty}']") is { } meta &&
            Clean(meta.GetAttribute("content")) is { } metaValue)
            return metaValue;
        var element = parent?.QuerySelector(selector);
        return element is null ? null : Clean(element.GetAttribute("content")) ?? Clean(element.GetAttribute("datetime")) ??
            Clean(element.GetAttribute("data-isbn")) ?? Clean(element.GetAttribute("src")) ?? Clean(element.TextContent);
    }

    private static DateTime? ReadDate(string? value)
    {
        if (value is null)
            return null;
        value = value.Replace(" de ", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("marco", "março", StringComparison.OrdinalIgnoreCase).Trim();
        if (DateTime.TryParseExact(value, ["d MMMM yyyy", "MMMM yyyy", "yyyy-MM-dd", "dd/MM/yyyy", "yyyy-MM"],
            Portuguese, DateTimeStyles.AllowWhiteSpaces, out var date))
            return date;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var year) &&
            year is >= 1 and <= 9999 ? new DateTime(year, 1, 1) : null;
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : WhitespacePattern().Replace(value.Replace("\\n", ""), " ").Trim();

    [GeneratedRegex(@"não\s+foram\s+encontrados\s+resultados|não\s+encontrámos\s+resultados|não\s+encontrou\s+o\s+que\s+procura\?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmptyResultsPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();

    private sealed record SnapshotMetadata(string Title, string? Subtitle, string[] Authors, string? Isbn, string? Language,
        string? Publisher, DateTime? PublishedOn, string? Collection, string? Pages, string? Synopsis,
        string[]? Genres, bool HasStructuredAuthors);
}
