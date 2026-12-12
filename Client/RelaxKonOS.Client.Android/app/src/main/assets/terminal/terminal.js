/* Local-only terminal host. Remote output is data passed to write(), never HTML. */
const defaultTheme = {background:'#101820', foreground:'#f2f5f7'};
const terminal = new Terminal({cols:80, rows:24, fontSize:13, fontFamily:'monospace',
  scrollback:2000, theme:defaultTheme});
window.setTerminalPalette = palette => {
  const theme = palette || defaultTheme;
  terminal.options.theme = theme;
  // xterm paints its viewport but the host also owns the padding outside the grid.
  document.documentElement.style.backgroundColor = theme.background;
  document.body.style.backgroundColor = theme.background;
};
const fit = new FitAddon.FitAddon();
terminal.loadAddon(fit);
terminal.open(document.getElementById('terminal'));
// Keep editing/paste in Compose, but leave VT query responses enabled.
terminal.attachCustomKeyEventHandler(() => false);
terminal.textarea.readOnly = true;
terminal.textarea.setAttribute('inputmode', 'none');
terminal.element.addEventListener('paste', event => {
  event.preventDefault();
  event.stopImmediatePropagation();
}, true);
// xterm's desktop scrollbar does not implement finger dragging. Translate gestures
// into its public scroll API, keeping fractional rows so slow drags remain accurate.
const latest = document.getElementById('latest');
const root = document.getElementById('terminal');
let gesture = null, inertia = 0, remainder = 0;
function updateLatest() {
  latest.hidden = terminal.buffer.active.viewportY >= terminal.buffer.active.baseY;
}
terminal.onScroll(updateLatest);
latest.addEventListener('click', () => {
  cancelAnimationFrame(inertia);
  terminal.scrollToBottom();
  updateLatest();
});
function scrollPixels(pixels) {
  const height = terminal.element.querySelector('.xterm-screen').getBoundingClientRect().height / terminal.rows;
  if (!height) return;
  remainder += pixels / height;
  const lines = Math.trunc(remainder);
  if (lines) {
    terminal.scrollLines(lines);
    remainder -= lines;
    updateLatest();
  }
}
root.addEventListener('touchstart', event => {
  cancelAnimationFrame(inertia);
  remainder = 0;
  gesture = event.touches.length === 1 ? {
    startY:event.touches[0].clientY, y:event.touches[0].clientY,
    time:performance.now(), velocity:0, dragging:false
  } : null;
  if (gesture) event.stopImmediatePropagation();
}, {capture:true, passive:true});
root.addEventListener('touchmove', event => {
  if (!gesture || event.touches.length !== 1) { gesture = null; return; }
  const y = event.touches[0].clientY, now = performance.now();
  if (!gesture.dragging && Math.abs(y - gesture.startY) < 6) return;
  gesture.dragging = true;
  event.preventDefault();
  event.stopImmediatePropagation();
  const pixels = gesture.y - y;
  gesture.velocity = 0.6 * gesture.velocity + 0.4 * Math.max(-2, Math.min(2, pixels / Math.max(1, now - gesture.time)));
  scrollPixels(pixels);
  gesture.y = y;
  gesture.time = now;
}, {capture:true, passive:false});
root.addEventListener('touchend', event => {
  if (!gesture?.dragging) { gesture = null; return; }
  event.preventDefault();
  event.stopImmediatePropagation();
  let velocity = performance.now() - gesture.time < 100 ? gesture.velocity : 0;
  let time = performance.now();
  gesture = null;
  function coast(now) {
    const elapsed = Math.min(32, now - time);
    time = now;
    scrollPixels(velocity * elapsed);
    velocity *= Math.pow(0.92, elapsed / 16);
    if (Math.abs(velocity) > 0.02) inertia = requestAnimationFrame(coast);
  }
  inertia = requestAnimationFrame(coast);
}, {capture:true, passive:false});
root.addEventListener('touchcancel', () => { gesture = null; cancelAnimationFrame(inertia); }, {capture:true});
let timer;
let connected = false;
let lastSize = '';
function scheduleFit() {
  clearTimeout(timer);
  timer = setTimeout(() => {
    const size = fit.proposeDimensions();
    if (!size || size.cols < 2 || size.rows < 1) return;
    const cols = Math.min(500, size.cols), rows = Math.min(200, size.rows);
    const atBottom = terminal.buffer.active.viewportY >= terminal.buffer.active.baseY;
    terminal.resize(cols, rows);
    if (query) scheduleSearch();
    if (atBottom) terminal.scrollToBottom();
    updateLatest();
    const key = `${cols}:${rows}`;
    if (connected && key !== lastSize) {
      lastSize = key;
      NativeTerminal.resize(cols, rows);
    }
  }, 200);
}
new ResizeObserver(scheduleFit).observe(document.getElementById('terminal'));
// Includes automatic VT responses such as cursor-position reports needed by Windows.
terminal.onData(data => { if (connected) NativeTerminal.send(data); });
// Search visible cells and scrollback, joining soft wraps but never separate commands.
// Map UTF-16 match offsets to terminal columns (including wide and combining glyphs).
let query = '', matchIndex = 0, searchFrame = 0;
function scheduleSearch() {
  if (searchFrame) return;
  searchFrame = requestAnimationFrame(() => {
    searchFrame = 0;
    if (!query) return;
    const pattern = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'giu');
    const buffer = terminal.buffer.active;
    let count = 0, target = null;
    for (let row = 0; row < buffer.length && count < 5000;) {
      let text = '';
      const first = row;
      do {
        const wrapped = buffer.getLine(row + 1)?.isWrapped;
        text += buffer.getLine(row).translateToString(!wrapped);
        row++;
      } while (row < buffer.length && buffer.getLine(row).isWrapped);
      pattern.lastIndex = 0;
      let hit;
      while (count < 5000 && (hit = pattern.exec(text))) {
        if (count <= matchIndex) target = { first, row, from:hit.index, to:pattern.lastIndex };
        count++;
      }
    }
    terminal.clearSelection();
    if (target) {
      cancelAnimationFrame(inertia);
      let start, end, offset = 0;
      for (let y = target.first; y < target.row && offset < target.to; y++) {
        const line = buffer.getLine(y);
        for (let x = 0; x < terminal.cols && offset < target.to; x++) {
          const cell = line.getCell(x);
          if (!cell.getWidth()) continue;
          offset += cell.getChars().length || 1;
          if (offset > target.from && start === undefined) start = y * terminal.cols + x;
          end = y * terminal.cols + x + cell.getWidth();
        }
      }
      const row = Math.floor(start / terminal.cols);
      terminal.scrollToLine(Math.max(0, row - Math.floor(terminal.rows / 2)));
      terminal.select(start % terminal.cols, row, end - start);
      updateLatest();
    }
    NativeTerminal.matches(query, count);
  });
}
window.updateTerminal = (text, reset, fontSize, online, latestLabel, search, index) => {
  const changed = query !== search || matchIndex !== index;
  if (query && !search) terminal.clearSelection();
  query = search;
  matchIndex = index;
  latest.setAttribute('aria-label', latestLabel);
  latest.title = latestLabel;
  if (reset) terminal.reset();
  const needsFit = terminal.options.fontSize !== fontSize || online !== connected;
  if (terminal.options.fontSize !== fontSize) terminal.options.fontSize = fontSize;
  if (online && !connected) lastSize = '';
  connected = online;
  if (text) terminal.write(text, () => {
    updateLatest();
    if (query) scheduleSearch();
  });
  else if (query && (changed || reset)) scheduleSearch();
  if (needsFit) scheduleFit();
};
