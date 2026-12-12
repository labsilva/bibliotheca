const origin = "https://old.sitiodolivro.pt";
const creditLink = ".resumoInfo .info h3 a[href*='/pt/autor/']";
const profilePath = /^(?:https:\/\/old\.sitiodolivro\.pt)?(\/pt\/autor\/[^/?#]+\/([0-9]+)\/?)$/;

function clean(value) {
    return value?.replace(/\s+/g, " ").trim() || undefined;
}

function nameKey(value) {
    return clean(value)?.normalize("NFD").toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");
}

async function noMatch(host, reason) {
    await host.report(reason);
    return null;
}

async function edition(host, isbn) {
    const url = await host.goto(origin + "/pt/livro/isbn/" + isbn + "/", "edition");
    if (!url) return { reason: "page_unavailable" };

    const fields = new Map();
    const rows = await host.rows("#fichaTecnica > li", [[null, null], ["b", null]]);
    for (const [value, label] of rows) {
        if (label && value?.startsWith(label)) fields.set(label.replace(/:$/, ""), clean(value.slice(label.length)));
    }
    if (fields.get("ISBN")?.replace(/[\s-]/g, "") !== isbn) return { reason: "edition_not_verified" };
    return { url, fields };
}

function publicationDate(value) {
    if (/^[1-9]\d{3}$/.test(value ?? "")) return value + "-01-01";
    if (!/^\d{4}-\d{2}-\d{2}$/.test(value ?? "")) return undefined;
    const date = new Date(value + "T00:00:00Z");
    return !isNaN(date.getTime()) && date.toISOString().startsWith(value + "T") ? value : undefined;
}

async function biography(host, input) {
    const candidates = new Map();
    for (const [editionIndex, { isbn }] of input.editions.entries()) {
        if (!isbn) continue;
        const { url: editionUrl } = await edition(host, isbn);
        if (!editionUrl) continue;

        const links = await host.rows(creditLink, [[null, "href"], [null, null]]);
        for (const [href, label] of links) {
            const profile = profilePath.exec(href ?? "");
            if (!profile || nameKey(label) !== nameKey(input.name) || candidates.has(profile[2])) continue;
            const url = origin + profile[1];
            if (await host.authorEvidence(url, input.name)) candidates.set(profile[2], { url, editionUrl, editionIndex, isbn });
        }
        if (candidates.size > 1) return { ambiguous: true };
    }

    const [entry] = candidates.values();
    if (!entry) return noMatch(host, "no_candidates");
    const { url, ...evidence } = entry;
    const actual = await host.goto(url);
    if (profilePath.exec(actual ?? "")?.[2] !== profilePath.exec(url)[2]) return noMatch(host, "page_unavailable");

    const [name] = await host.text(".infoAutor h1");
    if (nameKey(name) !== nameKey(input.name)) return noMatch(host, "metadata_missing");
    const [body] = await host.text(".infoAutor .texto");
    const [portrait] = await host.attribute(".resumoInfo .capa img[src*='/fotos/autores/']", "src");
    const biography = clean(body)?.slice(0, 16384);
    if (!biography && !portrait) return noMatch(host, "metadata_missing");
    return { ...evidence, name: input.name, biography, photoUrl: clean(portrait) };
}

async function extract(host, operation, input) {
    if (operation === "authorBiography") return biography(host, input);

    const { fields, reason } = await edition(host, input);
    if (!fields) return noMatch(host, reason);
    const [heading] = await host.text(".resumoInfo .info h1");
    const title = clean(heading);
    if (!title) return noMatch(host, "title_missing");

    if (operation === "cover") {
        const images = await host.attribute("#galeriazoom1 .img img, .resumoInfo .capaEsq > a .img img", "src");
        const covers = [...new Set(images.filter(image => /^(?:https:\/\/old\.sitiodolivro\.pt)?\/fotos\/livros\/[^/?#]+\.(?:jpe?g|png|webp)$/i.test(image)))];
        // The large image is inside the zoom panel, after the thumbnail in document order.
        let downloaded = false;
        for (const image of covers.reverse().slice(0, 2)) {
            if (await host.downloadImage(image, "navigate")) {
                downloaded = true;
                break;
            }
        }
        if (!downloaded) return noMatch(host, "cover_missing");
    }

    const authors = (await host.text(creditLink)).map(clean).filter(Boolean);
    const [summary] = await host.text(".tabsMain:has(#sinopseDetalhe)");
    const pages = Number(/(\d+)\s+páginas/i.exec(fields.get("Encadernação") ?? "")?.[1]);
    return {
        isbn: input,
        title,
        authors: [...new Set(authors)],
        publisher: fields.get("Editora"),
        collection: fields.get("Colecção"),
        publishedOn: publicationDate(fields.get("Data de Publicação")),
        synopsis: clean(summary)?.replace(/^Sinopse\s*/i, "").slice(0, 16384) || undefined,
        language: fields.get("Idioma"),
        pages: Number.isSafeInteger(pages) && pages > 0 && pages <= 100000 ? pages : undefined
    };
}
