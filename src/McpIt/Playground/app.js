(() => {
  'use strict';
  const client = createMcpClient(document.body.dataset.endpoint);
  const byId = id => document.getElementById(id);
  const ui = Object.fromEntries(('status refresh search count tools workspace empty name description hints fields ' +
    'raw arguments schema run cancel result timing copy message').split(' ').map(id => [id, byId(id)]));
  const pretty = value => JSON.stringify(value, null, 2);
  const isObject = value => value !== null && typeof value === 'object' && !Array.isArray(value);
  const element = (tag, text, className) => {
    const node = document.createElement(tag);
    if (text !== undefined) node.textContent = text;
    if (className) node.className = className;
    return node;
  };

  let tools = [], selected = null, controls = [], active = null;
  function status(text, state) {
    ui.status.textContent = text;
    ui.status.dataset.state = state;
  }

  function busy(controller) {
    active = controller;
    ui.cancel.hidden = !active;
    ui.cancel.disabled = false;
    for (const node of [ui.run, ui.raw, ui.arguments, ui.refresh, ui.search,
      ...ui.tools.children, ...controls.map(c => c.input)]) node.disabled = !!active;
  }

  function clearOutput() {
    ui.result.textContent = ui.timing.textContent = ui.message.textContent = '';
    ui.copy.disabled = true;
    ui.copy.textContent = 'Copy';
    if (ui.status.textContent === 'Tool error') status('Connected', 'ready');
    delete ui.result.dataset.state;
  }

  function renderTools() {
    const query = ui.search.value.trim().toLowerCase();
    const matches = tools.filter(t => (t.name + ' ' + (t.description || '')).toLowerCase().includes(query));
    ui.count.textContent = query ? matches.length + ' / ' + tools.length : tools.length;
    ui.tools.replaceChildren();
    for (const tool of matches) {
      const button = element('button', tool.name, 'tool');
      button.type = 'button';
      button.setAttribute('aria-pressed', String(tool === selected));
      button.addEventListener('click', () => {
        if (active || selected === tool) return;
        select(tool);
        for (const item of ui.tools.children) item.setAttribute('aria-pressed', String(item === button));
      });
      ui.tools.append(button);
    }
    if (!matches.length && tools.length) ui.tools.append(element('p', 'No matching tools.'));
  }

  function field(key, schema, required, index) {
    const variants = schema.anyOf || schema.oneOf;
    const kinds = Array.isArray(schema.type) ? schema.type :
      Array.isArray(variants) ? variants.map(v => v.type) : [schema.type];
    const types = kinds.filter(t => t !== 'null');
    const type = types.length === 1 ? types[0] : 'json';
    const choices = Array.isArray(schema.enum) ? schema.enum : type === 'boolean' ? [true, false] : null;
    const numeric = type === 'integer' || type === 'number';
    const json = !choices && !numeric && type !== 'string';
    const input = element(choices ? 'select' : json ? 'textarea' : 'input');
    input.id = 'arg-' + index;
    input.required = required;
    if (choices) {
      input.add(new Option(required ? 'Choose a value' : 'Omit', ''));
      choices.forEach((v, i) => input.add(new Option(String(v), String(i))));
    } else if (numeric) {
      input.type = 'number';
      input.step = type === 'integer' ? '1' : 'any';
      if (schema.minimum != null) input.min = schema.minimum;
      if (schema.maximum != null) input.max = schema.maximum;
    } else if (json) {
      input.rows = 4;
      input.placeholder = type === 'array' ? '[]' : type === 'object' ? '{}' : 'JSON value';
    } else if (schema.maxLength >= 0) input.maxLength = schema.maxLength;
    const row = element('div', undefined, 'field');
    const label = element('label', key + ' · ' + (type || 'JSON') + (required ? ' (required)' : ' (optional)'));
    label.htmlFor = input.id;
    row.append(label, input);
    if (schema.description) {
      const help = element('small', schema.description);
      help.id = input.id + '-help';
      input.setAttribute('aria-describedby', help.id);
      row.append(help);
    }
    ui.fields.append(row);

    function encode(value) {
      if (value === undefined) return '';
      if (choices) {
        const i = choices.findIndex(v => JSON.stringify(v) === JSON.stringify(value));
        if (i >= 0) return String(i);
      } else if (json) return pretty(value);
      else if (numeric && typeof value === 'number') return String(value);
      else if (!numeric && typeof value === 'string' && value && !/[\r\n]/.test(value)) return value;
      throw new Error(key + ' cannot be represented in fields. Keep JSON mode or change the value.');
    }
    if (schema.default !== undefined) {
      try { input.value = encode(schema.default); } catch { /* Let the user supply the value. */ }
    }
    return { key, input, required, encode, read() {
      if (input.validity.badInput) throw new Error(key + ' must be a number.');
      if (!input.value) return undefined;
      if (choices) return choices[Number(input.value)];
      if (numeric) return input.valueAsNumber;
      if (!json) return input.value;
      try { return JSON.parse(input.value); }
      catch { throw new Error(key + ' must contain valid JSON.'); }
    } };
  }

  // JSON.parse and numeric inputs both convert integer IDs to doubles. Reject
  // rounded values before switching modes or dispatching, including nested IDs.
  function validateNumbers(value) {
    if (typeof value === 'number' && (!Number.isFinite(value) ||
        (Number.isInteger(value) && !Number.isSafeInteger(value))))
      throw new Error('Number outside the safe range. Use integers from -9007199254740991 to 9007199254740991.');
    if (value && typeof value === 'object')
      for (const item of Object.values(value)) validateNumbers(item);
  }

  function fromFields() {
    const args = Object.create(null);
    for (const control of controls) {
      const value = control.read();
      if (value !== undefined) args[control.key] = value;
    }
    validateNumbers(args);
    return args;
  }

  function fromJson() {
    let args;
    try { args = JSON.parse(ui.arguments.value); }
    catch { throw new Error('Enter valid JSON arguments.'); }
    if (!isObject(args)) throw new Error('Arguments must be a JSON object.');
    validateNumbers(args);
    return args;
  }

  function toggleMode() {
    try {
      if (ui.raw.checked) ui.arguments.value = pretty(fromFields());
      else {
        const args = fromJson();
        const keys = new Set(controls.map(c => c.key));
        if (Object.keys(args).some(k => !keys.has(k)))
          throw new Error('Extra arguments require JSON mode. Remove them to use fields.');
        const values = controls.map(c => c.encode(Object.hasOwn(args, c.key) ? args[c.key] : undefined));
        controls.forEach((c, i) => { c.input.value = values[i]; });
      }
      ui.message.textContent = '';
      ui.fields.hidden = ui.raw.checked;
      ui.arguments.hidden = !ui.raw.checked;
    } catch (error) {
      ui.raw.checked = !ui.raw.checked;
      ui.message.textContent = error.message;
    }
  }

  function select(tool) {
    selected = tool;
    ui.run.disabled = !tool;
    ui.workspace.hidden = !tool;
    ui.empty.hidden = !!tool;
    controls = [];
    ui.fields.replaceChildren();
    clearOutput();
    if (!tool) return;
    ui.name.textContent = tool.name;
    ui.description.textContent = tool.description || 'No description provided.';
    ui.hints.replaceChildren();
    const hints = tool.annotations || {};
    if (hints.readOnlyHint) ui.hints.append(element('span', 'Read-only', 'badge'));
    if (hints.destructiveHint) ui.hints.append(element('span', 'Destructive', 'badge destructive'));
    if (hints.idempotentHint) ui.hints.append(element('span', 'Idempotent', 'badge'));
    const schema = tool.inputSchema || {};
    ui.schema.textContent = pretty({ inputSchema: schema, outputSchema: tool.outputSchema });
    const required = new Set(schema.required || []);
    controls = Object.entries(schema.properties || {}).map(([k, v], i) => field(k, v || {}, required.has(k), i));
    if (!controls.length) ui.fields.append(element('p', 'No named arguments.'));
    ui.raw.checked = ui.fields.hidden = false;
    ui.arguments.hidden = true;
    ui.arguments.value = '{}';
  }

  async function refreshInventory(signal) {
    try {
      const inventory = await client.list(signal);
      signal.throwIfAborted();
      tools = inventory;
      // Keep the form and last result intact. If the tool changed, require a
      // fresh selection before another run with potentially stale inputs.
      const updated = tools.find(t => t.name === selected.name);
      if (updated && pretty(updated.inputSchema) === pretty(selected.inputSchema) &&
          pretty(updated.annotations) === pretty(selected.annotations)) {
        selected = updated;
        ui.description.textContent = updated.description || 'No description provided.';
        ui.schema.textContent = pretty({ inputSchema: updated.inputSchema || {}, outputSchema: updated.outputSchema });
      } else {
        selected = null;
        ui.message.textContent += ' The selected tool changed or was removed. Select a tool to run again.';
      }
      renderTools();
    } catch {
      ui.message.textContent += ' Could not update the tool list. Refresh to retry.';
    }
  }

  async function execute(listing) {
    if (active || (!listing && !selected)) return;
    let args;
    if (!listing) {
      try {
        args = ui.raw.checked ? fromJson() : fromFields();
        for (const key of selected.inputSchema?.required || [])
          if (!Object.hasOwn(args, key)) throw new Error(key + ' is required.');
        if (!ui.raw.checked && controls.some(c => !c.input.reportValidity())) return;
        for (const [key, value] of Object.entries(args)) {
          const s = selected.inputSchema?.properties?.[key];
          if (!s) continue;
          const valid = t => t === 'integer' ? Number.isInteger(value) : t === 'array' ? Array.isArray(value)
            : t === 'object' ? isObject(value) : t === 'null' ? value === null : typeof value === t;
          if (s.type && ![s.type].flat().some(valid)) throw new Error(key + ' must be ' + s.type + '.');
          if (Array.isArray(s.enum) && !s.enum.some(v => JSON.stringify(v) === JSON.stringify(value)))
            throw new Error(key + ' must be an allowed value.');
          if (typeof value === 'string' && (value.length < s.minLength || value.length > s.maxLength))
            throw new Error(key + ' has an invalid length.');
          if (typeof value === 'number' && (value < s.minimum || value > s.maximum))
            throw new Error(key + ' is outside its allowed range.');
        }
      } catch (error) {
        ui.message.textContent = error.message;
        return;
      }
      const hints = selected.annotations || {};
      if ((hints.readOnlyHint !== true || hints.destructiveHint === true) &&
          !window.confirm('This tool may change data. Run ' + selected.name + '?')) return;
    }
    clearOutput();
    const controller = new AbortController();
    busy(controller);
    const started = performance.now();
    const timer = setTimeout(() => controller.abort(new DOMException('Timed out', 'TimeoutError')), 30000);
    status(listing ? 'Loading tools…' : 'Running…', 'loading');
    try {
      if (listing) {
        const inventory = await client.list(controller.signal);
        controller.signal.throwIfAborted();
        tools = inventory;
        ui.search.value = '';
        select(tools[0]);
        renderTools();
        if (!tools.length) ui.empty.textContent = 'No tools advertised.';
        status('Connected', 'ready');
      } else {
        const result = await client.call(selected.name, args, controller.signal);
        controller.signal.throwIfAborted();
        ui.result.textContent = pretty(result);
        ui.result.dataset.state = result.isError ? 'error' : 'success';
        ui.copy.disabled = false;
        status(result.isError ? 'Tool error' : 'Connected', result.isError ? 'error' : 'ready');
        if (result.isError) ui.message.textContent = 'The tool returned an error.';
        if (client.listChanged) {
          ui.timing.textContent = Math.round(performance.now() - started) + ' ms';
          await refreshInventory(controller.signal);
        }
      }
    } catch (error) {
      const failed = controller.signal.aborted
        ? controller.signal.reason.name === 'TimeoutError' ? 'Timed out' : 'Canceled'
        : 'Request failed';
      status(failed, 'error');
      const message = controller.signal.aborted
        ? failed + (listing ? '.' : '. The tool may still run on the server.')
        : error.message || failed;
      ui.message.textContent = message;
      if (!selected) ui.empty.textContent = 'Check the endpoint and refresh to retry.';
    } finally {
      clearTimeout(timer);
      if (!listing && !ui.timing.textContent) ui.timing.textContent = Math.round(performance.now() - started) + ' ms';
      busy(null);
      ui.run.disabled = !selected;
    }
  }

  ui.refresh.addEventListener('click', () => execute(true));
  ui.search.addEventListener('input', renderTools);
  ui.raw.addEventListener('change', toggleMode);
  ui.fields.addEventListener('input', clearOutput);
  ui.arguments.addEventListener('input', clearOutput);
  ui.run.addEventListener('click', () => execute(false));
  ui.cancel.addEventListener('click', () => active?.abort());
  ui.copy.addEventListener('click', async () => {
    const text = ui.result.textContent;
    try {
      await navigator.clipboard.writeText(text);
      if (text === ui.result.textContent) {
        ui.copy.textContent = 'Copied';
        setTimeout(() => { ui.copy.textContent = 'Copy'; }, 1500);
      }
    }
    catch {
      if (text === ui.result.textContent) ui.message.textContent = 'Clipboard unavailable. Select the result to copy it.';
    }
  });
  window.addEventListener('pagehide', () => {
    active?.abort();
    client.close().catch(() => {});
  });
  execute(true);
})();
