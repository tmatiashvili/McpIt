"use strict";

function createMcpClient(path) {
    const endpoint = new URL(path, location.href);
    if (endpoint.origin !== location.origin || !/^https?:$/.test(endpoint.protocol) ||
        endpoint.username || endpoint.password) {
        throw new Error("The MCP endpoint must be on this site's origin.");
    }

    const version = "2025-11-25";
    const options = { mode: "same-origin", credentials: "same-origin", redirect: "error", cache: "no-store" };
    let nextId = 1;
    let current;

    function result(message, id) {
        if (message?.jsonrpc !== "2.0" || message.id !== id)
            throw new Error("MCP response did not match the request ID.");
        if (message.error)
            throw new Error(`MCP error ${message.error.code}: ${message.error.message}`);
        if (!message.result || typeof message.result !== "object")
            throw new Error("Missing MCP result.");
        return message.result;
    }

    async function readStream(body, id, session) {
        if (!body) throw new Error("Missing MCP event stream.");
        const reader = body.getReader();
        const decoder = new TextDecoder();
        let buffer = "";
        let data = [];
        try {
            while (true) {
                const { done, value } = await reader.read();
                buffer += decoder.decode(value, { stream: !done });
                // Keep a trailing CR until we know whether the next chunk starts with LF.
                let end;
                while ((end = buffer.search(/[\r\n]/)) !== -1) {
                    if (!done && end === buffer.length - 1 && buffer[end] === "\r") break;
                    const line = buffer.slice(0, end);
                    buffer = buffer.slice(end + (buffer.startsWith("\r\n", end) ? 2 : 1));
                    if (line === "" && data.length) {
                        const text = data.join("\n");
                        data = [];
                        if (!text.trim()) continue;
                        const message = JSON.parse(text);
                        if (message?.jsonrpc === "2.0" && message.method === "notifications/tools/list_changed" &&
                            !("id" in message)) session.listChanged = true;
                        if (message?.id === id && !("method" in message)) return result(message, id);
                    } else if (line === "data" || line.startsWith("data:")) {
                        data.push(line.slice(5).replace(/^ /, ""));
                    }
                }
                if (done) throw new Error("MCP stream ended before the matching response arrived.");
            }
        } finally {
            await reader.cancel().catch(() => {});
        }
    }

    function headers(session) {
        const values = { Accept: "application/json, text/event-stream" };
        if (session.id) values["Mcp-Session-Id"] = session.id;
        if (session.version) values["MCP-Protocol-Version"] = session.version;
        return values;
    }

    async function send(session, method, params, signal) {
        const id = method === "notifications/initialized" ? undefined : nextId++;
        const response = await fetch(endpoint.href, {
            ...options, method: "POST", signal,
            headers: { ...headers(session), "Content-Type": "application/json" },
            body: JSON.stringify({ jsonrpc: "2.0", id, method, params })
        });
        if (!response.ok) {
            if (response.status === 404 && session.id) {
                if (current === session) current = undefined;
                throw new Error("MCP session expired (HTTP 404). Refresh the tool list to reconnect.");
            }
            throw new Error(`${method} failed (HTTP ${response.status} ${response.statusText}).`);
        }
        if (id === undefined) return;
        if (method === "initialize") session.id = response.headers.get("Mcp-Session-Id");
        const type = response.headers.get("Content-Type")?.split(";")[0].trim().toLowerCase();
        if (type === "text/event-stream") return readStream(response.body, id, session);
        if (type === "application/json") return result(await response.json(), id);
        throw new Error(`Unexpected MCP response type: ${type || "missing Content-Type"}.`);
    }

    async function initialize(session, signal) {
        const info = await send(session, "initialize", {
            protocolVersion: version, capabilities: {},
            clientInfo: { name: "McpIt Playground", version: "1.0" }
        }, signal);
        if (![version, "2025-06-18", "2025-03-26"].includes(info.protocolVersion))
            throw new Error(`Unsupported MCP protocol version: ${info.protocolVersion}.`);
        session.version = info.protocolVersion;
        await send(session, "notifications/initialized", undefined, signal);
    }

    async function connect(signal) {
        if (!current) {
            const session = current = {};
            session.ready = initialize(session, signal).catch(error => {
                if (current === session) current = undefined;
                throw error;
            });
        }
        const session = current;
        await session.ready;
        if (current !== session) throw new Error("MCP session closed.");
        return session;
    }

    return {
        get listChanged() { return current?.listChanged === true; },
        async list(signal) {
            const session = await connect(signal);
            const tools = [];
            const seen = new Set();
            let cursor;
            do {
                const page = await send(session, "tools/list", { cursor }, signal);
                if (!Array.isArray(page.tools)) throw new Error("Invalid MCP tool list.");
                for (const tool of page.tools) tools.push(tool);
                cursor = page.nextCursor;
                if (cursor == null) break;
                if (typeof cursor !== "string" || seen.has(cursor))
                    throw new Error("Invalid or repeated MCP pagination cursor.");
                seen.add(cursor);
            } while (true);
            session.listChanged = false;
            return tools;
        },
        async call(name, args, signal) {
            const session = await connect(signal);
            return send(session, "tools/call", { name, arguments: args }, signal);
        },
        async close() {
            const session = current;
            current = undefined;
            if (session?.id) {
                // Session termination is optional and some servers return 405.
                await fetch(endpoint.href, {
                    ...options, method: "DELETE", headers: headers(session), keepalive: true
                }).catch(() => {});
            }
        }
    };
}
