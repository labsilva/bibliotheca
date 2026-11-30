const catalogue = "https://openlibrary.org";
const wikipedia = "https://en.wikipedia.org";
const editionKey = /^\/books\/OL\d+M$/;
const authorKey = /^\/authors\/OL\d+A$/;

function query(parameters) {
    return Object.entries(parameters).filter(([, value]) => value != null)
        .map(([key, value]) => key + "=" + encodeURIComponent(value)).join("&");
}

async function extract(host, operation, input) {
    const request = (path, options) => host.http(catalogue + path, options);
    const read = async path => {
        const { status, body } = await request(path);
        if (status === 404) return null;
        if (status !== 200) return await host.fail(status);
        return body;
    };
    async function isbnOf(row) {
        for (const candidate of [...(row.isbn_13 ?? []), ...(row.isbn_10 ?? [])]) {
            const isbn = await host.isbn(candidate);
            if (isbn) return isbn;
        }
        return null;
    }
    async function hasIsbn(row, expected) {
        for (const candidate of [...(row.isbn_13 ?? []), ...(row.isbn_10 ?? [])]) {
            if (await host.isbn(candidate) === expected) return true;
        }
        return false;
    }
    async function edition(row, names) {
        if (!editionKey.test(row?.key ?? "") || !row.title?.trim()) return null;
        const image = row.covers?.find(value => value > 0);
        const year = /\b\d{4}\b/.exec(row.publish_date ?? "");
        return {
            externalId: row.key.slice(7), title: row.title, author: names?.join(", ") || null,
            isbn: await isbnOf(row), language: row.languages?.[0]?.key?.split("/").at(-1),
            publisher: row.publishers?.[0], year: year ? Number(year[0]) : null,
            coverUrl: image ? "https://covers.openlibrary.org/b/id/" + image + "-M.jpg" : null,
            sourceUrl: catalogue + row.key, details: names?.length ? { authors: names } : null
        };
    }
    if (operation === "editionSearch") {
        const limit = Math.min(3, input.limit);
        const search = await read("/search.json?" + query({ title: input.title, author: input.author,
            limit, fields: "key,author_name" }));
        const works = (search?.docs ?? []).filter(row => /^\/works\/OL\d+W$/.test(row.key ?? "")).slice(0, limit);
        const results = [];
        let failed = 0;
        for (let index = 0; index < works.length && results.length < input.limit; index++) {
            const work = works[index];
            const pageSize = Math.ceil((input.limit - results.length) / (works.length - index));
            const { status, body } = await request(work.key + "/editions.json?limit=" + pageSize);
            if (status !== 200 && status !== 404) {
                failed ||= status;
                if (status === 429) break;
                continue;
            }
            let count = 0;
            for (const row of body?.entries ?? []) {
                const mapped = await edition(row, work.author_name);
                if (mapped) {
                    results.push(mapped);
                    if (++count === pageSize) break;
                }
            }
        }
        return !results.length && failed ? await host.fail(failed) : results;
    }
    if (operation === "editionResolve") {
        const key = "/books/" + input.externalId;
        if (!editionKey.test(key)) return [];
        const row = await read(key + ".json");
        if (row?.key !== key) return [];
        const names = [];
        const keys = [...new Set((row.authors ?? []).map(value => value.key))].filter(key => authorKey.test(key));
        for (const author of keys) {
            const { status, body } = await request(author + ".json");
            if (status === 200 && body?.name?.trim()) names.push(body.name);
            if (status === 429) break;
        }
        const mapped = await edition(row, names);
        return mapped ? [mapped] : [];
    }

    async function profile(person) {
        const id = person.photos?.find(value => value > 0);
        const result = { sourceAuthorKey: person.key,
            photoUrl: id ? "https://covers.openlibrary.org/a/id/" + id + "-M.jpg?default=false" : null };
        if (input.includeBiography === false) return result;
        const item = person.remote_ids?.wikidata;
        const titles = [...new Set([...(person.links ?? []).map(link => link.url), person.wikipedia]
            .flatMap(link => {
                const match = /^https?:\/\/en\.wikipedia\.org\/wiki\/([^?#]+)(?:[?#].*)?$/.exec(link ?? "");
                if (!match) return [];
                try {
                    const title = decodeURIComponent(match[1]).replace(/_/g, " ").trim();
                    return title.length <= 255 && title.length && !title.includes("|") ? [title] : [];
                } catch { return []; }
            }))];
        if (/^Q\d+$/.test(item ?? "") && titles.length === 1) {
            const parameters = query({ action: "query", format: "json", formatversion: 2, redirects: 1,
                prop: "extracts|pageprops", exintro: 1, explaintext: 1, exchars: 900, titles: titles[0] });
            const wiki = await host.http(wikipedia + "/w/api.php?" + parameters, { timeoutMs: 2000 });
            const pages = wiki.body?.query?.pages;
            const page = pages?.[0];
            if (wiki.status === 200 && pages?.length === 1 && page.ns === 0 && page.pageid > 0 &&
                page.pageprops?.wikibase_item === item && !Object.hasOwn(page.pageprops, "disambiguation") && page.extract?.trim()) {
                return { ...result, biography: page.extract.trim(), biographySourceUrl: wikipedia + "/?curid=" + page.pageid };
            }
        }
        const date = value => !value?.trim() ? "" : /^\d{4}$/.test(value.trim()) ? " in " + value.trim() : " on " + value.trim();
        const born = person.birth_date?.trim(), place = person.birth_place?.trim(), died = person.death_date?.trim();
        const biography = [born || place ? person.name + " was born" + date(born) + (place ? " in " + place : "") + "." : null,
            died ? person.name + " died" + date(died) + "." : null].filter(Boolean).join(" ");
        return biography ? { ...result, biography, biographySourceUrl: catalogue + person.key } : result;
    }

    const normalizeName = value => value?.trim().replace(/\s+/g, " ").normalize("NFC").toLowerCase();
    const matches = (person, name) => person?.name?.trim() && [person.name, ...(person.alternate_names ?? [])]
        .some(value => normalizeName(value) === normalizeName(name));
    if (input.sourceAuthorKey != null) {
        if (!authorKey.test(input.sourceAuthorKey)) return null;
        const person = await read(input.sourceAuthorKey + ".json");
        return person?.key === input.sourceAuthorKey && matches(person, input.name) ? await profile(person) : null;
    }
    const url = /^https:\/\/openlibrary\.org(\/books\/OL\d+M)(?:\/|[?#]|$)/.exec(input.url ?? "");
    const key = url?.[1], isbn = await host.isbn(input.isbn);
    if (!key && !isbn) return [];
    const row = await read((key ?? "/isbn/" + isbn) + ".json");
    if (!editionKey.test(row?.key ?? "")) return [];
    const normalizeTitle = value => (value ?? "").normalize("NFC").replace(/[^\p{L}\p{N}]/gu, "").toUpperCase();
    if (key ? row.key !== key : !await hasIsbn(row, isbn) ||
        !normalizeTitle(input.title) || ![normalizeTitle(input.title), normalizeTitle(input.title) + normalizeTitle(input.subtitle)]
            .includes(normalizeTitle(row.title))) return [];
    const keys = [...new Set((row.authors ?? []).map(value => value.key))];
    if (!keys.length || keys.some(value => !authorKey.test(value ?? ""))) return [];
    const people = [];
    for (const key of keys) {
        const person = await read(key + ".json");
        if (person?.key !== key || !person.name?.trim()) return [];
        people.push(person);
    }
    const profiles = [];
    for (const name of input.authors) {
        const peopleMatching = people.filter(person => matches(person, name));
        if (peopleMatching.length === 1) profiles.push({ name, profile: await profile(peopleMatching[0]) });
    }
    return profiles;
}
