// The seed map grid painter (specs/WEB.md "Seed maps pages"). Cells are elements with data-r and data-c inside the host; the host carries
// data-glyph and data-color (the selected terrain). A mouse press and drag paints the cells under the pointer at once in the browser; when the
// button lifts the painted cells go to the server in one call (PaintCellsAsync) and the server rewrites the text. On touch a tap paints one
// cell and a one-finger drag scrolls the box, unless the host has data-drag="1" ("Drag paints"), then a drag paints and the box does not scroll.
const states = new WeakMap();

export function attach(host, dotnet) {
  if (!host) return;
  const known = states.get(host);
  if (known) { known.dotnet = dotnet; return; }
  const st = { dotnet, painted: new Map(), pointer: null, tapCell: null };
  states.set(host, st);

  function cellAt(x, y) {
    const el = document.elementFromPoint(x, y);
    const cell = el && el.closest ? el.closest('[data-r]') : null;
    return cell && host.contains(cell) ? cell : null;
  }

  function paint(cell) {
    const key = cell.dataset.r + ',' + cell.dataset.c;
    if (st.painted.has(key)) return;
    st.painted.set(key, cell);
    cell.style.backgroundColor = host.dataset.color || '';
    cell.dataset.g = host.dataset.glyph;
    cell.classList.toggle('mud-cell-empty', host.dataset.glyph === ' ');
  }

  host.addEventListener('pointerdown', function (e) {
    if (st.pointer !== null) return;
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    const cell = cellAt(e.clientX, e.clientY);
    if (!cell) return;
    st.pointer = e.pointerId;
    st.painted.clear();
    if (e.pointerType === 'touch' && host.dataset.drag !== '1') { st.tapCell = cell; return; }
    st.tapCell = null;
    paint(cell);
    try { host.setPointerCapture(e.pointerId); } catch (x) { }
  });

  host.addEventListener('pointermove', function (e) {
    if (e.pointerId !== st.pointer || st.tapCell) return;
    const cell = cellAt(e.clientX, e.clientY);
    if (cell) paint(cell);
  });

  host.addEventListener('pointerup', function (e) {
    if (e.pointerId !== st.pointer) return;
    st.pointer = null;
    if (st.tapCell) { paint(st.tapCell); st.tapCell = null; }
    send();
  });

  // A touch that became a scroll is cancelled by the browser: nothing is painted.
  host.addEventListener('pointercancel', function (e) {
    if (e.pointerId !== st.pointer) return;
    st.pointer = null; st.tapCell = null;
    if (st.painted.size > 0) { send(); }
  });

  function send() {
    const flat = [];
    for (const c of st.painted.values()) { flat.push(parseInt(c.dataset.r, 10), parseInt(c.dataset.c, 10)); }
    st.painted.clear();
    if (flat.length > 0) st.dotnet.invokeMethodAsync('PaintCellsAsync', host.dataset.glyph, flat);
  }
}

export function detach(host) {
  states.delete(host);
}
