const origin = "https://biblio.pt";
const searchField = "#hdr-search #top-search";
const details = "#isbn-details li";
const profileLink = "#isbn-details a.urlfact-creator[href*='/autores/']";
const profilePath = /^(?:https:\/\/biblio\.pt)?(\/autores\/[^/?#]+\/([0-9]+)\/?$)/;
const listingPath = /^(?:https:\/\/biblio\.pt)?(\/livro\/[^/?#]+\/[0-9]+\/?$)/;

function clean(value) {
    return value?.replace(/\s+/g, " ").trim() || undefined;
}

function authorName(value) {
    const name = clean(value);
    const inverted = /^([^,]+),\s*([^,]+)$/.exec(name ?? "");
    return inverted ? inverted[2] + " " + inverted[1] : name;
}

function nameKey(value) {
    return authorName(value)?.normalize("NFD").toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");
}

async function noMatch(host, reason) {
    await host.report(reason);
    return null;
}

async function readDetails(host, isbn) {
    const fields = new Map(await host.rows(details, [[".term", null], [".def", null]]));
    const identifiers = (fields.get("ISBN") ?? "").split(/\s*\/\s*/);
    if (!identifiers.some(value => value.replace(/[\s-]/g, "") === isbn)) return null;
    return fields;
}

async function findEdition(host, isbn) {
    if (!await host.goto(origin + "/", "homepage") || !await host.waitForSelector(searchField, 2500)) {
        return { reason: "page_unavailable" };
    }
    await host.fill(searchField, isbn);
    const searchUrl = await host.submit(searchField, "isbn-search");
    if (!searchUrl) return { reason: "page_unavailable" };

    const fields = await readDetails(host, isbn);
    if (fields) return { url: searchUrl, fields };

    const isbnPath = "/" + isbn;
    const links = await host.attribute(
        `#page-content a:is([href$='${isbnPath}'], [href$='${isbnPath}/'], [href*='/livro/'])`, "href");
    const paths = links.map(link => {
        if ([isbnPath, isbnPath + "/", origin + isbnPath, origin + isbnPath + "/"].includes(link)) return isbnPath;
        return listingPath.exec(link)?.[1];
    }).filter(Boolean);

    const candidates = [...new Set(paths.includes(isbnPath) ? [isbnPath, ...paths] : paths)];
    for (const path of candidates.slice(0, 3)) {
        const url = await host.goto(origin + path, "edition");
        if (!url) continue;
        const edition = await readDetails(host, isbn);
        if (edition) return { url, fields: edition };
    }
    return { reason: "edition_not_verified" };
}

function publicationDate(value) {
    if (/^[1-9]\d{3}$/.test(value ?? "")) return value + "-01-01";
    if (!/^\d{4}-\d{2}-\d{2}$/.test(value ?? "")) return undefined;
    const date = new Date(value + "T00:00:00Z");
    return !isNaN(date.getTime()) && date.toISOString().startsWith(value + "T") ? value : undefined;
}

async function creditCandidates(host, isbn, inputName, isbnUrl) {
    const candidates = new Map();

    const links = await host.attribute("#page-content a[href*='/livro/']", "href");
    const paths = [...new Set(links.map(link => listingPath.exec(link)?.[1]).filter(Boolean))].slice(0, 3);

    async function readCredits(editionUrl) {
        const credits = await host.rows(profileLink, [[null, "href"], [null, null]]);
        for (const [link, creditedName] of credits) {
            const profile = profilePath.exec(link ?? "");
            if (!profile || nameKey(creditedName) !== nameKey(inputName) || candidates.has(profile[2])) continue;
            const url = origin + profile[1];
            if (await host.authorEvidence(url, inputName)) candidates.set(profile[2], { url, editionUrl });
        }
    }

    await readCredits(isbnUrl);
    for (const path of paths) {
        const url = await host.goto(origin + path);
        if (!url || !await readDetails(host, isbn)) continue;
        await readCredits(url);
        if (candidates.size > 1) break;
    }
    return candidates;
}

async function biography(host, input) {
    const candidates = new Map();
    for (const [editionIndex, { isbn }] of input.editions.entries()) {
        if (!isbn) continue;
        const { url: isbnUrl } = await findEdition(host, isbn);
        if (!isbnUrl) continue;
        for (const [id, evidence] of await creditCandidates(host, isbn, input.name, isbnUrl)) {
            candidates.set(id, { ...evidence, editionIndex, isbn });
        }
        if (candidates.size > 1) return { ambiguous: true };
    }

    const [candidate] = candidates.values();
    if (!candidate) return noMatch(host, "no_candidates");
    const { url, ...evidence } = candidate;
    const finalUrl = await host.goto(url);
    if (profilePath.exec(finalUrl ?? "")?.[2] !== profilePath.exec(url)[2]) return noMatch(host, "page_unavailable");

    await host.waitForSelector("#primary .page-head h1", 2500);
    const [heading] = await host.text("#primary .page-head h1");
    const [bio] = await host.text("#primary .page-head p.lead");
    if (nameKey(clean(heading)?.replace(/\s*\([^)]*\)$/, "")) !== nameKey(input.name) || !clean(bio)) {
        return noMatch(host, "metadata_missing");
    }
    return { ...evidence, name: input.name, biography: clean(bio).slice(0, 16384) };
}

async function extract(host, operation, input) {
    if (operation === "authorBiography") return biography(host, input);

    const { fields, reason } = await findEdition(host, input);
    if (!fields) return noMatch(host, reason);

    const title = clean(fields.get("Título"));
    if (!title) return noMatch(host, "title_missing");
    if (operation === "cover") {
        const [image] = await host.attribute("#main-image", "src");
        if (!image || /(?:no[-_]?image|placeholder|no[-_]?cover)/i.test(image) ||
            !await host.downloadImage(image, "navigate")) return noMatch(host, "cover_missing");
    }

    // Commas can be part of a single inverted name, such as "Rice, Anne".
    const [summary] = await host.text("#biblio-summary > div");
    const authors = fields.get("Autor") ?? fields.get("Autores");
    const pages = Number(fields.get("Páginas"));
    const category = clean(fields.get("Categoria"));
    return {
        isbn: input,
        title,
        authors: [...new Set((authors ?? "").split(/\s*;\s*/).map(authorName).filter(Boolean))],
        publisher: clean(fields.get("Editorial")),
        publishedOn: publicationDate(clean(fields.get("Data de publicação"))),
        synopsis: clean(summary)?.slice(0, 16384),
        language: clean(fields.get("Idioma")),
        pages: Number.isSafeInteger(pages) && pages > 0 && pages <= 100000 ? pages : undefined,
        genres: category ? [category] : undefined
    };
}
