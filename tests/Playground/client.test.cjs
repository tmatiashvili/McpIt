const test = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const fs = require("node:fs");
const path = require("node:path");
const script = fs.readFileSync(path.join(__dirname, "../../src/McpIt/Playground/client.js"), "utf8");

function setup(reply) {
    const requests = [];
    const location = new URL("https://example.org/playground");
    const fetch = async (url, opts) => {
        assert.equal(url, "https://example.org/mcp");
        assert.equal(opts.redirect, "error");
        assert.equal(opts.mode, "same-origin");
        assert.equal(opts.credentials, "same-origin");
        const msg = opts.body && JSON.parse(opts.body);
        requests.push(msg?.method || opts.method);
        const json = (result, headers) => Response.json({ jsonrpc: "2.0", id: msg.id, result }, { headers });
        if (msg?.method === "initialize") {
            assert.equal(msg.params.protocolVersion, "2025-11-25");
            return json({ protocolVersion: "2025-06-18" }, { "Mcp-Session-Id": "session" });
        }
        assert.equal(opts.headers["Mcp-Session-Id"], "session");
        assert.equal(opts.headers["MCP-Protocol-Version"], "2025-06-18");
        if (msg?.method === "notifications/initialized" || !msg) {
            assert.equal(msg?.id, undefined);
            return new Response(null, { status: 202 });
        }
        return reply(msg, json);
    };
    const create = vm.runInNewContext(script + "\ncreateMcpClient", { URL, location, fetch, TextDecoder });
    return { create, client: create("/mcp"), requests };
}

test("rejects foreign endpoints before connecting", () => {
    const { create } = setup();
    assert.throws(() => create("//other.example/mcp"), /origin/);
});

test("lists every page in a single negotiated session and closes it", async () => {
    const { client, requests } = setup(({ params }, json) => params.cursor === "next"
        ? json({ tools: [{ name: "b" }] })
        : json({ tools: [{ name: "a" }], nextCursor: "next" }));
    assert.equal((await client.list()).map(t => t.name).join(","), "a,b");
    await client.close();
    assert.deepEqual(requests, ["initialize", "notifications/initialized", "tools/list", "tools/list", "DELETE"]);
});

test("reads split SSE events, ignoring unrelated responses and preserving tool errors", async () => {
    const { client } = setup(({ id, params }) => {
        assert.deepEqual(params, { name: "demo", arguments: { a: 1 } });
        const body = new ReadableStream({
            start(controller) {
                for (const part of [': keepalive\r\n\r\ndata: {"id":99}\n\n', 'data: {"jsonrpc":"2.0",\r',
                    '\ndata: "id":' + id + ',"result":{"isError":true}}\r\n\r', '\n'])
                    controller.enqueue(new TextEncoder().encode(part));
            }
        });
        return new Response(body, { headers: { "Content-Type": "text/event-stream; charset=utf-8" } });
    });
    assert.equal((await client.call("demo", { a: 1 })).isError, true);
});

test("stale sessions reconnect on the next request without replaying calls", async () => {
    const { client, requests } = setup(({ method }, json) => method === "tools/call"
        ? new Response(null, { status: 404 }) : json({ tools: [] }));
    await assert.rejects(client.call("demo", {}), /expired/);
    await client.list();
    assert.equal(requests.filter(x => x === "initialize").length, 2);
    assert.equal(requests.filter(x => x === "tools/call").length, 1);
});

test("rejects repeated cursors and mismatched IDs", async () => {
    await assert.rejects(setup((_, json) => json({ tools: [], nextCursor: "x" })).client.list(), /repeated/);
    await assert.rejects(setup(() => Response.json({ jsonrpc: "2.0", id: 999, result: {} })).client.list(), /request ID/);
});

test("coalesces list_changed events until a successful inventory refresh", async () => {
    const { client } = setup(({ method, id }, json) => {
        if (method === "tools/list") return json({ tools: [] });
        const event = 'data: {"jsonrpc":"2.0","method":"notifications/tools/list_changed"}\n\n';
        return new Response(event.repeat(2) + 'data: {"jsonrpc":"2.0","id":' + id + ',"result":{}}\n\n',
            { headers: { "Content-Type": "text/event-stream" } });
    });
    await client.call("search_tools", {});
    assert.equal(client.listChanged, true);
    await client.list();
    assert.equal(client.listChanged, false);
});
