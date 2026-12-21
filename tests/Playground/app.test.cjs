const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const script = fs.readFileSync(path.join(__dirname, '../../src/McpIt/Playground/app.js'), 'utf8');

function element() {
    return {
        dataset: {}, children: [], value: '', textContent: '', validity: {},
        addEventListener(event, callback) { this[event] = callback; },
        setAttribute(name, value) { this[name] = value; },
        get valueAsNumber() { return Number(this.value); },
        reportValidity() { return true; },
        append(...children) { this.children.push(...children); },
        replaceChildren() { this.children = []; }
    };
}

async function setup(refresh) {
    const ui = {};
    const document = {
        body: element(), createElement: element,
        getElementById(id) { return ui[id] = element(); }
    };
    const tool = { name: 'lookup', annotations: { readOnlyHint: true },
        inputSchema: { properties: { id: { type: 'integer' }, data: { type: 'object' } } } };
    const client = {
        calls: [], lists: 0,
        async list() { return ++this.lists === 1 ? [tool] : refresh(tool); },
        async call(name, args) {
            this.calls.push(args);
            this.listChanged = !!refresh;
            return { content: ['saved result'] };
        }
    };
    vm.runInNewContext(script, { document, window: element(), createMcpClient: () => client,
        AbortController, performance, setTimeout, clearTimeout });
    await new Promise(resolve => setImmediate(resolve));
    return { ui, client, id: ui.fields.children[0].children[1], data: ui.fields.children[1].children[1] };
}

test('numeric fields and nested JSON reject unsafe numbers before dispatch', async () => {
    const { ui, client, id, data } = await setup();
    for (const value of ['9007199254740993', '-9007199254740992']) {
        id.value = value;
        await ui.run.click();
        assert.match(ui.message.textContent, /safe range/);
    }
    id.value = '9007199254740991';
    data.value = '{"items":[{"id":9007199254740993}]}';
    await ui.run.click();
    assert.equal(client.calls.length, 0);
    data.value = '{}';
    await ui.run.click();
    assert.equal(client.calls[0].id, Number.MAX_SAFE_INTEGER);
});

test('raw JSON rejects unsafe nested integers, allows strings and safe boundaries', async () => {
    const { ui, client } = await setup();
    ui.raw.checked = true;
    ui.arguments.value = '{"data":{"ids":[-9007199254740993]}}';
    await ui.run.click();
    assert.match(ui.message.textContent, /safe range/);
    assert.equal(client.calls.length, 0);
    ui.arguments.value = '{"id":-9007199254740991,"data":{"id":"9007199254740993"}}';
    await ui.run.click();
    assert.equal(client.calls[0].id, Number.MIN_SAFE_INTEGER);
    assert.equal(client.calls[0].data.id, '9007199254740993');
});

test('automatic refresh keeps selection, field values, filter and result', async () => {
    const { ui, client, id } = await setup(tool => [{ name: 'lookupMore' }, { ...tool }]);
    ui.search.value = 'look';
    id.value = '42';
    await ui.run.click();
    assert.equal(client.lists, 2);
    assert.equal(ui.search.value, 'look');
    assert.equal(ui.tools.children.length, 2);
    assert.equal(ui.tools.children[1]['aria-pressed'], 'true');
    assert.equal(ui.fields.children[0].children[1].value, '42');
    assert.match(ui.result.textContent, /saved result/);
});

test('refresh failure does not replay or obscure a completed call', async () => {
    const { ui, client } = await setup(() => { throw new Error('failed'); });
    await ui.run.click();
    assert.equal(client.calls.length, 1);
    assert.match(ui.message.textContent, /Refresh to retry/);
    assert.match(ui.result.textContent, /saved result/);
});

test('removed tool cannot be rerun until another selection', async () => {
    const { ui } = await setup(() => [{ name: 'other' }]);
    await ui.run.click();
    assert.equal(ui.run.disabled, true);
    assert.match(ui.result.textContent, /saved result/);
    ui.tools.children[0].click();
    assert.equal(ui.run.disabled, false);
});
