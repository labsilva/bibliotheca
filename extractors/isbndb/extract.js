async function extract(host, operation, isbn) {
    if (operation !== "cover") return null;
    const url = "https://isbndb.com/book/" + isbn;
    const product = await host.goto(url);
    if (product?.split(/[?#]/, 1)[0].replace(/\/$/, "") !== url) return null;

    const fields = await host.attribute("meta[property='book:isbn'], meta[itemprop='isbn']", "content");
    fields.push(...await host.attribute("[data-isbn]", "data-isbn"));
    const displayed = await host.text("[itemprop='isbn'], .book-isbn, .isbn, .isbn13, .isbn10, tr:has(th:text-matches('ISBN', 'i')) td");
    const candidates = fields.concat(displayed.flatMap(value => value.match(/(?:\d[- ]*){9,12}[\dXx](?!\d)/g) ?? []));
    for (const block of await host.text("script[type='application/ld+json']")) {
        try {
            const parsed = JSON.parse(block);
            for (const row of [parsed, ...(Array.isArray(parsed) ? parsed : parsed?.["@graph"] ?? [])]) {
                candidates.push(row?.isbn, row?.gtin13);
            }
        } catch {
            // Other metadata blocks may still identify the edition.
        }
    }
    if (!candidates.some(value => bibliotheca.helpers.v1.normalizeIsbn(value) === isbn)) return null;

    const title = (await host.text("h1"))[0]?.trim() ??
        (await host.attribute("meta[property='og:title']", "content"))[0]?.trim();
    const image = (await host.attribute("div.artwork > object:first-child", "data"))[0] ??
        (await host.attribute("div.artwork img", "src"))[0];
    return title && image && await host.downloadImage(image, "navigate") ? { isbn, title } : null;
}
