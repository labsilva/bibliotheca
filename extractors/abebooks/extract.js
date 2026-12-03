async function noMatch(host, reason) {
    await host.report?.(reason);
    return null;
}

function text(value) {
    return typeof value === "string" && value.trim() ? value.trim() : undefined;
}

function name(value) {
    return text(value) ?? text(value?.name);
}

async function extract(host, operation, isbn) {
    const url = "https://www.abebooks.com/products/isbn/" + isbn;
    if (!await host.goto(url)) return noMatch(host, "page_unavailable");

    const [schema] = await host.text("script#plp-schema-item[type='application/ld+json']");
    if (!schema) return noMatch(host, "metadata_missing");

    let book;
    try {
        book = JSON.parse(schema);
    } catch {
        return noMatch(host, "metadata_missing");
    }

    const title = text(book?.name);
    if (book?.["@type"] !== "Book") return noMatch(host, "metadata_missing");
    if (String(book.isbn ?? "").replace(/[- ]/g, "") !== isbn) return noMatch(host, "edition_not_verified");
    if (!title) return noMatch(host, "title_missing");

    if (operation === "cover") {
        const image = text(book.image) ?? text(book.image?.url);
        if (!image || /\/no-book-image\./i.test(image) || !await host.downloadImage(image, "navigate")) {
            return noMatch(host, "cover_missing");
        }
    }

    const authors = Array.isArray(book.author) ? book.author : [book.author];
    const date = text(book.datePublished);
    const pages = Number(book.numberOfPages);
    return {
        isbn,
        title,
        authors: authors.map(name).filter(Boolean),
        publisher: name(book.publisher),
        publishedOn: /^\d{4}-\d{2}-\d{2}$/.test(date ?? "") ? date : undefined,
        synopsis: text(book.description),
        language: text(book.inLanguage),
        pages: Number.isSafeInteger(pages) && pages > 0 ? pages : undefined
    };
}
