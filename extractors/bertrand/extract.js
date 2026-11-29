function* records(value) {
    if (Array.isArray(value)) {
        for (const item of value) yield* records(item);
    } else if (value && typeof value === "object") {
        yield value;
        yield* records(value["@graph"]);
    }
}

function text(value) {
    return typeof value === "string" && value.trim() ? value.trim() : undefined;
}

function name(value) {
    return text(value) ?? text(value?.name);
}

function isProduct(url) {
    return /^https:\/\/www\.bertrand\.pt\/livro\/[^/?#]+\/\d+\/?(?:[?#]|$)/i.test(url);
}

async function readProduct(host, isbn) {
    for (const block of await host.text("script[type='application/ld+json']")) {
        let data;
        try {
            data = JSON.parse(block);
        } catch {
            continue;
        }
        for (const item of records(data)) {
            const candidate = item.isbn ?? item.gtin13 ?? item.gtin;
            const title = text(item.name);
            if (bibliotheca.helpers.v1.normalizeIsbn(candidate) !== isbn || !title) continue;
            const credits = Array.isArray(item.author) ? item.author : [item.author];
            const authors = credits.map(name).filter(Boolean);
            const date = text(item.datePublished);
            const pages = Number(item.numberOfPages);
            return {
                metadata: {
                    isbn: String(candidate),
                    title,
                    authors,
                    publisher: name(item.publisher),
                    publishedOn: bibliotheca.helpers.v1.parseDate(date),
                    synopsis: text(item.description),
                    language: text(item.inLanguage),
                    pages: Number.isSafeInteger(pages) && pages > 0 ? pages : undefined
                },
                credits,
                image: text(item.image) ?? text(item.image?.url)
            };
        }
    }
    return null;
}

const origin = "https://www.bertrand.pt";

async function findProduct(host, isbn) {
    const search = await host.goto(origin + "/pesquisa/" + isbn);
    if (!search) return null;

    let product = null;
    if (isProduct(search)) {
        product = await readProduct(host, isbn);
        if (product) product.url = search;
    } else {
        const links = await host.attribute("a[href*='/livro/']", "href");
        const candidates = new Set();
        for (const link of links) {
            const absolute = link.startsWith("/livro/") ? origin + link : link;
            if (isProduct(absolute)) candidates.add(absolute.split(/[?#]/, 1)[0]);
        }
        for (const candidate of [...candidates].slice(0, 10)) {
            const actual = await host.goto(candidate);
            if (!isProduct(actual)) continue;
            product = await readProduct(host, isbn);
            if (product) {
                product.url = actual;
                break;
            }
        }
    }
    return product;
}

async function extract(host, operation, input) {
    if (operation === "authorBiography") return await extractBiography(host, input);
    const product = await findProduct(host, input);
    if (!product) return null;
    if (operation === "cover") {
        const mode = /^https:\/\/img\.bertrand\.pt\//i.test(product.image ?? "") ? "navigate" : "";
        if (!product.image || !await host.downloadImage(product.image, mode)) return null;
    }
    return product.metadata;
}


function authorAddress(value) {
    const path = value?.replace(/^https:\/\/www\.bertrand\.pt(?=\/)/i, "").split(/[?#]/, 1)[0];
    return /^\/autor\/[^/]+\/\d+\/?$/.test(path) ? origin + path.replace(/\/$/, "") : null;
}

async function extractBiography(host, input) {
    const expected = bibliotheca.helpers.v1.authorKey(input.name);
    const candidates = new Map();
    for (const [editionIndex, edition] of input.editions.entries()) {
        const product = edition.isbn && await findProduct(host, edition.isbn);
        if (!product) continue;
        for (const credit of product.credits) {
            if (bibliotheca.helpers.v1.authorKey(name(credit)) !== expected) continue;
            const address = authorAddress(text(credit?.url));
            if (!address || !await host.authorEvidence(address, input.name)) continue;
            candidates.set(address.split("/").at(-1), {
                address, editionIndex, editionUrl: product.url, isbn: product.metadata.isbn
            });
        }
        if (candidates.size > 1) return { ambiguous: true };
    }
    if (candidates.size !== 1) return null;
    const { address, ...proof } = candidates.values().next().value;
    if (authorAddress(await host.goto(address)) !== address) return null;
    for (const block of await host.text("script[type='application/ld+json']")) {
        let data;
        try { data = JSON.parse(block); } catch { continue; }
        for (const person of records(data)) {
            if (person["@type"] !== "Person" || bibliotheca.helpers.v1.authorKey(text(person.name)) !== expected) continue;
            const biography = bibliotheca.helpers.v1.biographyText(text(person.description));
            const photoUrl = text(person.image) ?? text(person.image?.url);
            if (biography || photoUrl) return { ...proof, name: person.name, biography, photoUrl };
        }
    }
    return null;
}
