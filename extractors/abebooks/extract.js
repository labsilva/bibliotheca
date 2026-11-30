function text(value) {
    return typeof value === "string" && value.trim() ? value.trim() : undefined;
}

function name(value) {
    return text(value) ?? text(value?.name);
}

async function extract(host, operation, isbn) {
    const url = "https://www.abebooks.com/products/isbn/" + isbn;
    if (!await host.goto(url)) return null;

    const [schema] = await host.text("script#plp-schema-item[type='application/ld+json']");
    if (!schema) return null;

    let book;
    try {
        book = JSON.parse(schema);
    } catch {
        return null;
    }

    const title = text(book?.name);
    if (book?.["@type"] !== "Book" || book.isbn !== isbn || !title) return null;

    if (operation === "cover") {
        const image = text(book.image) ?? text(book.image?.url);
        if (!image || /\/no-book-image\./i.test(image) || !await host.downloadImage(image, "navigate")) {
            return null;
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
