const volumes = "https://www.googleapis.com/books/v1/volumes";

async function extract(host, operation, input) {
    if (operation === "editionResolve" && !/^[\w-]{1,128}$/.test(input.externalId)) return [];
    const query = [`intitle:"${(input.title ?? "").replace(/"/g, " ")}"`,
        input.author && `inauthor:"${input.author.replace(/"/g, " ")}"`].filter(Boolean).join(" ");
    const url = operation === "editionResolve" ? volumes + "/" + input.externalId :
        volumes + "?q=" + encodeURIComponent(query) + "&maxResults=" + Math.min(40, input.limit) +
        "&printType=books&projection=full";
    const { status, body } = await host.http(url);
    if (status === 404) return [];
    if (status !== 200) return await host.fail(status);
    const rows = operation === "editionResolve" ? (body?.id === input.externalId ? [body] : []) : body?.items ?? [];
    const results = [];
    for (const { id, volumeInfo: info } of rows) {
        if (!/^[\w-]{1,128}$/.test(id ?? "") || !info?.title?.trim()) continue;
        let isbn;
        for (const type of ["ISBN_13", "ISBN_10"]) {
            for (const value of info.industryIdentifiers ?? []) {
                if (value.type === type) isbn ??= await host.isbn(value.identifier);
            }
        }
        const authors = [...new Map((info.authors ?? []).map(name => name.trim()).filter(Boolean)
            .map(name => [name.toLowerCase(), name])).values()];
        results.push({
            externalId: id, title: info.title, author: authors.join(", ") || null, isbn,
            language: info.language, publisher: info.publisher,
            year: /^\d{4}/.test(info.publishedDate ?? "") ? Number(info.publishedDate.slice(0, 4)) : null,
            coverUrl: info.imageLinks?.thumbnail ?? info.imageLinks?.smallThumbnail,
            sourceUrl: "https://books.google.com/books?id=" + id, details: { authors }
        });
        if (results.length === input.limit) break;
    }
    return results;
}
