const endpoint = "https://api.hardcover.app/v1/graphql";
const fields = `fragment EditionFields on editions {
    id title isbn_13 isbn_10 edition_format release_year
    language { language } publisher { name } image { url }
    contributions { author { name } contribution contributor_role { name } }
    book { slug contributions { author { name } contribution contributor_role { name } } }
}`;

async function extract(host, operation, input) {
    const call = async (query, variables) => {
        const { status, body } = await host.http(endpoint, { method: "POST", body: { query, variables } });
        if (status !== 200 || !body?.data || body.errors?.length) return await host.fail(status);
        return body.data;
    };
    const results = [];
    async function add(row) {
        if (!row?.id || !row.title?.trim()) return;
        const authors = [];
        for (const credit of [...(row.contributions ?? []), ...(row.book?.contributions ?? [])]) {
            const role = (credit.contributor_role?.name ?? credit.contribution ?? "").trim().replace(/^\(+|\)+$/g, "").trim().toLowerCase();
            const name = credit.author?.name?.trim();
            if (name && (!role || /^(author|co-author|coauthor|writer|adaptor|adapter|adaptation|story)$/.test(role)) &&
                !authors.some(value => value.toLowerCase() === name.toLowerCase())) authors.push(name);
        }
        results.push({
            externalId: String(row.id), title: row.title, author: authors.join(", ") || null,
            isbn: await host.isbn(row.isbn_13) ?? await host.isbn(row.isbn_10),
            language: row.language?.language, publisher: row.publisher?.name, year: row.release_year,
            coverUrl: row.image?.url, format: row.edition_format, details: { authors },
            sourceUrl: row.book?.slug ? "https://hardcover.app/books/" + encodeURIComponent(row.book.slug) + "/editions" : null
        });
    }
    if (operation === "editionResolve") {
        if (!/^[1-9]\d*$/.test(input.externalId) || Number(input.externalId) > 2147483647) return [];
        const id = Number(input.externalId);
        const data = await call(`query ResolveEdition($id: Int!) {
            editions_by_pk(id: $id) { ...EditionFields }
        } ${fields}`, { id });
        if (data.editions_by_pk?.id === id) await add(data.editions_by_pk);
        return results;
    }
    const limit = Math.min(5, input.limit);
    const data = await call(`query SearchBooks($query: String!, $limit: Int!) {
        search(query: $query, query_type: "Book", per_page: $limit) { ids error }
    }`, { query: [input.title, input.author].filter(Boolean).join(" "), limit });
    if (data.search?.error) return await host.fail();
    const ids = [...new Set((data.search?.ids ?? []).filter(id => Number.isInteger(id) && id > 0))].slice(0, limit);
    if (!ids.length) return [];
    const matches = await call(`query SearchEditions($ids: [Int!]!, $limit: Int!) {
        books(where: {id: {_in: $ids}}) {
            id
            editions(limit: $limit, order_by: [{score: desc}, {id: asc}]) { ...EditionFields }
        }
    } ${fields}`, { ids, limit: Math.ceil(input.limit / ids.length) });
    for (const id of ids) for (const work of matches.books ?? []) {
        if (work.id === id) for (const edition of work.editions ?? []) {
            await add(edition);
            if (results.length === input.limit) return results;
        }
    }
    return results;
}
