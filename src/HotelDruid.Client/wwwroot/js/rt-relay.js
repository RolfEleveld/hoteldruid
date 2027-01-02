window.hotelDruidRtRelay = {
    send: async function (url, method, contentType, headers, body) {
        const hdrs = Object.assign({}, headers || {});
        if (contentType) {
            hdrs["Content-Type"] = contentType;
        }
        const resp = await fetch(url, {
            method: method || "POST",
            headers: hdrs,
            body: body
        });
        const text = await resp.text();
        return { status: resp.status, body: text };
    }
};
