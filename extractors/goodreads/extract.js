async function noMatch(host, reason) {
    await host.report?.(reason);
    return null;
}

function normalizedIsbn(value) {
    const isbn = String(value ?? "").replace(/[- ]/g, "").toUpperCase();
    if (/^97[89][0-9]{10}$/.test(isbn)) {
        const sum = [...isbn].reduce((total, digit, index) => total + Number(digit) * (index % 2 ? 3 : 1), 0);
        return sum % 10 === 0 ? isbn : null;
    }
    if (!/^[0-9]{9}[0-9X]$/.test(isbn)) return null;
    const digits = isbn.slice(0, 9);
    const check = (11 - [...digits].reduce((total, digit, index) => total + Number(digit) * (10 - index), 0) % 11) % 11;
    if (isbn[9] !== (check === 10 ? "X" : String(check))) return null;
    const prefix = "978" + digits;
    const sum = [...prefix].reduce((total, digit, index) => total + Number(digit) * (index % 2 ? 3 : 1), 0);
    return prefix + (10 - sum % 10) % 10;
}

const origin = "https://www.goodreads.com";
const bookPath = /^\/book\/show\/\d+[\w.-]*\/?(?:[?#].*)?$/;

function bookAddress(value) {
    const path = value?.replace(/^https:\/\/www\.goodreads\.com(?=\/)/i, "");
    return bookPath.test(path) ? origin + path.split(/[?#]/, 1)[0].replace(/\/$/, "") : null;
}

function clean(value) {
    return typeof value === "string" ? value.replace(/\s+/g, " ").trim() || undefined : undefined;
}

function publicationDate(value) {
    if (/^\d{4}-\d{2}-\d{2}$/.test(value ?? "")) {
        const time = Date.parse(value);
        return Number.isFinite(time) && new Date(time).toISOString().slice(0, 10) === value ? value : undefined;
    }
    const date = /^(\w+)\s+(\d{1,2}),?\s+(\d{4})/.exec(value ?? "");
    if (!date) return undefined;
    const months = ["January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December"];
    const month = months.indexOf(date[1]) + 1;
    const day = Number(date[2]);
    if (!month || day < 1 || day > new Date(Date.UTC(Number(date[3]), month, 0)).getUTCDate()) return undefined;
    return date[3] + "-" + String(month).padStart(2, "0") + "-" + date[2].padStart(2, "0");
}

const detailsButton = "button[aria-label='Book details and editions']";
const isbnLabels = ".EditionDetails .DescListItem:has(> dt:is(:text-is('ISBN'), :text-is('ISBN13'), :text-is('ISBN-13'))) > dd";

async function bookSchema(host, isbn) {
    for (const raw of (await host.text("script[type='application/ld+json']")).slice(0, 6)) {
        try {
            const book = JSON.parse(raw);
            if (book?.["@type"] === "Book" && normalizedIsbn(book.isbn) === isbn) return book;
        } catch {
            continue;
        }
    }
}

async function matchingIsbn(host, isbn, operation) {
    let values = await host.text(isbnLabels);
    if (!values.length && operation === "cover" && await bookSchema(host, isbn)) return true;
    if (!values.length && (await host.attribute(detailsButton, "aria-label")).length) {
        const clicked = await host.click(detailsButton, "edition-details");
        if (clicked !== false) {
            await host.waitForSelector(isbnLabels, 2500);
            values = await host.text(isbnLabels);
        }
    }
    for (const value of values) {
        const candidates = value.match(/\b(?:97[89](?:[-\s]*\d){10}|\d(?:[-\s]*\d){8}[-\s]*[\dX])\b/gi) ?? [];
        if (candidates.some(candidate => normalizedIsbn(candidate.replace(/\s/g, "")) === isbn)) return true;
    }

    // Only fall back to structured data when edition details did not provide an ISBN.
    return !values.length && Boolean(await bookSchema(host, isbn));
}

async function searchFromHomepage(host, isbn) {
    // Goodreads requires the browser to open the homepage first and submit the ISBN
    // through its search form. Follow the returned edition links to the book details
    // page and verify the edition ISBN before reading metadata or downloading its cover.
    const field = "#sitesearch_field";
    if (!await host.goto(origin + "/", "homepage") || !(await host.attribute(field, "id")).length) return null;
    await host.fill(field, isbn);
    return host.submit(field, "isbn-search");
}

async function findBook(host, isbn, operation) {
    const search = await searchFromHomepage(host, isbn);
    if (!search) return noMatch(host, "page_unavailable");
    if (bookAddress(search) && await matchingIsbn(host, isbn, operation)) return { editionUrl: search, isbn };

    let candidates = [];
    if (!bookAddress(search)) {
        const links = await host.attribute("main a.bookTitle[href], #searchResults a.bookTitle[href], a.bookTitle[href], #search-results-region a[href^='/book/show/'], [aria-label='Search results'] a[href^='/book/show/']", "href");
        candidates = [...new Set(links.map(bookAddress).filter(Boolean))].slice(0, 5);
        for (const candidate of candidates) {
            const actual = await host.goto(candidate, "edition");
            if (bookAddress(actual) && await matchingIsbn(host, isbn, operation)) return { editionUrl: actual, isbn };
        }
    }

    // Try the ISBN endpoint only after the form search yielded no verified edition.
    const direct = await host.goto(origin + "/book/isbn/" + isbn, "isbn-fallback");
    if (bookAddress(direct) && await matchingIsbn(host, isbn, operation)) return { editionUrl: direct, isbn };
    if (bookAddress(search) || candidates.length || bookAddress(direct)) return noMatch(host, "edition_not_verified");
    return noMatch(host, "no_candidates");
}

async function readDetail(host, label) {
    return clean((await host.text(".EditionDetails .DescListItem:has(> dt:text-is(\"" + label + "\")) > dd"))[0]);
}

async function extract(host, operation, input) {
    if (operation === "authorBiography") return await extractBiography(host, input);
    const book = await findBook(host, input, operation);
    if (!book) return null;
    const first = async selector => clean((await host.text(selector))[0]);
    const detail = label => readDetail(host, label);
    const schema = await bookSchema(host, input);
    const title = await first(".BookPageTitleSection__title h1") ?? clean(schema?.name);
    if (!title) return noMatch(host, "title_missing");
    if (operation === "cover") {
        const images = await host.attribute(".BookCover img, img[data-testid='coverImage'], img[role='presentation']", "src");
        for (const image of [...new Set(images.filter(Boolean))].slice(0, 3))
            if (title && await host.downloadImage(image, "navigate")) return { isbn: book.isbn, title };
        return noMatch(host, "cover_missing");
    }
    const published = (await detail("Published"))?.split(" by ");
    const pages = Number(/^(\d+)\s+pages/i.exec(await detail("Format") ?? "")?.[1] ?? schema?.numberOfPages);
    const editionPath = await structuredEditionPath(host, book.editionUrl);
    const structured = await structuredAuthors(host, editionPath);
    let publisher = clean(published?.slice(1).join(" by ")) ?? clean(schema?.publisher?.name ?? schema?.publisher);
    if (!publisher && editionPath) {
        const details = await host.json(nextDataSelector, [...editionPath, "details"]);
        if (normalizedIsbn(details?.isbn13 ?? details?.isbn) === book.isbn)
            publisher = clean(details.publisher);
    }
    const displayed = structured ?? (await authorCredits(host)).map(credit => credit.name);
    const schemaAuthors = Array.isArray(schema?.author) ? schema.author : [schema?.author];
    const authors = displayed.length ? displayed : schemaAuthors.map(author => clean(author?.name ?? author)).filter(Boolean);
    return {
        isbn: book.isbn,
        title,
        subtitle: await first(".BookPageTitleSection__title h3.Text__title3 a"),
        authors: [...new Set(authors)],
        hasStructuredAuthors: authors.length > 0,
        synopsis: await first(".BookPageMetadataSection__description") ?? clean(schema?.description),
        genres: (await host.text(".BookPageMetadataSection__genreButton")).map(clean).filter(Boolean),
        language: await detail("Language") ?? clean(schema?.inLanguage),
        collection: await detail("Series"),
        publisher,
        publishedOn: publicationDate(published?.[0]) ?? publicationDate(schema?.datePublished),
        pages: Number.isInteger(pages) && pages > 0 && pages <= 100000 ? pages : undefined
    };
}


function authorKey(value) {
    return (value ?? "").normalize("NFD").toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");
}

function biographyText(value) {
    const text = value?.replace(/\s+/g, " ").trim();
    return text && text.length <= 16384 ? text : null;
}

function authorAddress(value) {
    const path = value?.replace(/^https:\/\/www\.goodreads\.com(?=\/)/i, "").split(/[?#]/, 1)[0];
    const match = /^\/author\/show\/(\d+)(?:[.\w-]+)?\/?$/.exec(path ?? "");
    return match ? { url: origin + path, id: match[1] } : null;
}

async function extractBiography(host, input) {
    const expected = authorKey(input.name);
    const candidates = new Map();
    for (const [editionIndex, edition] of input.editions.entries()) {
        const book = edition.isbn && await findBook(host, edition.isbn);
        if (!book) continue;
        for (const { name, url } of await authorCredits(host)) {
            if (authorKey(name) !== expected) continue;
            const profile = authorAddress(url);
            if (profile && await host.authorEvidence(profile.url, input.name)) candidates.set(profile.id, { ...book, editionIndex, address: profile.url });
        }
        if (candidates.size > 1) return { ambiguous: true };
    }
    if (candidates.size !== 1) return null;
    const [id, { address, ...proof }] = candidates.entries().next().value;
    if (authorAddress(await host.goto(address))?.id !== id) return null;
    const name = clean((await host.text("h1.authorName, h1[data-testid='name'], h1.AuthorPage__name"))[0]);
    if (authorKey(name) !== expected) return null;
    const biography = biographyText((await host.text(".aboutAuthorInfo span[id^='freeText']:not([id^='freeTextContainer'])"))[0]) ??
        biographyText((await host.text("[data-testid='authorBiography'], .AuthorPage__biography, .aboutAuthorInfo"))[0]);
    const portraits = [
        ...await host.attribute("a[href^='/photo/author/'] img[itemprop='image']", "src"),
        ...await host.attribute("meta[property='og:image']", "content")
    ];
    const photoUrl = portraits.find(url =>
        /^https:\/\/(?:images\.gr-assets\.com|images-na\.ssl-images-amazon\.com|i\.gr-assets\.com)\/[^?#]+/i.test(url) &&
        !/(?:no[-_]?photo|no[-_]?image|placeholder|goodreads[-_]?logo)/i.test(url));
    return biography || photoUrl ? { ...proof, name, biography, photoUrl } : null;
}

function isBookAuthor(role) {
    return ["", "author", "co-author", "coauthor", "writer", "adaptor", "adapter", "adaptation", "story"]
        .includes((role ?? "").trim().replace(/^\(|\)$/g, "").trim().toLowerCase());
}

async function authorCredits(host) {
    const selector = ":is(.ContributorLinksList, .BookPageMetadataSection__contributor) .ContributorLink";
    const rows = await host.rows(selector, [
        [".ContributorLink__name", null], [".ContributorLink__role", null], [null, "href"]
    ]);
    return rows.filter(([name, role]) => clean(name) && isBookAuthor(role))
        .map(([name, , url]) => ({ name: clean(name), url }));
}

const nextDataSelector = "script#__NEXT_DATA__";

async function structuredEditionPath(host, url) {
    const bookId = /\/book\/show\/(\d+)/.exec(url)?.[1];
    if (!bookId || !(await host.attribute(nextDataSelector, "id")).length) return undefined;
    const state = ["props", "pageProps", "apolloState"];
    const reference = await host.json(nextDataSelector, [...state, "ROOT_QUERY",
        'getBookByLegacyId({"legacyId":"' + bookId + '"})', "__ref"]);
    return typeof reference === "string" ? [...state, reference] : undefined;
}

async function structuredAuthors(host, editionPath) {
    if (!editionPath) return undefined;
    const primary = await host.json(nextDataSelector, [...editionPath, "primaryContributorEdge"]);
    const secondary = await host.json(nextDataSelector, [...editionPath, "secondaryContributorEdges"]);
    if (!primary && !Array.isArray(secondary)) return undefined;
    const authors = [];
    for (const edge of [primary, ...(secondary ?? [])].filter(Boolean).slice(0, 24)) {
        if (!isBookAuthor(edge.role)) continue;
        const name = clean(edge.node?.name ?? (edge.node?.__ref
            ? await host.json(nextDataSelector, [...editionPath.slice(0, -1), edge.node.__ref, "name"]) : undefined));
        if (name && !authors.some(author => author.toLowerCase() === name.toLowerCase())) authors.push(name);
    }
    return authors.length ? authors : undefined;
}
