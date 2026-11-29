(() => {
    const portugueseMonths = ["janeiro", "fevereiro", "março", "abril", "maio", "junho",
        "julho", "agosto", "setembro", "outubro", "novembro", "dezembro"];
    const englishMonths = ["january", "february", "march", "april", "may", "june",
        "july", "august", "september", "october", "november", "december"];

    function isbn10CheckDigit(prefix) {
        const sum = [...prefix].reduce((total, digit, index) => total + Number(digit) * (10 - index), 0);
        const check = (11 - sum % 11) % 11;
        return check === 10 ? "X" : String(check);
    }

    function isbn13CheckDigit(prefix) {
        const sum = [...prefix].reduce((total, digit, index) => total + Number(digit) * (index % 2 ? 3 : 1), 0);
        return String((10 - sum % 10) % 10);
    }

    function normalizeIsbn(value) {
        if (typeof value !== "string" && !Number.isSafeInteger(value)) return null;
        const isbn = String(value).replace(/[- ]/g, "").toUpperCase();
        if (/^[0-9]{9}[0-9X]$/.test(isbn) && isbn[9] === isbn10CheckDigit(isbn.slice(0, 9))) {
            const prefix = "978" + isbn.slice(0, 9);
            return prefix + isbn13CheckDigit(prefix);
        }
        return /^(978|979)[0-9]{10}$/.test(isbn) && isbn[12] === isbn13CheckDigit(isbn.slice(0, 12)) ? isbn : null;
    }

    function toIsbn10(value) {
        const isbn = normalizeIsbn(value);
        if (!isbn?.startsWith("978")) return null;
        const prefix = isbn.slice(3, 12);
        return prefix + isbn10CheckDigit(prefix);
    }

    function isoDate(year, month, day) {
        const leap = year % 4 === 0 && (year % 100 !== 0 || year % 400 === 0);
        const days = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
        if (year < 1 || month < 1 || month > 12 || day < 1 || day > days[month - 1]) return undefined;
        return String(year).padStart(4, "0") + "-" + String(month).padStart(2, "0") + "-" + String(day).padStart(2, "0");
    }

    function parseDate(value, format = "iso") {
        if (typeof value !== "string") return undefined;
        const date = value.trim().toLowerCase();
        const iso = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
        if (iso) return isoDate(Number(iso[1]), Number(iso[2]), Number(iso[3]));

        if (format === "pt-PT") {
            const numeric = /^(\d{2})\/(\d{2})\/(\d{4})$/.exec(date);
            if (numeric) return isoDate(Number(numeric[3]), Number(numeric[2]), Number(numeric[1]));
            const partial = /^(\d{4})(?:-(\d{2}))?$/.exec(date);
            if (partial) return isoDate(Number(partial[1]), Number(partial[2] ?? 1), 1);
            const written = /^(?:(\d{1,2}) )?([a-zç]+) (\d{4})$/.exec(date.replace(/ de /g, " "));
            if (written) {
                const month = portugueseMonths.indexOf(written[2] === "marco" ? "março" : written[2]) + 1;
                return isoDate(Number(written[3]), month, Number(written[1] ?? 1));
            }
        }

        if (format === "en-US") {
            const written = /^([a-z]+)\s+(\d{1,2}),?\s+(\d{4})$/.exec(date);
            if (written)
                return isoDate(Number(written[3]), englishMonths.indexOf(written[1]) + 1, Number(written[2]));
        }

        return undefined;
    }

    function authorKey(value) {
        return (value ?? "").normalize("NFD").toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");
    }

    function biographyText(value) {
        const text = value?.replace(/\s+/g, " ").trim();
        return text && text.length <= 16384 ? text : null;
    }

    return Object.freeze({ normalizeIsbn, toIsbn10, parseDate, authorKey, biographyText });
})()
