#!/usr/bin/env node
// Exercise the real bundled editor and the Uno bridge, with the host clipboard protocol mocked.
const fs = require('fs');
const http = require('http');
const os = require('os');
const path = require('path');
const { spawn } = require('child_process');

const root = path.resolve(__dirname, '../Typedown.Uno/Assets/Editor');
const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'typedown-copy-'));
const server = http.createServer((req, res) => {
  const file = path.resolve(root, '.' + decodeURIComponent(req.url.split('?')[0]));
  if (!file.startsWith(root + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) {
    res.statusCode = 404; res.end(); return;
  }
  fs.createReadStream(file).pipe(res);
});

const preload = `(() => {
  const listeners = [], previous = {};
  window.__last = {}; window.__rich = []; window.__copiedText = ''; window.__copyId = null; window.__messages = []; window.__invokes = [];
  // Each right-click as the page saw it, for a menu that came out wrong: what was pressed, whether it was still in the
  // page, and what is under the pointer by the contextmenu.
  window.__contextLog = [];
  const place = el => el ? el.nodeName + (el.closest && el.closest('figure[data-role]') ? ' in ' + el.closest('figure[data-role]').dataset.role : '') : null;
  addEventListener('mousedown', e => {
    if (e.button !== 2) return;
    window.__pressedOn = !!(window.__pressFor && e.target.closest && e.target.closest(window.__pressFor));
    window.__contextLog.push({ down: place(e.target), x: e.clientX, y: e.clientY, on: window.__pressedOn });
  }, true);
  addEventListener('contextmenu', e => window.__contextLog.push({ menu: place(e.target), connected: e.target.isConnected, under: place(document.elementFromPoint(e.clientX, e.clientY)) }), true);
  const deliver = value => listeners.forEach(fn => fn({ data: JSON.stringify(value) }));
  const answers = {
    GetSettings: { markdown: '# Blocks\\n\\nSee [Typedown](https://example.com/td) here.\\n\\n![pic](pics/a%20b.png) and ![web](https://example.com/w.png)\\n\\n\`\`\`js\\nlet x = 1\\n\`\`\`\\n\\n| Name | Value |\\n| --- | --- |\\n| Alpha | **Bold** |\\n\\n\`\`\`mermaid\\ngraph TD\\nA-->B\\n\`\`\`\\n\\n\`\`\`mermaid\\neventmodeling\\ntimeframe 01 ui CartUI\\ntimeframe 02 command AddItem\\ntimeframe 03 event ItemAdded\\n\`\`\`\\n\\n\`\`\`mermaid\\njourney\\n    title My working day\\n    section Go to work\\n      Make tea: 5: Me\\n\`\`\`\\n', sourceCode: false, readOnly: false, fontSize: 16, lineHeight: 1.6,
      editorAreaWidth: '900px', tabSize: 4, textDirection: 'auto', mermaidRenderer: 'pele', preferLooseListItem: true,
      listIndentation: '1', tableAlignColumns: false, basePath: '/tmp', loadId: 1 },
    GetCurrentTheme: { theme: 'Light', accentColor: { r: 0, g: 120, b: 212, a: 1 },
      background: { R: 249, G: 249, B: 249, A: 1 } },
    ContentLoaded: '', GetStringResources: {}
  };
  window.chrome = { webview: {
    addEventListener: (_type, fn) => listeners.push(fn),
    removeEventListener: (_type, fn) => { const i = listeners.indexOf(fn); if (i >= 0) listeners.splice(i, 1); },
    dispatchEvent: event => listeners.forEach(fn => fn(event)),
    postMessage: raw => {
      const m = JSON.parse(raw);
      if (m.type === 'invoke') {
        window.__invokes.push({ name: m.name, args: m.args });
        let value = answers[m.name] ?? null;
        if (m.name === 'BeginRichCopy') { window.__copyId = m.args.id; window.__copiedText = ''; value = true; }
        if (m.name === 'SetClipboard' && m.args.type === 'text/plain') window.__copiedText = m.args.data;
        if (m.name === 'CopiedBlockSource') { value = m.args.id === window.__copyId ? window.__copiedText : ''; window.__copyId = null; }
        if (m.name === 'CopyRichBlock' || m.name === 'CopyBlock') { window.__rich.push(m.args); value = true; }
        setTimeout(() => window.__unoDeliver(JSON.stringify({ name: m.id, args: { code: 0, data: value } })), 0);
      } else if (m.type === 'diffmsg') {
        const old = previous[m.name] || '';
        previous[m.name] = m.diff ? old.slice(0, m.start) + m.args + old.slice(m.end) : m.args;
        window.__last[m.name] = JSON.parse(previous[m.name]);
      } else if (m.type === 'message') {
        window.__messages.push(m);
      }
    }
  } };
})();`;

(async () => {
  let chrome, socket;
  try {
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    chrome = spawn(process.env.CHROME || '/opt/google/chrome/chrome', [
      '--headless=new', '--no-sandbox', '--disable-gpu', '--disable-dev-shm-usage',
      '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'
    ], { stdio: 'ignore' });
    const portFile = path.join(profile, 'DevToolsActivePort');
    // A CI runner's first Chrome can take well over 10 s to listen (linux-x64 on GitHub's runner did not, at 10 s).
    for (let i = 0; i < 300 && !fs.existsSync(portFile); i++) await new Promise(r => setTimeout(r, 100));
    if (!fs.existsSync(portFile)) throw new Error('Chrome did not start');
    const port = Number(fs.readFileSync(portFile, 'utf8').split('\n')[0]);
    const pages = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
    socket = new WebSocket(pages.find(t => t.type === 'page').webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
    let serial = 0;
    const pending = new Map();
    socket.onmessage = event => {
      const m = JSON.parse(event.data);
      if (!m.id) return;
      const p = pending.get(m.id); pending.delete(m.id);
      if (m.error) p.reject(new Error(m.error.message)); else p.resolve(m.result);
    };
    const cdp = (method, params = {}) => new Promise((resolve, reject) => {
      const id = ++serial; pending.set(id, { resolve, reject });
      socket.send(JSON.stringify({ id, method, params }));
    });
    const run = async expression => {
      const r = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
      if (r.exceptionDetails) throw new Error(r.exceptionDetails.text);
      return r.result.value;
    };
    const wait = async (label, expression) => {
      for (let i = 0; i < 80; i++) {
        if (await run(expression)) return;
        await new Promise(r => setTimeout(r, 100));
      }
      throw new Error('Timed out: ' + label + ' (' + JSON.stringify(await run('({ invokes:window.__invokes?.slice(-5).map(x => x.name), copyError:window.__unoRichCopyError, trace:window.__unoRichCopyTrace, richCount:window.__rich?.length, menu:Array.from(document.querySelectorAll("#uno-context-menu > div[data-item]")).filter(r => r.offsetParent).map(r => r.dataset.item) })')) + ')');
    };
    // The table's own item, chosen by its name as a reader would (not the menu's first row, whatever that is).
    const contextCopy = async selector => {
      await rightClick(selector);
      await choose('Copy table');
    };
    // Real mouse input (Chrome's own events: the right button's mousedown, then contextmenu as on Linux).
    const mouse = async (type, x, y, button = 'left') =>
      cdp('Input.dispatchMouseEvent', { type, x, y, button: type === 'mouseMoved' ? 'none' : button, clickCount: 1 });
    // The point to press: taken once the element has stayed put for two frames and the point is on it. Diagrams drawn
    // late move what is below them, and on a slower machine (win-x64 on GitHub's runner) the table's right-click landed
    // on the diagram above it and copied that.
    const centre = async selector => {
      let at = null;
      for (let i = 0; i < 40 && !(at && at.on); i++) {
        if (at) await new Promise(r => setTimeout(r, 100));
        at = await run(`(async () => {
          const el = document.querySelector(${JSON.stringify(selector)});
          if (!el) return null;
          el.scrollIntoView({ block: 'center' });
          const frame = () => new Promise(r => requestAnimationFrame(() => r()));
          // A picture still loading (or failing: the one from the web, on GitHub's runners) moves what is below it once
          // it has its size.
          for (let n = 0; n < 100 && Array.from(document.images).some(i => !i.complete); n++) await new Promise(r => setTimeout(r, 100));
          let r = el.getBoundingClientRect();
          for (let n = 0; n < 20; n++) {
            await frame(); await frame();
            const s = el.getBoundingClientRect();
            if (s.top === r.top && s.left === r.left && s.height === r.height) break;
            r = s;
          }
          const x = r.left + Math.min(r.width / 2, 20), y = r.top + r.height / 2;
          const hit = document.elementFromPoint(x, y);
          return { x, y, on: !!hit && (hit === el || el.contains(hit)) };
        })()`);
        if (!at) throw new Error('missing ' + selector);
      }
      if (!at.on) throw new Error('nothing of ' + selector + ' under its own centre');
      return at;
    };
    // Pressed again (the menu closed first) when the press did not land on the element: the page can still move between
    // taking the point and the press.
    const rightClick = async selector => {
      await run(`window.__pressFor = ${JSON.stringify(selector)}`);
      for (let attempt = 0; ; attempt++) {
        const at = await centre(selector);
        await mouse('mouseMoved', at.x, at.y);
        await mouse('mousePressed', at.x, at.y, 'right');
        await mouse('mouseReleased', at.x, at.y, 'right');
        await new Promise(r => setTimeout(r, 150));
        if (await run('window.__pressedOn') || attempt === 4) break;
        console.log('note: the right-click on ' + selector + ' landed elsewhere, again: ' + JSON.stringify(await run('window.__contextLog.slice(-2)')));
        await run(`document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))`);
        await new Promise(r => setTimeout(r, 300));
      }
    };
    const menuItems = async (menu = '#uno-context-menu') =>
      run(`Array.from(document.querySelectorAll('${menu} > div[data-item]')).filter(r => r.offsetParent).map(r => r.dataset.item)`);
    // An item chosen as a reader does: the pointer onto it (a submenu opens), pressed and let go.
    const choose = async (label, menu = '#uno-context-menu') => {
      const at = await run(`(() => {
        const row = Array.from(document.querySelectorAll('${menu} > div[data-item]')).find(r => r.dataset.item === ${JSON.stringify(label)});
        if (!row || row.style.display === 'none') return null;
        const r = row.getBoundingClientRect();
        return { x: r.left + 10, y: r.top + r.height / 2 };
      })()`);
      if (!at) throw new Error('no menu item ' + label + ' in ' + JSON.stringify(await menuItems(menu)) + '; right-clicks: ' + JSON.stringify(await run('window.__contextLog.slice(-4)')));
      await mouse('mouseMoved', at.x, at.y);
      await new Promise(r => setTimeout(r, 50));
      await mouse('mousePressed', at.x, at.y);
      await mouse('mouseReleased', at.x, at.y);
      await new Promise(r => setTimeout(r, 150));
    };
    const markdown = () => run('window.__typedownMuya.getMarkdown()');
    const expectItems = (where, items, wanted, unwanted = []) => {
      const missing = wanted.filter(w => !items.includes(w)), extra = unwanted.filter(u => items.includes(u));
      if (missing.length || extra.length)
        throw new Error(where + ': menu ' + JSON.stringify(items) + (missing.length ? ', missing ' + missing : '') + (extra.length ? ', should not have ' + extra : ''));
    };
    await cdp('Page.enable'); await cdp('Runtime.enable');
    await cdp('Page.addScriptToEvaluateOnNewDocument', { source: preload });
    await cdp('Page.navigate', { url: 'http://127.0.0.1:' + server.address().port + '/index.html' });
    await wait('editor ready', '!!window.__last?.FileLoaded');
    if (!await run('typeof window.__unoSetMermaidRenderer === "function"'))
      throw new Error('renderer switch missing');
    await wait('table rendered', '!!document.querySelector("figure[data-role=TABLE] table")');
    await contextCopy('figure[data-role=TABLE] table');
    await wait('rich table copy', 'window.__rich.length === 1');
    const table = await run('window.__rich[0]');
    if (!table.text.includes('| Alpha | **Bold** |') || !table.html.includes('<table') || !table.html.includes('<strong') || table.png)
      throw new Error('Incorrect table formats: ' + JSON.stringify(table));
    console.log('PASS table Markdown and HTML');

    // The context menu by its object (Typedown's ContextMenuTarget items), with real right-clicks.
    const plainItems = ['Undo', 'Redo', 'Cut', 'Copy', 'Copy as', 'Paste', 'Paste as plain text', 'Select all'];
    const objectItems = ['Copy table', 'Table', 'Open link', 'Copy link address', 'Edit link', 'Remove link', 'Copy code', 'Copy formula', 'Copy diagram', 'Open image location'];
    const escape = () => run(`document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))`);
    await rightClick('#ag-editor-id h1');
    expectItems('a heading', await menuItems(), plainItems, objectItems);
    await escape();
    console.log('PASS plain text: the menu has no object items');

    // Put in scratchpad: not in the menu while the host has the scratchpad off (no label given); on, there with its key
    // and, the heading's text selected, chosen it asks the host (PutInScratchpad), which asks the page for the selection
    // as Markdown (QuerySelectionMarkdown) - the page's answer has the heading's Markdown.
    expectItems('the scratchpad off', await menuItems(), [], ['Put in scratchpad']);
    await run(`window.__unoDeliver(JSON.stringify({ name: 'ContextMenuStrings', args: { putInScratchpad: 'Put in scratchpad', putInScratchpadKey: 'Ctrl+Alt+J' } }))`);
    // The heading's text selected as a drag over it selects it: the editor's cursor over its block's text (its Markdown
    // line, # Blocks) from the first letter to the end, and the page's selection set from it.
    await run(`(() => {
      const heading = document.querySelector('#ag-editor-id h1');
      try {
        const muya = window.__typedownMuya;
        const key = [heading, ...heading.querySelectorAll('[id]')].map(e => e.id).find(id => muya.contentState.getBlock(id)?.text);
        const text = muya.contentState.getBlock(key).text;
        const from = { key, offset: text.search(/[A-Za-z]/) }, to = { key, offset: text.length };
        muya.contentState.cursor = { anchor: from, focus: to, start: from, end: to, noHistory: true };
        muya.contentState.setCursor();
        return '';
      } catch (e) { return String(e) + ' ' + JSON.stringify(window.__typedownMuya?.contentState?.cursor) + ' ' + heading.outerHTML.slice(0, 200); }
    })()`).then(error => { if (error) throw new Error('the heading not selected: ' + error); });
    await new Promise(r => setTimeout(r, 200));
    await rightClick('#ag-editor-id h1');
    expectItems('the scratchpad on', await menuItems(), ['Put in scratchpad']);
    const putKey = await run(`(Array.from(document.querySelectorAll('#uno-context-menu > div[data-item]')).find(r => r.dataset.item === 'Put in scratchpad')?.textContent || '')`);
    if (!putKey.endsWith('Ctrl+Alt+J')) throw new Error('Put in scratchpad without its key: ' + JSON.stringify(putKey));
    await choose('Put in scratchpad');
    await wait('Put in scratchpad sent to the host', "window.__messages.some(m => m.name === 'PutInScratchpad')");
    await run(`window.__unoDeliver(JSON.stringify({ name: 'QuerySelectionMarkdown', args: { token: 77 } }))`);
    await wait('the selection as Markdown', 'window.__last?.SelectionMarkdown?.token === 77');
    const selectionMarkdown = await run('window.__last.SelectionMarkdown.text');
    if (!selectionMarkdown.includes('Blocks')) throw new Error('the selection as Markdown: ' + JSON.stringify(selectionMarkdown));
    await run(`window.__unoDeliver(JSON.stringify({ name: 'ContextMenuStrings', args: { putInScratchpad: '', putInScratchpadKey: '' } }))`);
    console.log('PASS Put in scratchpad: only with the scratchpad on, its key shown, asks the host; the page gives the selection as Markdown (' + JSON.stringify(selectionMarkdown) + ')');

    await rightClick('#ag-editor-id figure[data-role=TABLE] td');
    const tableItems = await menuItems();
    expectItems('a table cell', tableItems, ['Copy table', 'Table', ...plainItems], ['Open link', 'Copy code']);
    if (tableItems[0] !== 'Copy table') throw new Error('Copy table is not first: ' + JSON.stringify(tableItems));
    await choose('Table');
    expectItems('the Table submenu', await menuItems('#uno-context-submenu'),
      ['Insert row above', 'Insert row below', 'Delete row', 'Insert column left', 'Insert column right', 'Delete column']);
    const rowsBefore = (await markdown()).split('\n').filter(l => l.startsWith('|')).length;
    await choose('Insert row below', '#uno-context-submenu');
    const rowsAfter = (await markdown()).split('\n').filter(l => l.startsWith('|')).length;
    if (rowsAfter !== rowsBefore + 1) throw new Error('Table > Insert row below: ' + rowsBefore + ' table lines, then ' + rowsAfter);
    console.log('PASS a table: Copy table first, the Table submenu, Insert row below adds a row');

    await rightClick('#ag-editor-id a[href]');
    expectItems('a link', await menuItems(), ['Open link', 'Copy link address', 'Edit link', 'Remove link', ...plainItems], ['Copy table', 'Copy code']);
    await run('window.__messages.length = 0');
    await choose('Copy link address');
    const copied = await run(`window.__messages.filter(m => m.name === 'ClipboardSetText').map(m => m.args.text)`);
    if (JSON.stringify(copied) !== JSON.stringify(['https://example.com/td'])) throw new Error('Copy link address copied ' + JSON.stringify(copied));
    await rightClick('#ag-editor-id a[href]');
    await choose('Remove link');
    await wait('link removed', `window.__typedownMuya.getMarkdown().includes('See Typedown here.')`);
    if ((await markdown()).includes('example.com/td')) throw new Error('Remove link left the address: ' + await markdown());
    console.log('PASS a link: its four items, Copy link address copies the address, Remove link keeps the text');

    await rightClick('#ag-editor-id pre[data-role=fencecode] code');
    expectItems('a code block', await menuItems(), ['Copy code', ...plainItems], ['Copy table', 'Open link']);
    await run('window.__invokes.length = 0');
    await choose('Copy code');
    await wait('code copied', `window.__invokes.some(i => i.name === 'SetClipboard' && i.args.type === 'text/plain' && i.args.data === 'let x = 1')`);
    console.log('PASS a code block: Copy code copies its code');

    await rightClick('figure[data-role="MERMAID"] .ag-container-preview');
    expectItems('a diagram', await menuItems(), ['Copy diagram', ...plainItems], ['Copy table', 'Copy code']);
    await escape();
    console.log('PASS a diagram: Copy diagram');

    await rightClick('#ag-editor-id .ag-inline-image[data-raw*="pics/"]');
    expectItems('a picture', await menuItems(), ['Open image location', ...plainItems], ['Copy table', 'Open link']);
    await run('window.__messages.length = 0');
    await choose('Open image location');
    const located = await run(`window.__messages.filter(m => m.name === 'OpenImageLocation').map(m => m.args.src)`);
    if (JSON.stringify(located) !== JSON.stringify(['pics/a%20b.png'])) throw new Error('Open image location sent ' + JSON.stringify(located));
    await rightClick('#ag-editor-id .ag-inline-image[data-raw*="example.com"]');
    expectItems('a picture of the web', await menuItems(), plainItems, ['Open image location']);
    await escape();
    console.log('PASS a picture: Open image location with its address; none for a picture of the web');

    // The menu key: a contextmenu with no right button before it opens at the caret (below it, as far as the window lets
    // it), for the caret's object.
    await run(`(() => {
      const a = document.querySelector('#ag-editor-id figure[data-role=TABLE] td');
      const range = document.createRange(); range.selectNodeContents(a); range.collapse(true);
      const s = window.getSelection(); s.removeAllRanges(); s.addRange(range);
    })()`);
    await new Promise(r => setTimeout(r, 1100));
    await run(`document.querySelector('#ag-editor-id figure[data-role=TABLE] td').dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true }))`);
    await new Promise(r => setTimeout(r, 100));
    const keyboard = await run(`(() => {
      const m = document.getElementById('uno-context-menu'), r = m.getBoundingClientRect();
      const c = document.querySelector('#ag-editor-id figure[data-role=TABLE] td').getBoundingClientRect();
      return { shown: m.style.display !== 'none', top: r.top, left: r.left, cellBottom: Math.min(c.bottom, innerHeight - r.height - 4), cellLeft: c.left };
    })()`);
    expectItems('the menu key in a table', await menuItems(), ['Copy table', 'Table']);
    if (!keyboard.shown || Math.abs(keyboard.top - keyboard.cellBottom) > 40 || Math.abs(keyboard.left - keyboard.cellLeft) > 40)
      throw new Error('the menu key: ' + JSON.stringify(keyboard));
    await escape();
    console.log('PASS the menu key opens the menu at the caret, for the table it is in');

    // Reading mode: nothing that changes the document.
    await run(`window.__unoDeliver(JSON.stringify({ name: 'SettingsChanged', args: { readOnly: true } }))`);
    await new Promise(r => setTimeout(r, 300));
    await rightClick('#ag-editor-id figure[data-role=TABLE] td');
    expectItems('a table in reading mode', await menuItems(), ['Copy table', 'Copy', 'Select all'], ['Table', 'Undo', 'Cut', 'Paste', 'Paste as plain text']);
    await escape();
    await run(`window.__unoDeliver(JSON.stringify({ name: 'SettingsChanged', args: { readOnly: false } }))`);
    await new Promise(r => setTimeout(r, 300));
    console.log('PASS reading mode: Copy table, no edits');
    await wait('diagram preview', '!!document.querySelector("figure .ag-container-preview svg")');
    const previewSize = await run(`(() => {
      const svg = document.querySelector('figure[data-role="MERMAID"] .ag-container-preview svg');
      const preview = svg.closest('.ag-container-preview');
      const naturalWidth = Number(svg.getAttribute('width'));
      const naturalHeight = Number(svg.getAttribute('height'));
      const normal = svg.getBoundingClientRect();
      const oldWidth = preview.style.width;
      preview.style.width = '40px';
      const narrow = svg.getBoundingClientRect();
      preview.style.width = oldWidth;
      return { naturalWidth, naturalHeight, width: normal.width, height: normal.height,
        narrowWidth: narrow.width, narrowHeight: narrow.height };
    })()`);
    const normalRatio = previewSize.height / previewSize.width;
    const narrowRatio = previewSize.narrowHeight / previewSize.narrowWidth;
    const intrinsicRatio = previewSize.naturalHeight / previewSize.naturalWidth;
    if (!(previewSize.naturalWidth > 0 && previewSize.width <= previewSize.naturalWidth + 1 &&
      previewSize.narrowWidth <= 41 && previewSize.narrowWidth < previewSize.width &&
      Math.abs(normalRatio - intrinsicRatio) < .05 && Math.abs(narrowRatio - intrinsicRatio) < .05))
      throw new Error('Pele preview sizing is wrong: ' + JSON.stringify(previewSize));
    console.log('PASS Pele preview uses natural size and shrinks in narrow space: ' + JSON.stringify(previewSize));
    await wait('diagram copy button', `!!document.querySelector('figure[data-role="MERMAID"] .ag-diagram-copy')`);
    await run(`document.querySelector('figure[data-role="MERMAID"] .ag-diagram-copy').click()`);
    await wait('rich diagram copy', 'window.__rich.length === 2');
    await wait('diagram copy confirmation', `document.querySelector('figure[data-role="MERMAID"] .ag-diagram-copy').classList.contains('ag-code-copied')`);
    const diagram = await run('({ text: window.__rich[1].text, html: window.__rich[1].html, pngPrefix: window.__rich[1].png?.slice(0, 24) })');
    if (!diagram.text.includes('```mermaid') || !diagram.pngPrefix?.startsWith('iVBORw0KGgo') || diagram.html)
      throw new Error('Incorrect diagram formats: ' + JSON.stringify(diagram));
    console.log('PASS diagram copy button, Markdown and PNG');
    for (const [index, kind] of [[1, 'eventmodeling'], [2, 'journey']]) {
      await wait(kind + ' preview', `!!document.querySelectorAll('figure[data-role="MERMAID"]')[${index}]?.querySelector('.ag-container-preview svg')`);
      await wait(kind + ' copy button', `!!document.querySelectorAll('figure[data-role="MERMAID"]')[${index}]?.querySelector('.ag-diagram-copy')`);
      await run(`document.querySelectorAll('figure[data-role="MERMAID"]')[${index}].querySelector('.ag-diagram-copy').click()`);
      await wait(kind + ' copied', `window.__rich.length === ${index + 2}`);
      const copy = await run(`({ text: window.__rich[${index + 1}].text, png: window.__rich[${index + 1}].png?.slice(0, 12) })`);
      if (!copy.text.includes(kind) || !copy.png?.startsWith('iVBORw0KGgo'))
        throw new Error(kind + ' copy has no PNG: ' + JSON.stringify(copy));
      console.log('PASS ' + kind + ' copy has PNG');
    }
    await run(`window.__unoDeliver(JSON.stringify({ name: 'RenderXhtml', args: { token: 42, diagramsAsPictures: true } }))`);
    await wait('rendered XHTML', 'window.__last?.RenderedXhtml?.token === 42');
    const exported = await run(`({ error: window.__last.RenderedXhtml.error, pictures: (window.__last.RenderedXhtml.xhtml?.match(/<img /g) || []).length, svgs: (window.__last.RenderedXhtml.xhtml?.match(/<svg/g) || []).length })`);
    if (exported.error || exported.pictures !== 5 || exported.svgs !== 0)
      throw new Error('Diagram XHTML is missing pictures: ' + JSON.stringify(exported));
    console.log('PASS three diagram pictures in exported XHTML (and the two pictures of the text)');
    if (!await run('document.querySelector(\'figure[data-role="MERMAID"] .ag-container-preview svg\')?.getAttribute("style")?.includes("--pele-bg")'))
      throw new Error('Pele did not render the starting diagram');
    await run('window.__mermaidWrapper = window.mermaid; window.__unoDeliver(JSON.stringify({ name: "SettingsChanged", args: { mermaidRenderer: "mermaid" } }))');
    await wait('Mermaid redraw', '!!window.mermaid && !!document.querySelector(\'script[src$="mermaid.min.js"]\') && !!document.querySelector(\'figure[data-role="MERMAID"] .ag-container-preview svg\') && !document.querySelector(\'figure[data-role="MERMAID"] .ag-container-preview svg\')?.getAttribute("style")?.includes("--pele-bg")');
    if (!await run('window.mermaid === window.__mermaidWrapper')) throw new Error('renderer wrapper was replaced');
    console.log('PASS switch to Mermaid redraws the open diagram');
    await run('window.__unoDeliver(JSON.stringify({ name: "SettingsChanged", args: { mermaidRenderer: "pele" } }))');
    await wait('Pele redraw', '!!document.querySelector(\'figure[data-role="MERMAID"] .ag-container-preview svg\')?.getAttribute("style")?.includes("--pele-bg")');
    console.log('PASS switch back to Pele redraws the open diagram');
  } finally {
    if (socket) socket.close();
    if (chrome && chrome.exitCode === null) {
      const stopped = new Promise(resolve => { chrome.once('exit', resolve); setTimeout(resolve, 3000); });
      chrome.kill(); await stopped;
    }
    server.close();
    for (let i = 0; i < 20; i++) {
      try { fs.rmSync(profile, { recursive: true, force: true }); break; }
      catch (error) { if (i === 19 || error.code !== 'ENOTEMPTY') throw error; await new Promise(r => setTimeout(r, 100)); }
    }
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
