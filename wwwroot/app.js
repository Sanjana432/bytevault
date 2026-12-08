const field = (id) => document.getElementById(id);
const status = field('status');
const inventory = field('inventory');
const workspace = field('workspace');
const detail = field('detail');
const filter = field('filter');
const refresh = field('refresh');
const units = new Intl.NumberFormat('en', { maximumFractionDigits: 2 });
const utc = new Intl.DateTimeFormat('en', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'UTC' });
let selected = '';
let current = null;
let detailRequest;

function make(tag, text, type) {
  const element = document.createElement(tag);
  if (text !== undefined) element.textContent = text;
  if (type) element.className = type;
  return element;
}

function bytes(value) {
  const labels = ['B', 'KiB', 'MiB', 'GiB', 'TiB'];
  let size = value;
  let index = 0;
  while (size >= 1024 && index < labels.length - 1) {
    size /= 1024;
    index++;
  }
  return units.format(size) + ' ' + labels[index];
}

function timestamp(value) {
  const date = new Date(value);
  return Number.isNaN(date.valueOf()) ? value : utc.format(date) + ' UTC';
}

function metric(title, large, caption, alert = false) {
  const node = make('article', undefined, alert ? 'metric alert' : 'metric');
  node.append(make('span', title), make('strong', large), make('small', caption));
  return node;
}

function message(text, bad = false) {
  status.textContent = text;
  status.dataset.error = String(bad);
}

async function getJson(url, signal) {
  const response = await fetch(url, { signal });
  const payload = await response.json();
  if (!response.ok) throw new Error(payload.error || 'The archive service could not read this request.');
  return payload;
}

function renderFiles() {
  if (!current) return;
  const term = filter.value.trim().toLowerCase();
  const files = current.files.filter((file) => file.path.toLowerCase().includes(term));
  const rows = files.map((file) => {
    const row = make('tr');
    const path = make('th', file.path);
    path.scope = 'row';
    row.append(path, make('td', units.format(file.bytes)), make('td', units.format(file.chunkCount)));
    return row;
  });
  if (!rows.length) {
    const row = make('tr');
    const cell = make('td', term ? 'No paths match the filter.' : 'This snapshot contains no files.');
    cell.colSpan = 3;
    row.append(cell);
    rows.push(row);
  }
  field('files').replaceChildren(...rows);
}

async function selectSnapshot(id) {
  if (detailRequest) detailRequest.abort();
  const controller = new AbortController();
  detailRequest = controller;
  selected = id;
  current = null;
  filter.value = '';
  filter.disabled = true;
  detail.setAttribute('aria-busy', 'true');
  field('detail-title').textContent = 'Snapshot files';
  field('detail-meta').textContent = 'Loading file inventory…';
  field('files').replaceChildren();
  for (const button of field('snapshots').querySelectorAll('button')) {
    button.setAttribute('aria-pressed', String(button.dataset.id === id));
  }
  try {
    const snapshot = await getJson('/api/snapshots/' + encodeURIComponent(id), controller.signal);
    if (controller.signal.aborted) return;
    current = snapshot;
    field('detail-title').textContent = snapshot.label;
    field('detail-meta').textContent = timestamp(snapshot.createdUtc) + ' · ' +
      units.format(snapshot.fileCount) + ' files · ' + bytes(snapshot.logicalBytes);
    filter.disabled = false;
    renderFiles();
  } catch (error) {
    if (!controller.signal.aborted) field('detail-meta').textContent = error.message;
  } finally {
    if (!controller.signal.aborted) detail.setAttribute('aria-busy', 'false');
  }
}

function renderAudit(audit) {
  const { totals } = audit;
  const issues = totals.missingChunks + totals.misSizedChunks;
  field('metrics').replaceChildren(
    metric('Snapshot data', bytes(totals.logicalBytes), units.format(totals.snapshots) + ' snapshots · ' + units.format(totals.files) + ' file entries'),
    metric('Stored data', bytes(totals.storedBytes), units.format(totals.storedChunks) + ' chunks on disk'),
    metric('Chunk metadata issues', units.format(issues), units.format(totals.missingChunks) + ' missing · ' + units.format(totals.misSizedChunks) + ' wrong size', issues > 0),
  );
  const reused = Math.max(0, totals.logicalBytes - totals.referencedBytes);
  field('reuse-caption').textContent = bytes(reused) + ' reused across saved versions. Chunk size limit ' + bytes(audit.chunkSizeBytes) + '.';
  field('reuse-info').textContent = bytes(totals.referencedBytes) + ' unique of ' + bytes(totals.logicalBytes) + ' referenced.';
  const meter = field('reuse-meter');
  meter.max = Math.max(1, totals.logicalBytes, totals.referencedBytes);
  meter.value = totals.referencedBytes;
  field('snapshots').replaceChildren(...audit.snapshots.map((snapshot) => {
    const item = make('li');
    const button = make('button');
    button.type = 'button';
    button.dataset.id = snapshot.id;
    button.append(make('strong', snapshot.label), make('small', timestamp(snapshot.createdUtc) + ' · ' +
      units.format(snapshot.fileCount) + ' files'));
    button.addEventListener('click', () => selectSnapshot(snapshot.id));
    item.append(button);
    return item;
  }));
  inventory.hidden = false;
  workspace.hidden = audit.snapshots.length === 0;
  if (!audit.snapshots.length) {
    message('There are no saved snapshots. Run a backup to add one.');
    return;
  }
  message(issues
    ? 'Some chunks are missing or have an unexpected size. Run the archive verification before restoring.'
    : 'Referenced chunks are present at the expected sizes. Run verify to check their contents.', issues > 0);
  const preferred = audit.snapshots.find(({ id }) => id === selected) || audit.snapshots[0];
  selectSnapshot(preferred.id);
}

async function load() {
  refresh.disabled = true;
  inventory.setAttribute('aria-busy', 'true');
  message('Reading snapshot metadata…');
  try {
    renderAudit(await getJson('/api/audit'));
  } catch (error) {
    message(error.message, true);
  } finally {
    refresh.disabled = false;
    inventory.setAttribute('aria-busy', 'false');
  }
}

filter.addEventListener('input', renderFiles);
refresh.addEventListener('click', load);
load();
