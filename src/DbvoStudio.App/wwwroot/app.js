import { applyTheme } from './themes.js';
import { rpc, on, h, clear, toast, fail, modal, confirmBox, prompt, store, debounce, popupMenu, pathText, pathRows, pathList, closeAllModals, modalsMayClose, hasGuardedModal } from './lib.js';
import { modsView, modView } from './phase1.js';
import { patchesView, patchView } from './phase2.js';
import { variantsView } from './variants.js';
import { fomodsView, fomodView } from './phase3.js';
import { wavLipView } from './tools.js';
import { revoiceListView, revoiceView } from './revoice.js';
import { settingsView } from './settings.js';
import { booksListView, bookProjectView } from './books.js';
import { gruntsListView, gruntProjectView } from './grunts.js';
import { homeView, noteRecent } from './home.js';
import { helpView, PAGE_HELP } from './help.js';
import { noteList, restoreList, pageShown, initNav, beforeNavigate } from './nav.js';

export const app = {
  state: null,
  route: store.get('route', { view: 'home' }),
  job: null,
};

const main = document.getElementById('main');
Object.defineProperty(window, '__dbvoState', { get: () => app.state }); // lib.js helpers read the current state

/** The user's background image behind every page (Global Settings → Appearance), or none. */
export function applyBackground(ui) {
  const root = document.documentElement;
  root.classList.toggle('has-bg', !!ui.homeBg);
  root.classList.remove('shade-light', 'shade-normal', 'shade-dark');
  if (ui.homeBg) {
    root.classList.add('shade-' + (ui.homeBgShade || 'normal'));
    root.style.setProperty('--app-bg', `url("https://user.dbvo/${encodeURIComponent(ui.homeBg)}?v=${ui.homeBgV || ''}")`);
  } else root.style.removeProperty('--app-bg');
  root.style.setProperty('--read-zoom', String(READ_ZOOM[ui.readSize] || READ_ZOOM.larger));
}
/** Reading text size for the landing page, the guide, settings pages and dialogs (not the workspaces). */
export const READ_ZOOM = { normal: 1, larger: 1.15, largest: 1.3 };

export async function refreshState() {
  app.state = await rpc('state');
  { const th = (app.state.settings.ui || {}).theme; if (th) applyTheme(th); }
  applyBackground(app.state.settings.ui || {});
  // A job indicator left over from a job that ended without telling the page (e.g. after a crash) must not block buttons.
  if (!app.state.jobRunning && app.job) { app.job = null; document.getElementById('job').classList.add('hidden'); }
  return app.state;
}

// A host error nobody caught (an action's button would otherwise seem to do nothing) is shown, not swallowed.
window.addEventListener('unhandledrejection', (e) => {
  const r = e.reason;
  if (r && r.fromHost) { e.preventDefault(); fail(r); }
});

let navigated = false; // set once the user moves, so the start-up below never overrides a click made while it loads
export function go(view, params = {}, { history = true } = {}) {
  // An open dialog with unsaved edits (Edit take) asks first, whatever started the move (Back button, F1, Ctrl+K…)
  if (hasGuardedModal()) return modalsMayClose().then((ok) => (ok ? goNow(view, params, history) : undefined));
  return goNow(view, params, history);
}
function goNow(view, params, history) {
  navigated = true;
  // Dialogs and the book editor belong to the page being left.
  closeAllModals();
  document.querySelectorAll('.book-editor-overlay').forEach((o) => o.dispatchEvent(new CustomEvent('leave')));
  const next = { view, ...params };
  if (history) beforeNavigate(next);
  app.route = next;
  store.set('route', app.route);
  noteRecent(app.route);
  return render();
}

/** A page that changes what it shows without go() (a settings tab): Back returns to the previous one. */
export function noteNav(route) {
  beforeNavigate(route);
  app.route = route;
  store.set('route', route);
}

const SECTION = { home: 'home', help: 'help', mods: 'mods', mod: 'mods', patches: 'patches', patch: 'patches', variants: 'patches', fomods: 'fomods', fomod: 'fomods', settings: 'settings', voices: 'settings', wavlip: 'tools', vc: 'patches', revoices: 'tools', revoice: 'tools', books: 'tools', book: 'tools', grunts: 'tools', grunt: 'tools' };

let renderTicket = 0;
export async function render() {
  noteList();
  const section = SECTION[app.route.view] || 'mods';
  document.querySelectorAll('[data-section]').forEach((b) => b.classList.toggle('active', b.dataset.section === section));
  document.getElementById('brand').classList.toggle('active', section === 'home');
  // An Other Tools page shows its name in the top bar, after the three phases.
  const tool = { wavlip: ['WAV to LIP Tool', 'wavlip'], revoices: ['NPC Revoice Tool', 'revoices'], revoice: ['NPC Revoice Tool', 'revoices'], books: ['Voiced Books Tool', 'books'], book: ['Voiced Books Tool', 'books'], grunts: ['Player Grunts Tool', 'grunts'], grunt: ['Player Grunts Tool', 'grunts'] }[app.route.view];
  const tc = document.getElementById('tool-crumb');
  tc.classList.toggle('hidden', !tool);
  if (tool) { tc.textContent = tool[0]; tc.onclick = () => go(tool[1]); }
  // Keep the current page until the next one is ready, so switching pages never flashes an empty (or unshaded) frame.
  // "Loading…" only shows when a page takes noticeably long.
  const ticket = ++renderTicket;
  app.paletteExtra = null; // the next page sets its own Ctrl+K entries
  const slow = setTimeout(() => { if (ticket === renderTicket) { pageShown(''); clear(main).append(h('div.empty.view', 'Loading…')); } }, 400);
  try {
    if (!app.state) await refreshState();
    let view;
    switch (app.route.view) {
      case 'home': view = await homeView(); break;
      case 'help': view = await helpView(app.route.anchor); break;
      case 'mod': view = await modView(app.route.id); break;
      case 'patches': view = await patchesView('tts'); break;
      case 'vc': view = await patchesView(); break; // the Voice Changer is now a toggle inside each patch
      case 'patch': view = await patchView(app.route.id); break;
      case 'variants': view = await variantsView(app.route.id); break;
      case 'fomods': view = await fomodsView(); break;
      case 'fomod': view = await fomodView(app.route.id); break;
      case 'wavlip': view = await wavLipView(); break;
      case 'revoices': view = await revoiceListView(); break;
      case 'revoice': view = await revoiceView(app.route.id); break;
      case 'books': view = await booksListView(); break;
      case 'book': view = await bookProjectView(app.route.id); break;
      case 'grunts': view = await gruntsListView(); break;
      case 'grunt': view = await gruntProjectView(app.route.id); break;
      case 'voices': view = await settingsView('voices', app.route.id); break;
      case 'settings': view = await settingsView(app.route.tab, app.route.id); break;
      default: view = await modsView();
    }
    clearTimeout(slow);
    if (ticket !== renderTicket) return; // a newer click already moved on
    clear(main).append(view);
    pageShown(app.route.view);
    restoreList(app.route.view);
  } catch (e) {
    clearTimeout(slow);
    if (ticket !== renderTicket) return;
    console.error(e);
    pageShown('');
    clear(main).append(h('div.empty', h('h2', 'Something went wrong'), h('div', e.message || String(e)),
      h('div', { style: { marginTop: '12px' } }, h('button.btn', { title: 'Go to the landing page', onclick: () => go('home') }, 'Back to the landing page'))));
    if (app.route.view !== 'home') store.set('route', { view: 'home' });
  }
}

// "Open Global Settings" on a problem message: go there and scroll to the section it names.
document.addEventListener('go-settings', (e) => {
  const { tab, section } = e.detail || {};
  go('settings', { tab: tab || 'general' });
  if (!section) return;
  let tries = 0;
  const find = () => {
    const hd = [...main.querySelectorAll('.section-head h2')].find((x) => x.textContent.trim().toLowerCase().startsWith(section.toLowerCase()));
    if (hd) { hd.scrollIntoView({ block: 'start' }); hd.closest('.section')?.classList.add('flash-hl'); setTimeout(() => hd.closest('.section')?.classList.remove('flash-hl'), 1600); }
    else if (++tries < 20) setTimeout(find, 100);
  };
  setTimeout(find, 50);
});
document.querySelectorAll('.crumb[data-section]').forEach((b) => b.addEventListener('click', () => go(b.dataset.section)));
document.querySelector('[data-section="settings"]').addEventListener('click', () => go('settings'));
document.querySelector('[data-section="help"]').addEventListener('click', () => go('help', { anchor: PAGE_HELP[app.route.view] }));
document.getElementById('brand').addEventListener('click', () => go('home'));
document.getElementById('brand').addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); go('home'); } });
// F1: the guide, at the part about the page you are on.
window.addEventListener('keydown', (e) => { if (e.key === 'F1') { e.preventDefault(); if (app.route.view !== 'help') go('help', { anchor: PAGE_HELP[app.route.view] }); } });
const toolsBtn = document.getElementById('tools-btn');
toolsBtn.addEventListener('click', () => popupMenu(toolsBtn, [
  { label: 'WAV to LIP Tool', sub: 'Whisper listens to WAV files and makes matching .lip files', onclick: () => go('wavlip') },
  { label: 'NPC Revoice Tool', sub: 'Replace NPC voice files in any mod', onclick: () => go('revoices') },
  { label: 'Voiced Books Tool', sub: 'Narrate books, letters and journals for Voiced Books of Skyrim', onclick: () => go('books') },
  { label: 'Player Grunts Tool', title: 'Import, edit or create voice packs for PC Head Tracking (and Multiple Voice Packs), Smart Player Voice System (SPVS), Dynamic Dialogue Framework (DDF), Penetration Physics (PPA) and OStim Standalone voice sets',
    sub: h('div', 'Import, edit or create voice packs for:', h('ul.menu-list', h('li', 'PC Head Tracking (and Multiple Voice Packs)'), h('li', 'Smart Player Voice System (SPVS)'), h('li', 'Dynamic Dialogue Framework (DDF)'), h('li', 'Penetration Physics (PPA)'), h('li', 'OStim Standalone voice sets'))), onclick: () => go('grunts') },
]));

// ---- background jobs (generation, .fuz, FOMOD, WAV to LIP)
const jobEl = document.getElementById('job');
const LABEL = { fuz: 'Building .fuz', fomod: 'Building FOMOD', wavlip: 'WAV to LIP', generate: 'Generating', import: 'Importing', qa: 'Checking takes', 'revoice-qa': 'Checking takes', 'grunts-export': 'Exporting voice pack', 'grunts-measure': 'Measuring loudness', 'grunts-whisper': 'Whisper subtitles', 'grunts-bulk': 'Generating takes', variants: 'Making variants', variantsPack: 'Building the Variants Pack', 'rv-wavlip': 'Exporting WAV + LIP' };
// Progress reports can arrive a moment after the job has finished (they travel separately); one of those must not
// bring back the job bar and keep buttons disabled.
let lastDone = null;
on('progress', (p) => {
  // A late report of the finished job is ignored; the first report of the next job (a queued one starts at once),
  // which starts from nothing done, is not.
  if (lastDone && lastDone.kind === p.kind && Date.now() - lastDone.t < 1500) {
    if (p.done > 0 && p.total > 0) return;
    lastDone = null;
  }
  app.job = p;
  jobEl.classList.remove('hidden');
  const qa = p.kind === 'qa' || p.kind === 'revoice-qa';
  // Check takes: the count is always shown once checking starts; where Whisper runs and the speed go in the tooltip.
  const label = qa
    ? (p.done === 0 && p.message ? `${p.message} · 0/${p.total}` : `Checking takes ${p.done.toLocaleString()}/${p.total.toLocaleString()}${p.rate ? ` · ${p.rate}/s` : ''}`)
    : p.kind === 'grunts-bulk' && p.stopping ? p.message // "Stopping: waiting for N request(s) already sent"
    : `${(p.kind === 'fomod' || p.kind === 'revoice') && p.message ? p.message : LABEL[p.kind] || 'Working'}${p.kind === 'revoice' || !p.total ? '…' : ` ${(p.done || 0).toLocaleString()}/${p.total.toLocaleString()}`}`;
  jobEl.querySelector('.job-label').textContent = label + (p.failed ? ` · ${p.failed} failed` : '');
  jobEl.title = [qa && p.device ? p.device + (p.rate ? ` · ${p.rate} takes per second` : '') : null, p.current || null].filter(Boolean).join('\n');
  const fill = jobEl.querySelector('.bar-fill');
  fill.classList.toggle('indet', !p.total);
  fill.style.width = (p.total ? (100 * p.done) / p.total : 0) + '%';
  document.dispatchEvent(new CustomEvent('job-progress', { detail: p }));
});
on('contextBilled', (d) => {
  toast(`ElevenLabs may have started billing the context: "${d.line}" cost ${d.billed} credits, while its words alone come to about ${d.expected}. Tags as context may no longer save credits — compare the billed numbers in the takes window.`, true);
});

on('jobDone', async (d) => {
  // A queued task that was removed or couldn't start: pages stop waiting for it. A removal leaves the running task alone.
  if (d.kind === 'queue' && d.queueId) {
    document.dispatchEvent(new CustomEvent('queue-dropped', { detail: d }));
    if (d.removed) return;
  }
  lastDone = { kind: d.kind, t: Date.now() };
  app.job = null;
  jobEl.classList.add('hidden');
  document.dispatchEvent(new CustomEvent('job-done', { detail: d }));
  if (d.kind === 'fuz' && d.report) {
    const r = d.report;
    const body = [h('div.kv', h('div', 'Written'), h('div', r.written),
      r.reused ? [h('div', 'Imported .fuz kept as they were'), h('div', r.reused)] : null,
      r.cached ? [h('div', 'From the .fuz cache (unchanged since an earlier build)'), h('div', r.cached)] : null,
      h('div', 'Skipped (Overwrite .fuz off: unchanged, or not this patch\'s)'), h('div', r.skipped), h('div', 'Failed'), h('div', r.failed))];
    if (r.errors && r.errors.length) body.push(h('div.box.mono', { style: { maxHeight: '160px', overflow: 'auto' } }, r.errors.slice(0, 50).join('\n')));
    if (d.files && d.files.length) body.push(h('div', h('div.field-label', 'DBVO Fix plugins and topic files written'), pathList(d.files, { maxHeight: '160px' })));
    if (d.reminders && d.reminders.length) body.push(h('div.banner.warn', { style: { margin: 0 } }, h('div', h('b', 'Before you release: '), h('ul', d.reminders.map((x) => h('li', x))))));
    await modal('.fuz files built', body);
  } else if (d.kind === 'import' || d.kind === 'qa' || d.kind === 'revoice-qa') {
    toast(d.message || 'Done.', !d.ok || (d.kind === 'qa' && d.flagged > 0));
  } else if (d.kind === 'wavlip') {
    if (d.message) toast(d.message, !d.ok);
  } else if (d.kind === 'fomod') {
    if (!d.ok) { toast(d.message || 'FOMOD build failed.', true); return; }
    const r = d.report;
    const v = await modal('FOMOD built', [
      h('div.kv', h('div', 'Files in the installer'), h('div', r.files), r.bsas ? [h('div', 'BSA archives packed'), h('div', r.bsas)] : null, h('div', 'Unpacked installer'), h('div', pathText(r.staging)), h('div', 'Archive'), h('div', r.archive && pathText(r.archive) || '— (not packed)')),
      r.archive ? null : h('div.faint', 'To zip it yourself: open the unpacked installer folder, select everything inside it (fomod and the rest, not the folder itself) and add that to an archive with 7-Zip.'),
      r.warnings && r.warnings.length ? h('div.banner.warn', { style: { margin: 0 } }, h('ul', r.warnings.slice(0, 20).map((x) => h('li', x)))) : null,
    ], [{ label: 'Open folder', value: 'open' }, { label: 'OK', primary: true, value: true }]);
    if (v === 'open') rpc('open.path', { path: r.archive || r.staging });
  } else if (d.kind === 'grunts-measure' || d.kind === 'grunts-whisper') {
    if (d.message) toast(d.message, !d.ok);
  } else if (d.kind === 'grunts-bulk') {
    // The project's page shows the result itself (with the failed lines); elsewhere a note.
    if (!d.shown && d.message) toast(d.message, !d.ok && !d.cancelled);
  } else if (d.kind === 'variantsPack' && d.ok && d.report) {
    const r = d.report;
    const v = await modal('Variants Pack built', [
      h('div.kv', h('div', 'Lines with variants'), h('div', r.lines.toLocaleString()), h('div', 'Variant takes'), h('div', r.takes.toLocaleString()),
        h('div', 'Files in the BSA (DBVO 2 and DBReV L names)'), h('div', r.files.toLocaleString()), h('div', 'Size'), h('div', (r.bytes / 1048576).toFixed(1) + ' MB'),
        h('div', 'BSA'), h('div', pathText(r.bsa)), h('div', 'Plugin that loads it'), h('div', pathText(r.plugin)), h('div', 'List of the lines'), h('div', pathText(r.listFile))),
      r.skipped && r.skipped.length ? h('div.banner.warn', { style: { margin: 0 } }, h('div', h('b', `${r.skipped.length} line(s) left out: `), h('ul', r.skipped.slice(0, 20).map((x) => h('li', x))))) : null,
      h('div.faint', 'Keep the BSA as it is. Unpacking it, or repacking the mod with Cathedral Assets Optimizer, breaks the variants: Windows folder names can\'t end in a period, and BSA folder names can.'),
    ], [{ label: 'Open folder', value: 'open' }, { label: 'OK', primary: true, value: true }]);
    if (v === 'open') rpc('open.path', { path: r.bsa });
  } else if (d.kind === 'variants' && d.ok) {
    toast(`Variants made: ${d.made}.${d.failed ? ` ${d.failed} failed.` : ''}${d.message ? ' ' + d.message : ''}`, d.failed > 0 || !!d.message);
  } else if (!d.ok && d.message) {
    toast(d.message, true);
  } else if (d.kind === 'generate') {
    toast('Generation finished.');
  }
});
document.getElementById('job-cancel').addEventListener('click', () => rpc('job.cancel').catch(fail));
initNav();

window.addEventListener('dragover', (e) => e.preventDefault());
window.addEventListener('drop', (e) => e.preventDefault());

// Start on the landing page, or where you left off (Global Settings → General & tools → Start page).
(async () => {
  clear(main).append(h('div.empty.view', 'Loading…'));
  let home = true;
  try { await refreshState(); home = ((app.state.settings.ui || {}).startPage || 'home') !== 'last'; } catch { /* render shows the error */ }
  if (navigated) { rpc('window.ready').catch(() => {}); return; }
  if (home) app.route = { view: 'home' };
  await render();
  // The first screen is drawn: the splash can go.
  rpc('window.ready').catch(() => { /* not in the app */ });
  checkContextOff();
})();

// Patches made before 10.0.0 still send leading [tags] in the text, where ElevenLabs bills them: offer to switch them over.
async function checkContextOff() {
  let list;
  try { list = await rpc('patches.contextOff'); } catch { return; }
  if (!list || !list.length) return;
  const ul = h('ul', { style: { maxHeight: '220px', overflow: 'auto', margin: '6px 0' } }, list.map((p) => h('li', `${p.name} (${p.voice})`)));
  const v = await modal('Leading tags are billed in these patches', [
    h('div', `${list.length} of your Phase 2 patches send leading [tags] as part of the text, so ElevenLabs bills them as characters: a tag like [British Baleful] adds about 18 billed characters to every line. They were made before patches started with "Leading tags as context" on.`),
    ul,
    h('div', 'Turn on for all: their new takes send leading tags as context, which isn\'t billed, but tags come through a little weaker (strong words such as Extremely make up for it). Takes you already made stay as they are.'),
    h('div.faint', 'Keep as they are: nothing changes and you won\'t be asked about these patches again. Each patch can still be changed in Phase 2 → Output ▾ → Leading tags as context.'),
  ], [{ label: 'Keep as they are', value: 'keep' }, { label: 'Turn on for all', primary: true, value: 'on' }]);
  const ids = list.map((p) => p.id);
  try {
    if (v === 'on') { const r = await rpc('patches.contextOn', { ids }); toast(`Leading tags as context is now on in ${r.changed} patch(es).`); }
    else if (v === 'keep') await rpc('patches.contextKeep', { ids });
    // closed without a choice: asked again next time
  } catch (e) { fail(e); }
}

export { rpc, h, clear, toast, fail, modal, confirmBox, prompt, store, debounce };

// Text cut short with "…" shows in full when hovered.
document.addEventListener('mouseover', (e) => {
  const el = e.target.closest && e.target.closest('.stat, .ellipsis');
  if (el && !el.hasAttribute('title') && el.scrollWidth > el.clientWidth + 1) el.title = el.textContent.trim();
});
