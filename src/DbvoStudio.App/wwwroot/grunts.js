// Other Tools → Player Grunts Tool: voice packs for PC Head Tracking (with or without Multi Voice Packs), Smart Player
// Voice System, Dynamic Dialogue Framework (DDF) and Penetration Physics (PPA). Events are shown as blocks by category;
// the panel on the right holds the selected event's lines. Event definitions are data (built in, read from the installed
// mods, the user's own custom events, DDF dialogue packs, PPA groups). DDF and PPA have nothing to do with PCHT and SPVS:
// no conversion or copying between them.
import { ENGINE_NAMES, tagNote as engineTagNote } from './engines.js';
import { rpc, h, clear, toast, fail, modal, confirmBox, store, debounce, switchEl, segmented, popupMenu, droppedPaths, icon, helpButton, withBusy, pathText, pathRows, pathList, searchLamp, pdoneChips, closeDialogOf, prompt } from './lib.js';
import { app, go, refreshState } from './app.js';
import { setPaletteExtra } from './nav.js';
import { recordTake } from './recorder.js';
import { creditsButton } from './phase2.js';
import { insertTagAtCaret } from './tagtools.js';

const TARGET = { pcht: 'PCHT', spvs: 'SPVS', ddf: 'DDF', ppa: 'PPA', ostim: 'OStim' };
const TARGET_LONG = { pcht: 'PC Head Tracking', spvs: 'Smart Player Voice System', ddf: 'Dynamic Dialogue Framework', ppa: 'Penetration Physics', ostim: 'OStim Standalone' };
const TARGET_WHAT = {
  pcht: 'PC Head Tracking: grunts, breathing, shouts and comments for your player.',
  spvs: 'Smart Player Voice System: grunts, shouts and dozens of spoken comments for your player, with subtitles.',
  ddf: 'Dynamic Dialogue Framework: the lines of DDF dialogue packs, for your player or for NPCs (by voice type or by NPC).',
  ppa: 'Penetration Physics: moans, breathing, gagging and talk during PPA scenes, for your player or for NPCs.',
  ostim: "OStim voice: a voice set for OStim Standalone (moans, climax, reactions and dialogue in its own ESL), picked in OStim's menu, used by your player, or by NPCs.",
};
const OSTIM_WHO = { mcm: "Picked in OStim's menu", player: 'Your player automatically', npcs: 'NPCs by voice type, ID or race' };
const DDF_MODES = { player: 'Player voice', voicetype: 'NPCs by voice type', npc: 'NPCs by ID' };
// "Copy from another project": the same kind, or PCHT and SPVS with each other. DDF and PPA never mix with anything else.
const canCopy = (from, into) => from === into || (from === 'pcht' && into === 'spvs') || (from === 'spvs' && into === 'pcht');
// DDF puts {partnerName} into the subtitle only: a recorded voice leaves it out, as the official packs do.
const withoutPlaceholders = (t) => String(t || '').replace(/\s*\{[^{}]*\}/g, '').replace(/\s+([,.!?;:])/g, '$1').replace(/([,;:])(?=[.!?])/g, '').replace(/([,;:])\s*[,;:]/g, '$1').replace(/^[\s,;:]+/, '').replace(/\s{2,}/g, ' ').trim();
const ppaStem = (folder) => (String(folder || '').toLowerCase().replace(/[^a-z0-9_-]+/g, '_').replace(/^_+|_+$/g, '') || 'voice');
const SLOTS = ['FemaleCustom01', 'FemaleCustom02', 'FemaleCustom03', 'FemaleCustom04', 'FemaleCustom05', 'MaleCustom01', 'MaleCustom02', 'MaleCustom03', 'MaleCustom04', 'MaleCustom05'];
const SUB_LANGS = [['en', 'English'], ['ja', 'Japanese'], ['zh', 'Chinese'], ['fr', 'French'], ['de', 'German'], ['it', 'Italian'], ['pl', 'Polish'], ['es', 'Spanish'], ['ru', 'Russian'], ['ko', 'Korean']];
const STATUS_TIP = { empty: 'No audio yet', full: 'Has audio', partial: 'Some parts have audio', broken: 'An audio file is missing on disk', skipped: 'Left out on purpose' };
// Per project, for this session: the topics selected for Bulk ▾ and the panel's place, so Undo (which draws the page again)
// keeps them.
const MEM = new Map();
const fmtSec = (s) => (s ? s.toFixed(s < 10 ? 2 : 1) + ' s' : '–');
function kindBadge(x) {
  switch (x.target) {
    case 'pcht': return x.multi ? 'MPCHT' : 'PCHT';
    case 'spvs': return 'SPVS';
    case 'ddf': return 'DDF';
    case 'ppa': return 'PPA';
    case 'ostim': return 'OStim';
    default: return String(x.target || '?').toUpperCase();
  }
}
function kindSub(x) {
  switch (x.target) {
    case 'spvs': return `Voice slot ${x.slot}`;
    case 'pcht': return x.multi ? `Voice set ${x.prefix || '(no prefix yet)'} · ${x.gender}` : `Default PCHT voice · ${x.gender}`;
    case 'ddf': return `${DDF_MODES[x.ddfMode] || x.ddfMode} · ${x.ddfPacks} dialogue pack${x.ddfPacks === 1 ? '' : 's'}`;
    case 'ppa': return `${x.ppaWho === 'npc' ? 'NPC voice' : 'Player voice'} · ${x.ppaName || '(no pack name yet)'}`;
    case 'ostim': return `${OSTIM_WHO[x.ostimWho] || x.ostimWho} · ${x.ostimName || ''}`;
    default: return '';
  }
}

// ------------------------------------------------------------------ paths (shared with the list and the project)

async function pathsDialog(paths, onSaved) {
  const pi = h('input', { type: 'text', value: paths.pchtFolder || '', placeholder: 'e.g. D:\\MO2\\mods\\PC Head Tracking and Voice Type SE', style: { width: '100%' } });
  const si = h('input', { type: 'text', value: paths.spvsFolder || '', placeholder: 'e.g. D:\\MO2\\mods\\Smart Player Voice System', style: { width: '100%' } });
  const di = h('input', { type: 'text', value: paths.ddfFolder || '', placeholder: 'e.g. D:\\MO2\\mods', style: { width: '100%' } });
  const ai = h('input', { type: 'text', value: paths.ppaFolder || '', placeholder: 'e.g. D:\\MO2\\mods', style: { width: '100%' } });
  const oi = h('input', { type: 'text', value: paths.ostimFolder || '', placeholder: 'e.g. D:\\MO2\\mods', style: { width: '100%' } });
  const pick = (input, title) => h('button.btn.sm', { title, onclick: async () => { const f = await rpc('pick.folder', { title }); if (f) input.value = f; } }, 'Choose…');
  const ok = await modal('Installed mod folders', [
    h('div.faint', 'The tool reads these folders (it never changes them): for PCHT and SPVS the event list, the shout and vanilla-based file names, and the plugin a PCHT pack builds on (without them the built-in event list is used); for DDF the dialogue packs you can voice; for PPA and OStim whether they are installed (and, for OStim, other voice sets).'),
    h('div.col', h('div.field-label', 'PC Head Tracking folder'), h('div.row', pi, pick(pi, 'The folder with PC Head Tracking - MCM.esp')),
      h('div.faint', 'The one with the active PC Head Tracking - MCM.esp. With Multi Voice Packs support installed over PCHT (MO2), pick its folder: its version of the plugin is the one a voice set needs.')),
    h('div.col', h('div.field-label', 'Smart Player Voice System folder'), h('div.row', si, pick(si, 'The folder with SmartPlayerVoiceSystem.esp')),
      h('div.faint', 'Its SKSE\\Plugins\\AudioUtil config lists the events SPVS plays, so new SPVS events show up without a DBVO Studio update.')),
    h('div.col', h('div.field-label', 'DDF packs folder'), h('div.row', di, pick(di, "A folder with DDF packs: a mod, the MO2 mods folder or the game's Data folder")),
      h('div.faint', "Searched for TMSDynamicDialogue\\Packs (in the folder itself or in each folder in it). For MO2's mods folder only the mods the instance's selected profile switches on are read; if the profile can't be read, every mod is read and messages say a mod may be switched off. The dialogue packs you can voice, their NPC voice files, and the installed voice packs the export checks against."),
      (paths.ddfProblems || []).length ? h('details', h('summary', { style: { color: 'var(--warn)' } }, `${paths.ddfProblems.length} DDF file(s) can't be read (the others are used)`),
        h('div.mono.faint', { style: { whiteSpace: 'pre-wrap', maxHeight: '140px', overflow: 'auto' } }, paths.ddfProblems.join('\n'))) : null),
    h('div.col', h('div.field-label', 'PPA folder'), h('div.row', ai, pick(ai, 'The PPA mod folder or the MO2 mods folder')),
      h('div.faint', 'The Penetration Physics mod folder, or the MO2 mods folder. Only used to check that PPA (AccuratePenetration.dll) is there and that no other PPA voice pack uses your sound folder.')),
    h('div.col', h('div.field-label', 'OStim folder'), h('div.row', oi, pick(oi, 'The OStim Standalone mod folder or the MO2 mods folder')),
      h('div.faint', "The OStim Standalone mod folder (with OStim.esp), or the MO2 mods folder. Only used to check that OStim is installed (and its version), and, with the MO2 mods folder, that no other mod's voice set claims the same target.")),
  ], [{ label: 'Cancel', value: false }, { label: 'Save', primary: true, value: true }], { help: 'player-grunts-tool' });
  if (!ok) return;
  try { const r = await rpc('grunts.paths', { pchtFolder: pi.value.trim(), spvsFolder: si.value.trim(), ddfFolder: di.value.trim(), ppaFolder: ai.value.trim(), ostimFolder: oi.value.trim() }); onSaved && onSaved(r); } catch (e) { fail(e); }
}

function pathsBanner(paths, target, onSaved) {
  const st = {
    pcht: [paths.pchtOk, paths.pchtFolder, paths.pchtState, " A PCHT export with more or fewer lines than PCHT's own (and every Multi Voice Packs export) needs its plugin."],
    spvs: [paths.spvsOk, paths.spvsFolder, paths.spvsState, ' The built-in event list (SPVS 1.26) is used meanwhile.'],
    ddf: [paths.ddfOk, paths.ddfFolder, paths.ddfState, " Without it, only the dialogue packs you add to DBVO Studio (Setup & export → Dialogue packs) can be voiced, and the export can't check for packs that are installed already."],
    ppa: [paths.ppaOk, paths.ppaFolder, paths.ppaState, ' The export works without it; the folder only lets the tool check that PPA is installed and that no other PPA pack uses the same sound folder.'],
    ostim: [paths.ostimOk, paths.ostimFolder, paths.ostimState, " The export works without it; the folder only lets the tool check that OStim is installed and that no other voice set claims the same target."],
  }[target];
  if (!st) return null;
  const [ok, folder, state, after] = st;
  if (ok) return null;
  const why = folder ? (target === 'ostim' ? `OStim folder ${folder}: ${state}` : state) : `The ${TARGET_LONG[target]} folder isn't set.`;
  // The DDF and PPA notes can be closed (each comes back when its folder or what is found there changes).
  const closable = target === 'ppa' || target === 'ddf' || target === 'ostim';
  const hideKey = 'gr-' + target + '-banner:' + (folder || '') + '|' + (state || '');
  if (closable && store.get(hideKey, false)) return null;
  const b = h('div.banner.' + (folder && target !== 'ppa' && target !== 'ostim' ? 'bad' : 'warn') + (closable ? '.compact' : ''), h('span', why + after),
    h('div.spacer'), h('button.btn.sm', { title: 'Set the installed mod folders', onclick: () => pathsDialog(paths, onSaved) }, 'Set folders…'),
    closable ? h('button.icon-btn', { title: target === 'ppa' || target === 'ostim'
      ? `Hide this note (the ${TARGET[target]} folder is optional). It comes back when the folder's state changes.`
      : "Hide this note. It comes back when the DDF folder or what is found there changes. Setup & export → Installed mod folders still shows the folder and its state." , onclick: () => { store.set(hideKey, true); b.remove(); } }, '×') : null);
  return b;
}

// ------------------------------------------------------------------ list

export async function gruntsListView() {
  const s = await refreshState();
  const [list, paths] = await Promise.all([rpc('grunts.list'), rpc('grunts.paths', {})]);
  const view = h('div.view');
  view.append(h('div.view-head',
    h('h1', 'Player Grunts Tool'),
    helpButton('player-grunts-tool'),
    h('span.sub', 'Other Tools · voice packs for PC Head Tracking (and Multi Voice Packs), Smart Player Voice System, Dynamic Dialogue Framework, Penetration Physics and OStim Standalone.'),
    h('div.spacer'),
    h('button.btn', { title: 'The installed PCHT, SPVS, DDF, PPA and OStim folders the tool reads', onclick: () => pathsDialog(paths, () => go('grunts')) }, 'Mod folders…'),
    h('button.btn.primary', { title: 'Start a voice pack (PCHT, SPVS, DDF, PPA or OStim)', onclick: () => create(s, paths) }, '+ New project')));
  const body = h('div.view-body');
  view.append(body);
  const state = (ok, folder, text, bad = 'not readable', why = '') => h('span.badge.' + (ok ? 'b-valid' : folder ? 'b-broken' : 'b-skip'), { title: (folder || 'Not set') + (why && !ok ? ' · ' + why : '') }, ok ? text : folder ? bad : 'not set');
  body.append(h('div.stat-row', { style: { margin: '0 4px 12px' } },
    h('span', 'PC Head Tracking: ', state(paths.pchtOk, paths.pchtFolder, paths.pchtMulti ? 'with Multi Voice Packs' : 'found')),
    h('span', 'Smart Player Voice System: ', state(paths.spvsOk, paths.spvsFolder, paths.spvsState || 'found')),
    h('span', 'DDF packs: ', state(paths.ddfOk, paths.ddfFolder, paths.ddfState || 'found', 'none found', paths.ddfState)),
    h('span', 'PPA: ', state(paths.ppaOk, paths.ppaFolder, paths.ppaState || 'found', 'not found', paths.ppaState)),
    h('span', 'OStim: ', state(paths.ostimOk, paths.ostimFolder, paths.ostimState || 'found', 'not found', paths.ostimState))));
  if (!list.length) {
    body.append(h('div.empty', h('h2', 'No voice packs yet'),
      h('div', "Pick PCHT, SPVS, DDF, PPA or OStim, then drop audio on each event: attacks, hits, breathing, shouts and comments (PCHT, SPVS), the lines of DDF dialogue packs, PPA's moans and talk, or an OStim voice set's moans and lines. Import an existing pack to start from it."),
      h('div', { style: { marginTop: '14px' } }, h('button.btn.primary', { title: 'Start a voice pack (PCHT, SPVS, DDF, PPA or OStim)', onclick: () => create(s, paths) }, '+ New project'))));
    return view;
  }
  body.append(h('div.cat', h('div.cat-head', h('h3', 'Voice packs'), h('span.faint', list.length)),
    h('div.rows3', list.filter((x) => !(x.total && x.events >= x.total)).map((x) => h('div.prow', { title: 'Open this project', onclick: () => go('grunt', { id: x.id }) },
      h('div.row', h('span.title.ellipsis.grow', x.name), h('span.badge.b-fixed', { title: TARGET_LONG[x.target] + (x.multi ? ' · Multi Voice Packs' : '') }, kindBadge(x))),
      h('div.faint.ellipsis', kindSub(x)),
      h('div.prow-stats',
        h('div.grow', h('div.bar' + (x.total && x.events >= x.total ? '.ok' : ''), h('div.bar-fill', { style: { width: (x.total ? (100 * x.events) / x.total : 0) + '%' } }))),
        h('span.mono', { title: x.target === 'ddf' ? 'Lines with audio / all lines of the dialogue packs' : x.target === 'ostim' ? 'Groups with audio / all groups' : 'Events with audio / all events' }, `${x.events} / ${x.total}`),
        h('span.left', h('b', String(x.lines)), ' lines'))))),
    pdoneChips(list.filter((x) => x.total && x.events >= x.total), (x) => go('grunt', { id: x.id }), (x) => `${x.events}/${x.total}`, (x) => (x.target === 'ddf' ? 'every line has audio' : x.target === 'ostim' ? 'every group has audio' : 'every event has audio'))));
  return view;
}

async function create(s, paths) {
  let target = 'pcht', multi = !!paths.pchtMulti, gender = 'female', slot = 'FemaleCustom01', ddfMode = 'player', ppaWho = 'player', ostimWho = 'mcm';
  const name = h('input', { type: 'text', placeholder: 'e.g. Vampira', style: { width: '100%' } });
  const vp = h('select', { style: { width: '100%' } }, h('option', { value: '' }, '— none (import or record your own audio) —'), (s.voicePacks || []).map((v) => h('option', { value: v.id }, v.name)));
  const extra = h('div.col');
  const renderExtra = () => {
    clear(extra);
    if (target === 'pcht') {
      extra.append(
        switchEl(multi, (v) => { multi = v; renderExtra(); }, 'Multi Voice Packs support (MPCHT)', { title: 'A voice set players pick per character in the PCHT MCM; needs "Multi Voice Packs support for PC Head Tracking" and FormList Manipulator' }),
        h('div.faint', multi ? 'Exports PCHTV_<prefix>.esp, its FormList Manipulator .ini and the sounds under a prefix folder, so it installs next to other voice sets.' : 'Exports the default PCHT voice: the sound folders, and a small plugin when an event has more or fewer lines than PCHT\'s own.'),
        h('div.col', h('div.field-label', 'Voice'), segmented(multi ? [['female', 'Female'], ['male', 'Male'], ['both', 'Both']] : [['female', 'Female'], ['male', 'Male'], ['both', 'Both']], gender, (v) => { gender = v; }), h('div.faint', 'Which BYO voice type the shouts go to (both: the same files for each).')));
    } else if (target === 'spvs') {
      const sel = h('select', SLOTS.map((x) => h('option', { value: x, selected: x === slot }, x)));
      sel.addEventListener('change', () => { slot = sel.value; gender = slot.startsWith('Male') ? 'male' : 'female'; });
      extra.append(h('div.col', h('div.field-label', 'SPVS voice slot'), sel, h('div.faint', 'SPVS has five custom female and five custom male slots. Pick one no other installed pack uses.')));
    } else if (target === 'ddf') {
      extra.append(
        h('div.col', h('div.field-label', 'Who speaks'), segmented([['player', 'Your player'], ['voicetype', 'NPCs by voice type'], ['npc', 'NPCs by ID']], ddfMode, (v) => { ddfMode = v; renderExtra(); }),
          h('div.faint', ddfMode === 'player' ? 'A player voice pack: DDF lists it in its menu by its display name.'
            : ddfMode === 'voicetype' ? 'Every NPC with the voice types you pick speaks the lines with this voice.'
              : 'Each NPC you pick gets a new voice type of its own (a small plugin and a SkyPatcher file) that speaks the lines. Not tested in game.')),
        ddfMode !== 'voicetype' ? h('div.col', h('div.field-label', 'Voice'),
          segmented(ddfMode === 'player' ? [['female', 'Female'], ['male', 'Male'], ['both', 'Both']] : [['female', 'Female'], ['male', 'Male']], ddfMode === 'npc' && gender === 'both' ? 'female' : gender, (v) => { gender = v; }),
          h('div.faint', ddfMode === 'player' ? 'Which voice DDF plays the files for: a female player, a male player, or both (the same files).' : 'The new voice types are marked female or male.')) : null,
        h('div.faint', 'Pick the dialogue packs to voice in Setup & export after creating the project.'));
    } else if (target === 'ppa') {
      extra.append(
        h('div.col', h('div.field-label', 'Who speaks'), segmented([['player', 'Your player'], ['npc', 'NPCs']], ppaWho, (v) => { ppaWho = v; renderExtra(); }),
          h('div.faint', ppaWho === 'player' ? 'The groups play for the player character.' : 'The groups play for NPCs: pick their voice types, races or IDs in Setup & export.')),
        h('div.col', h('div.field-label', ppaWho === 'player' ? 'Voice' : 'NPC sex'), segmented([['female', 'Female'], ['male', 'Male'], ['both', ppaWho === 'player' ? 'Both' : 'Any']], gender, (v) => { gender = v; }),
          h('div.faint', 'PPA only plays the groups for actors of this sex (both / any: no check).')));
    } else if (target === 'ostim') {
      extra.append(
        h('div.col', h('div.field-label', 'Who uses it'), segmented([['mcm', OSTIM_WHO.mcm], ['player', OSTIM_WHO.player], ['npcs', OSTIM_WHO.npcs]], ostimWho, (v) => { ostimWho = v; renderExtra(); }),
          h('div.faint', ostimWho === 'mcm' ? "Nobody until you pick it in OStim's menu (Sound → Player voice, or an actor's voice). Other voice sets stay as they are."
            : ostimWho === 'player' ? "Your player gets it automatically (unless OStim's menu picks another voice for the player)."
              : 'NPCs with the voice types, IDs or races you list in Setup & export get it automatically.')),
        h('div.col', h('div.field-label', 'Voice'), segmented([['female', 'Female'], ['male', 'Male']], gender === 'both' ? 'female' : gender, (v) => { gender = v; }),
          h('div.faint', "The voice set's new voice type is female or male.")));
    }
  };
  // PCHT and SPVS as before; DDF and PPA, new, say in a line what they are for.
  const tdesc = h('div.faint');
  const what = (v) => (v === 'ddf' || v === 'ppa' || v === 'ostim' ? TARGET_WHAT[v] : '');
  const tsel = segmented([['pcht', 'PC Head Tracking'], ['spvs', 'Smart Player Voice System'], ['ddf', 'Dynamic Dialogue Framework'], ['ppa', 'Penetration Physics'], ['ostim', 'OStim voice']], target, (v) => { target = v; tdesc.textContent = what(v); renderExtra(); });
  tdesc.textContent = what(target);
  renderExtra();
  const ok = await modal('New voice pack', [
    h('div.col', h('div.field-label', 'Name'), name),
    h('div.col', h('div.field-label', 'For'), tsel, tdesc),
    extra,
    h('div.col', h('div.field-label', 'DBVO voice pack (optional)'), vp, h('div.faint', 'Its voice converts your recordings (Voice Changer) and reads spoken lines (text-to-speech).')),
  ], [{ label: 'Cancel', value: false }, { label: 'Create', primary: true, value: true }], { help: 'player-grunts-tool' });
  if (!ok) return;
  try {
    const g = target === 'spvs' ? (slot.startsWith('Male') ? 'male' : 'female') : (target === 'ostim' || (target === 'ddf' && ddfMode === 'npc')) && gender === 'both' ? 'female' : gender;
    const c = await rpc('grunts.create', { name: name.value.trim(), target, multi, gender: g, slot, ddfMode, ppaWho, ostimWho, voicePackId: vp.value });
    go('grunt', { id: c.id });
  } catch (e) { fail(e); }
}

// ------------------------------------------------------------------ project

export async function gruntProjectView(id) {
  await refreshState();
  let d = await withBusy(rpc('grunts.get', { id }), 'Loading the voice pack', 'Reading the events and audio…');
  let tab = store.get('gr-tab:' + id, 'events');
  let filter = store.get('gr-filter:' + id, 'all'), search = '', catFilter = '';
  let selId = store.get('gr-sel:' + id, null);
  let showInsp = store.get('gr-insp', true);
  let collapsed = new Set(store.get('gr-collapsed:' + id, []));
  // DDF and PPA: topics (groups) picked for the bulk tools with Ctrl+click and Shift+click; anchor = the last one clicked.
  const mem = MEM.get(id) || {};
  MEM.set(id, mem);
  let multi = new Set(mem.multi || []);
  let anchor = mem.anchor || null;
  let restoreInsp = mem.insp && mem.insp.sel === selId ? mem.insp.top : 0;
  const hasBulk = () => P().target === 'ddf' || P().target === 'ppa' || P().target === 'ostim';
  // Words for a project's blocks: DDF topics, PPA and OStim groups.
  const isOstim = () => P().target === 'ostim';
  const audio = new Audio();
  let playing = null;
  let saving = 0;
  const P = () => d.project;
  const evById = () => new Map(d.events.map((e) => [e.id, e]));
  let byId = evById();

  const view = h('div.view.work.grunts');
  const head = h('div.view-head');
  const body = h('div', { style: { flex: '1', minHeight: '0', display: 'flex', flexDirection: 'column' } });
  view.append(head, body);
  const saveState = h('span.save-state', 'All changes saved');
  const setSaving = (on) => { saving += on ? 1 : -1; saveState.textContent = saving > 0 ? 'Saving…' : 'All changes saved'; saveState.classList.toggle('busy', saving > 0); };

  async function call(method, params, { quiet = false } = {}) {
    setSaving(true);
    try {
      const r = await rpc(method, { id, ...params });
      // A full project has an events list; some replies carry it as .project (and use .events for a count).
      const proj = r && Array.isArray(r.events) ? r : r && r.project && Array.isArray(r.project.events) ? r.project : null;
      if (proj) { d = proj; byId = evById(); }
      return r;
    } catch (e) { if (!quiet) fail(e); throw e; } finally { setSaving(false); }
  }
  async function saveProject(o) { try { await call('grunts.save', o); renderAll(); } catch { renderAll(); } }

  // ---------------------------------------------------------------- head
  let creditsEl = null; // ElevenLabs credits left (kept across head redraws, so it isn't asked for again each time)
  function renderHead() {
    const p = P();
    const withAudio = d.events.filter((e) => e.status === 'full').length; // same rule as the status bar and the Has audio chip
    const toVoice = d.events.filter((e) => e.status !== 'skipped').length;
    const exp = h('button.btn.accent.export-btn', { title: 'Check the project, then write the voice pack to the output folder' }, icon('export', { size: 15 }), ' Export ▾');
    exp.addEventListener('click', () => popupMenu(exp, [
      { label: 'Export the voice pack', sub: p.outputFolder ? `→ ${p.outputFolder}` : 'Choose the output folder first', onclick: doExport },
      { label: 'Check only', sub: 'List problems and what the export would write; nothing is written', onclick: () => check(false) },
      { label: 'Output folder…', sub: p.outputFolder || 'Not set', onclick: pickOutput },
      p.outputFolder ? { label: 'Open the output folder', sub: p.outputFolder, onclick: () => rpc('grunts.openFolder', { id, which: 'output' }).catch(fail) } : null,
      p.lastReport ? { label: 'Last export report', sub: p.lastExportUtc ? new Date(p.lastExportUtc).toLocaleString() : '', onclick: () => showReport(p.lastReport) } : null,
    ].filter(Boolean)));
    const tabs = segmented([
      ['events', `${isOstim() ? 'Groups' : 'Events'} (${withAudio}/${toVoice})`, isOstim() ? 'Every group as a block, by category: drop audio on it' : 'Every event as a block, by category: drop audio on it'],
      ['setup', 'Setup & export', P().target === 'pcht' || P().target === 'spvs' ? 'Mod folders, PCHT / SPVS options, loudness, output and custom events' : `Mod folders, the ${TARGET[P().target]} options, loudness and output`],
    ], tab, (v) => { tab = v; store.set('gr-tab:' + id, v); renderAll(); });
    clear(head).append(
      h('button.btn.ghost.sm', { title: 'Back to the project list', onclick: () => go('grunts') }, '← Player Grunts'),
      h('h1', p.name),
      headBadge(p),
      tabs,
      helpButton(tab === 'setup' ? 'grunts-setup' : 'grunt-events'),
      h('div.spacer'),
      saveState,
      creditsEl || (creditsEl = creditsButton(null)),
      h('button.btn', { title: 'List every problem and what the export would write (nothing is written)', onclick: () => check(false) }, 'Check'),
      exp,
      h('span', { style: { width: '18px' } }),
      h('button.btn.ghost.danger.sm', { title: 'Delete this project, its recordings and generated lines (your imported files and exported packs stay)', onclick: async () => { if (await confirmBox(p.target === 'pcht' || p.target === 'spvs' ? 'Delete player voice pack project?' : 'Delete voice pack project?', 'Deletes the project with its own recordings, generated lines and the copies it made of your files to put effects on. Audio files you imported stay where they are (a file an older version put an effect on gets its original back), and so does anything you exported.', 'Delete', true)) { try { const r = await rpc('grunts.delete', { id }); if (r && r.restored) toast(`${r.restored} imported file(s) got their original back.`); go('grunts'); } catch (e) { fail(e); } } } }, 'Delete'));
  }

  function headBadge(p) {
    switch (p.target) {
      case 'pcht': return h('span.badge.b-fixed', { title: TARGET_LONG.pcht + (p.pcht.multi ? ' with Multi Voice Packs: voice set ' + (p.pcht.prefix || '?') : ' · the default PCHT voice') }, p.pcht.multi ? 'MPCHT · ' + (p.pcht.prefix || '?') : 'PCHT');
      case 'spvs': return h('span.badge.b-fixed', { title: TARGET_LONG.spvs + ' · voice slot ' + p.spvs.slot }, 'SPVS · ' + p.spvs.slot);
      case 'ddf': return h('span.badge.b-fixed', { title: TARGET_LONG.ddf + ' · ' + DDF_MODES[p.ddf.mode] }, 'DDF · ' + DDF_MODES[p.ddf.mode]);
      case 'ppa': return h('span.badge.b-fixed', { title: TARGET_LONG.ppa + (p.ppa.who === 'npc' ? ' · NPC voice' : ' · player voice') }, 'PPA · ' + (p.ppa.who === 'npc' ? 'NPCs' : 'player'));
      case 'ostim': return h('span.badge.b-fixed', { title: TARGET_LONG.ostim + ' · ' + OSTIM_WHO[p.ostim.who] }, 'OStim · ' + ({ mcm: 'menu', player: 'player', npcs: 'NPCs' }[p.ostim.who] || p.ostim.who));
      default: return h('span.badge.b-fixed', TARGET[p.target] || p.target);
    }
  }

  // ---------------------------------------------------------------- events tab
  const left = h('div.left');
  const insp = h('div.inspector');
  const filters = h('div.filters');
  const blocks = h('div.gr-blocks');
  const statusbar = h('div.statusbar');
  left.append(blocks);
  blocks.addEventListener('scroll', debounce(() => store.set('gr-scroll:' + id, blocks.scrollTop), 300));

  // One rule for every kind: an event (topic, group) has audio when every line it needs has audio. Skipped events don't count.
  const isDone = (e) => e.status === 'full';
  const counts = () => {
    const c = { all: d.events.length, empty: 0, has: 0, partial: 0, broken: 0, skipped: 0, custom: 0, extra: 0 };
    for (const e of d.events) {
      if (e.status === 'empty') c.empty++;
      if (isDone(e)) c.has++;
      if (e.status === 'partial') c.partial++;
      if (e.status === 'broken') c.broken++;
      if (e.status === 'skipped') c.skipped++;
      if (e.origin === 'custom') c.custom++;
      if (e.kind === 'pool' && P().target === 'pcht' && e.lines.length > e.baseSlots) c.extra++;
    }
    return c;
  };
  function matches(e) {
    if (catFilter && e.category !== catFilter) return false;
    if (filter === 'empty' && e.status !== 'empty') return false;
    if (filter === 'has' && !isDone(e)) return false;
    if (filter === 'partial' && e.status !== 'partial') return false;
    if (filter === 'broken' && e.status !== 'broken') return false;
    if (filter === 'skipped' && e.status !== 'skipped') return false;
    if (filter === 'custom' && e.origin !== 'custom') return false;
    if (filter === 'extra' && !(e.kind === 'pool' && e.lines.length > e.baseSlots)) return false;
    if (search) {
      const q = search.toLowerCase();
      const hay = [e.label, e.category, e.description, e.folder, e.key, e.sndr, ...e.lines.map((l) => l.file + ' ' + l.text), ...e.slots.map((s) => s.text + ' ' + (s.spoken || '')), ...((e.prompts && e.prompts.texts) || [])].join(' ').toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  }
  function renderFilters() {
    const c = counts();
    const isDdf = P().target === 'ddf';
    const chip = (k, label, tip) => (k === 'all' || filter === k || c[k] ? h('button.chip' + (filter === k ? '.on' : ''), { title: tip, onclick: () => { filter = k; store.set('gr-filter:' + id, k); renderFilters(); renderBlocks(); } }, label, ' ', h('span.n', String(c[k]))) : null);
    const q = h('input', { type: 'text', placeholder: 'Search events, files, text…', value: search, title: 'Filter the events' });
    q.addEventListener('input', debounce(() => { search = q.value.trim(); renderBlocks(); }, 200));
    const cats = [...new Set(d.events.map((e) => e.category))];
    const cs = h('select', { title: 'Show one category' }, h('option', { value: '' }, 'All categories'), cats.map((x) => h('option', { value: x, selected: x === catFilter }, x)));
    cs.addEventListener('change', () => { catFilter = cs.value; renderBlocks(); });
    const imp = h('button.btn.sm', { title: 'Bring in audio from elsewhere' }, 'Import ▾');
    const tgt = P().target;
    const others = d.others.filter((o) => canCopy(o.target, tgt));
    const packItem = {
      pcht: { label: 'Import a voice pack folder…', sub: "A PCHT or SPVS pack's mod folder (the one with Sound). Files are matched to events; an SPVS pack is mapped back to PCHT's events.", onclick: importPack },
      spvs: { label: 'Import a voice pack folder…', sub: "A PCHT or SPVS pack's mod folder (the one with Sound). Files are matched to events; a PCHT pack is mapped the way SPVS's rename tool does it.", onclick: importPack },
      ddf: { label: 'Import a DDF voice pack…', sub: "A DDF voice pack's mod folder: its voice JSON files are read and each file goes on its line in this project's dialogue packs (also into your copy of a pack). Lines that have audio keep it.", onclick: importDdf },
      ppa: { label: 'Import a PPA voice pack…', sub: "A PPA voice pack's mod folder (or its .toml): each preset becomes a group of this project, with its settings and files.", onclick: importPpa },
      ostim: { label: 'Import an OStim voice set…', sub: "A voice set's mod folder (JSON, plugin and loose audio): its sounds and dialogue lines go into the matching groups as a starting point.", onclick: importOstim },
    }[tgt];
    imp.addEventListener('click', () => popupMenu(imp, [
      packItem,
      others.length ? { label: 'Copy from another project…', sub: tgt === 'pcht' || tgt === 'spvs' ? 'Its lines go to the matching events (PCHT ↔ SPVS works too)' : `Another ${TARGET[tgt]} project's lines go to the same events`, onclick: importProject } : null,
      { label: 'Find missing files…', sub: 'Pick a folder: files that were moved are found again by name', onclick: relink },
    ].filter(Boolean)));
    clear(filters).append(
      chip('all', 'All', 'Every event'), chip('empty', 'No audio', 'Events without any line'), isDdf ? chip('has', 'Done', 'Topics where every line has audio') : chip('has', 'Has audio', isOstim() ? 'Groups where every line they need has audio' : 'Events where every part has audio'),
      P().target === 'ddf' ? chip('partial', 'Topics in part', 'Topics with some lines still without audio') : isOstim() ? chip('partial', 'Dialogue in part', 'Dialogue groups with some written lines still without audio') : chip('partial', 'Shouts in part', 'Shouts with some parts still missing'), chip('broken', 'Missing files', "A line's audio file isn't on disk any more"),
      chip('extra', 'More than PCHT\'s own', 'PCHT events with more lines than the base plugin lists (the export adds them)'),
      chip('skipped', 'Skipped', 'Left out on purpose'), chip('custom', 'Custom', 'Events you added'),
      h('div.spacer'), hasBulk() ? bulkSel : null, hasBulk() ? bulkButton() : null, searchLamp(q), cs, imp,
      P().target === 'ppa' ? h('button.btn.sm', { title: "Open every line's words (used for the optional .lip files) in one .toml file in your text editor; save it and come back, and the changes are read in", onclick: openSubtitles }, 'Words .toml')
        : P().target !== 'ddf' && !isOstim() ? h('button.btn.sm', { title: "Open every line's subtitle in one .toml file in your text editor; save it and come back, and the changes are read in", onclick: openSubtitles }, 'Subtitles .toml') : null,
      P().target === 'ppa' ? h('button.btn.sm', { title: 'Add, edit, import or export your own PPA groups, shared by every PPA project', onclick: customEventsDialog }, 'Custom groups…')
        : P().target !== 'ddf' && !isOstim() ? h('button.btn.sm', { title: 'Add, edit, import or export your own event definitions', onclick: customEventsDialog }, 'Custom events…') : null,
      h('button.btn.sm', { title: 'Show or hide the event panel', onclick: () => { showInsp = !showInsp; store.set('gr-insp', showInsp); renderAll(); } }, showInsp ? 'Hide panel ▸' : '◂ Show panel'));
  }

  // The bulk tools' menu and the "N selected" chip next to it (the chip is painted again on its own when the selection changes).
  const bulkSel = h('span.gr-bulk-sel');
  function bulkButton() {
    const ppa = P().target === 'ppa', os = isOstim();
    const b = h('button.btn.sm', { title: ppa ? 'Tag the prompts or generate takes for many groups at once' : os ? 'Tag the prompts and spoken text, or generate takes and lines, for many groups at once' : 'Tag the spoken text or generate lines for many topics at once' }, 'Bulk ▾');
    b.addEventListener('click', () => popupMenu(b, [
      { label: ppa ? 'Tag the prompts…' : os ? 'Tag the prompts and spoken text…' : 'Tag the spoken text…', sub: ppa ? "Add or remove a tag, find & replace in the groups' prompts" : os ? "Sound groups' prompts and dialogue lines' spoken text: add or remove a tag, find & replace" : 'Add or remove a tag, find & replace, back to the subtitle: whole project, a pack, topics', onclick: () => bulkTagDialog() },
      { label: ppa ? 'Generate takes…' : os ? 'Generate takes and lines…' : 'Generate lines…', sub: ppa ? "Text-to-speech: each group's takes from its prompts, added to the group" : os ? "Text-to-speech: each sound group's takes from its prompts, and one take per written line without audio" : 'Text-to-speech: one take per line without audio, saved to the line', disabled: !!app.job || !P().voicePackId,
        title: app.job ? 'Another task is running (the bar at the top)' : !P().voicePackId ? 'Pick a DBVO voice pack in Setup & export first' : '', onclick: () => bulkGenerateDialog() },
    ]));
    return b;
  }
  function paintMulti() {
    for (const x of [...multi]) if (!byId.has(x)) multi.delete(x);
    mem.multi = [...multi]; mem.anchor = anchor;
    blocks.querySelectorAll('.gr-tile').forEach((t) => t.classList.toggle('multi', multi.has(t.dataset.id)));
    const unit = P().target === 'ddf' ? 'topic' : 'group';
    clear(bulkSel);
    if (multi.size) bulkSel.append(h('span.chip.on', { title: `Picked for Bulk ▾ (Ctrl+click adds or removes one, Shift+click a range; a plain click picks one ${unit} again)` }, `${multi.size} ${unit}${multi.size === 1 ? '' : 's'} selected`),
      h('button.icon-btn', { title: 'Clear the selection', onclick: () => { multi.clear(); paintMulti(); } }, '×'));
  }
  // The topics in the order the blocks show them (folded categories left out).
  function shownOrder() {
    const groups = new Map();
    for (const e of d.events.filter(matches)) { if (!groups.has(e.category)) groups.set(e.category, []); groups.get(e.category).push(e.id); }
    return [...groups.entries()].filter(([cat]) => !(collapsed.has(cat) && !search)).flatMap(([, ids]) => ids);
  }
  // A plain click picks one topic; Ctrl+click adds or removes one; Shift+click picks the range from the last one clicked.
  function clickTile(eid, ev) {
    if (hasBulk() && (ev.ctrlKey || ev.metaKey)) {
      if (!multi.size && selId && selId !== eid && byId.has(selId)) multi.add(selId);
      if (multi.has(eid)) multi.delete(eid); else multi.add(eid);
      anchor = eid;
      paintMulti();
      if (multi.has(eid)) select(eid);
      return;
    }
    if (hasBulk() && ev.shiftKey && anchor && byId.has(anchor)) {
      const order = shownOrder();
      const a = order.indexOf(anchor), b = order.indexOf(eid);
      if (a >= 0 && b >= 0) { multi = new Set(order.slice(Math.min(a, b), Math.max(a, b) + 1)); paintMulti(); select(eid); return; }
    }
    anchor = eid;
    if (multi.size) { multi.clear(); paintMulti(); }
    select(eid);
  }
  function tileMeta(e) {
    if (e.kind === 'slots') return P().target === 'ddf' || isOstim() ? `${e.lines.length - (e.loose || 0)}/${e.slots.length} lines` : `${e.lines.length}/${e.slots.length} parts`;
    const n = e.lines.length;
    if (!n) return e.status === 'skipped' ? 'skipped' : 'no audio';
    const base = P().target === 'pcht' ? (n === e.baseSlots ? ' · as PCHT' : ` · PCHT lists ${e.baseSlots}`) : P().target === 'spvs' && e.vanilla ? ` · ${e.vanilla} fixed` : '';
    return `${n} line${n === 1 ? '' : 's'}${base}`;
  }
  function renderBlocks() {
    const keep = blocks.scrollTop;
    clear(blocks);
    const shown = d.events.filter(matches);
    if (!shown.length) { blocks.append(h('div.empty', P().target === 'ddf' && !P().ddf.packs.length ? 'No dialogue packs yet: tick the packs to voice in Setup & export → Dialogue packs.' : 'No events match.')); return; }
    const groups = new Map();
    for (const e of shown) { if (!groups.has(e.category)) groups.set(e.category, []); groups.get(e.category).push(e); }
    // Small categories (one to three events) sit side by side in one row instead of a whole row each.
    let smallRow = null;
    for (const [cat, list] of groups) {
      const small = list.length <= 3;
      const done = list.filter(isDone).length;
      const closed = collapsed.has(cat) && !search;
      const headEl = h('div.gr-cat-head', { title: closed ? 'Show this category' : 'Fold this category', onclick: () => { if (collapsed.has(cat)) collapsed.delete(cat); else collapsed.add(cat); store.set('gr-collapsed:' + id, [...collapsed]); renderBlocks(); } },
        h('span.caret', closed ? '▸' : '▾'), h('h3', cat), h('span.faint', `${done}/${list.length}`),
        h('div.gr-cat-bar', h('i', { style: { width: (100 * done / list.length) + '%' } })));
      const grid = h('div.gr-grid' + (closed ? '.hidden' : ''), small ? { style: { gridTemplateColumns: `repeat(${list.length}, 176px)` } } : {});
      for (const e of list) grid.append(tile(e));
      const catEl = h('div.gr-cat' + (small ? '.small' : ''), headEl, grid);
      if (small) {
        if (!smallRow) { smallRow = h('div.gr-smallrow'); blocks.append(smallRow); }
        smallRow.append(catEl);
      } else { smallRow = null; blocks.append(catEl); }
    }
    blocks.scrollTop = keep;
    paintMulti();
  }
  function tile(e) {
    const t = h('div.gr-tile.st-' + e.status + (e.id === selId ? '.sel' : '') + (multi.has(e.id) ? '.multi' : '') + (hasBulk() ? '.bulkable' : ''), {
      'data-id': e.id,
      title: `${e.label}${e.description ? '\n' + e.description : ''}\n${STATUS_TIP[e.status] || ''} · drop audio files here${hasBulk() ? '\nCtrl+click or Shift+click: select several for Bulk ▾' : ''}`,
      onclick: (ev) => clickTile(e.id, ev),
    },
    h('div.gr-tile-top', h('span.gr-dot'), h('span.gr-label.ellipsis', e.label),
      e.origin === 'custom' ? h('span.badge.b-player', { title: 'Your own event' }, 'custom') : null,
      e.origin === 'project' ? h('span.badge.b-player', { title: 'A group of this project only (imported or added here)' }, 'project') : null,
      e.lines.length ? h('button.icon-btn.gr-play', { title: 'Play a random line', onclick: (ev) => { ev.stopPropagation(); playLine(e.lines[Math.floor(Math.random() * e.lines.length)]); } }, '▶') : null),
    h('div.gr-tile-meta', tileMeta(e), e.missing ? h('span', { style: { color: 'var(--bad)' } }, ` · ${e.missing} missing`) : null),
    e.kind === 'slots' ? h('div.gr-parts', e.slots.map((s) => h('i' + (e.lines.some((l) => l.slot === s.id) ? '.on' : ''), { title: `${s.label}: ${s.text}` }))) : null);
    dropTarget(t, (paths) => addFiles(e, paths));
    return t;
  }
  function dropTarget(el, onPaths) {
    el.addEventListener('dragover', (ev) => { ev.preventDefault(); el.classList.add('over'); });
    el.addEventListener('dragleave', () => el.classList.remove('over'));
    el.addEventListener('drop', async (ev) => {
      ev.preventDefault(); ev.stopPropagation(); el.classList.remove('over');
      try { const paths = await droppedPaths([...(ev.dataTransfer.files || [])]); if (paths.length) onPaths(paths); } catch (err) { fail(err); }
    });
  }
  function select(eid) {
    selId = eid; store.set('gr-sel:' + id, eid);
    // Only the highlight moves (re-drawing every block on each click was slow with many events).
    blocks.querySelectorAll('.gr-tile.sel').forEach((x) => x.classList.remove('sel'));
    const t = blocks.querySelector(`.gr-tile[data-id="${CSS.escape(eid)}"]`);
    if (t) t.classList.add('sel'); else renderBlocks();
    renderInspector();
    if (!showInsp) { showInsp = true; store.set('gr-insp', true); renderAll(); }
  }

  // ---------------------------------------------------------------- audio
  async function playLine(l) {
    try {
      if (playing === l.id && !audio.paused) { audio.pause(); playing = null; return; }
      audio.src = await rpc('grunts.audio', { id, lineId: l.id });
      playing = l.id;
      await audio.play();
    } catch (e) { fail(e); }
  }

  async function addFiles(e, paths, slot) {
    try {
      const r = await call('grunts.addFiles', { eventId: e.id, paths, slot: slot || '' });
      toast(r.added ? `${e.label}: ${r.added} file${r.added === 1 ? '' : 's'} added${r.skipped ? ` (${r.skipped} already there)` : ''}.` : 'Those files are already in this event.');
      selId = e.id; store.set('gr-sel:' + id, e.id);
      renderAll();
    } catch { /* shown */ }
  }
  async function pickFiles(e, slot) {
    const f = await rpc('pick.files', { title: `Audio for ${e.label}`, filter: 'Audio|*.wav;*.xwm;*.fuz;*.mp3;*.ogg;*.flac;*.m4a;*.opus' });
    if (f && f.length) addFiles(e, f, slot);
  }
  async function line(e, l, o) {
    try { await call('grunts.line', { eventId: e.id, lineId: l.id, ...o }); renderAll(); } catch { renderAll(); }
  }
  async function record(e, slot) {
    const s = slot ? e.slots.find((x) => x.id === slot) : null;
    const ostimLine = isOstim() && e.kind === 'slots';
    const ddf = P().target === 'ddf' || ostimLine;
    const say = (t) => (ddf ? withoutPlaceholders(t) : t);
    const saved = await recordTake({ patchId: id, kind: 'grunts', subtitles: !ddf,
      line: { lineId: e.id + '|' + (slot || ''), spoken: s ? `“${say(s.text)}”` : e.label, heading: s ? `${e.label} · ${s.label}` : e.category !== e.label ? e.category : '',
        hint: ostimLine ? "The subtitle is the written line (change it in the event panel)." : ddf ? "The subtitle is the line's text in the pack (change it in your copy of the pack). {partnerName} isn't said: DDF puts the name only into the subtitle." : s ? '' : e.description, subtitle: s && !ddf ? s.text : '' } });
    if (saved) { d = await rpc('grunts.get', { id }); byId = evById(); renderAll(); }
  }
  // Text-to-speech workspace: write, tag, try as often as needed, listen and compare; only Save puts a try on the event.
  // The texts and every try are kept with the project (closing keeps them; Discard throws them away).
  async function tts(e, slot = '', line = null) {
    const key = { eventId: e.id, slot: slot || '', lineId: line ? line.id : '' };
    let dr;
    try { dr = await rpc('grunts.draft', { id, ...key }); } catch (err) { fail(err); return; }
    const V = dr.voice;
    const subPh = { spvs: 'What the subtitle shows, e.g. Got you!', pcht: 'Optional: kept with the line (PCHT shows no subtitles)', ppa: 'Optional: kept with the line (PPA shows no subtitles; the optional .lip files use it)', ddf: '' }[P().target] || '';
    const sub = h('input', { type: 'text', value: dr.subtitle, placeholder: subPh, style: { width: '100%' } });
    // DDF shows the dialogue pack's own text: it is changed in your copy of the pack, not here.
    if (P().target === 'ddf') { sub.disabled = true; sub.title = "DDF shows the pack's own text. Change it in your copy of the pack (the line's text in the event panel)."; }
    if (isOstim() && e.kind === 'slots') { sub.disabled = true; sub.title = 'The subtitle is the written line. Change it in the event panel.'; }
    const spoken = h('textarea.gr-spoken', { rows: 3, placeholder: V.engine === 'elevenlabs' ? 'What the voice gets, e.g. [effortful grunt] Hhh-AH! or [breathless] Not... yet.' : 'What the voice gets, with punctuation and formatting for delivery' }, dr.spoken);
    const saveText = debounce(() => rpc('grunts.draftText', { id, ...key, subtitle: sub.value, spoken: spoken.value }).catch(() => {}), 600);
    sub.addEventListener('input', saveText);
    spoken.addEventListener('input', saveText);
    let sendTags = V.engine !== 'voxcpm';
    let stability = V.stability, speed = V.speed, keepSeed = false;
    let tagsAsContext = !!V.ctxDefault;
    const chip = (t) => { const c = h('span.chip.tag-chip', { title: 'Insert at the cursor in the spoken text' }, t); c.addEventListener('mousedown', (ev) => ev.preventDefault()); c.addEventListener('click', () => { insertTagAtCaret(spoken, t); saveText(); }); return c; };
    const custom = h('input', { type: 'text', placeholder: '[any tag]', title: 'Type a tag and press Enter to insert it at the cursor', style: { width: '120px' } });
    custom.addEventListener('keydown', (ev) => { if (ev.key !== 'Enter' || !custom.value.trim()) return; ev.preventDefault(); let t = custom.value.trim(); if (!t.startsWith('[')) t = `[${t.replace(/[[\]]/g, '')}]`; insertTagAtCaret(spoken, t); custom.value = ''; saveText(); });
    const tagNote = V.engine === 'voxcpm' ? h('span.faint', 'VoxCPM reads [tags] aloud, so they are left out unless you turn this on; punctuation, … and CAPS still shape the delivery.')
      : V.engine === 'elevenlabs' && !V.tagModel ? h('span', { style: { color: 'var(--warn)' } }, engineTagNote('elevenlabs', { tagModel: false, model: V.model }))
      : h('span.faint', engineTagNote(V.engine, { tagModel: V.tagModel, model: V.model }));
    const tagbar = h('div.row.wrap.gr-tagbar', h('span.field-label', { style: { margin: 0 } }, 'Tags'), V.tags.map(chip), custom,
      V.engine === 'voxcpm' ? switchEl(sendTags, (v) => { sendTags = v; }, 'Send [tags]', { title: 'Leave [tags] in the text sent to VoxCPM (it reads them aloud)' }) : null,
      h('div.spacer'), h('button.btn.sm.ghost', { title: P().target === 'ddf' ? 'Copy the subtitle into the spoken text, without {partnerName}' : 'Copy the subtitle into the spoken text', onclick: () => { spoken.value = P().target === 'ddf' ? withoutPlaceholders(sub.value) : sub.value; saveText(); spoken.focus(); } }, 'Subtitle → spoken'));
    // Per-try voice settings (the voice pack stays as it is).
    const settings = h('div.row.wrap', { style: { gap: '14px' } });
    if (V.engine === 'elevenlabs') {
      const stab = V.discrete
        ? segmented([[0, 'Creative'], [0.5, 'Natural'], [1, 'Robust']], [0, 0.5, 1].reduce((a, b) => (Math.abs(b - stability) < Math.abs(a - stability) ? b : a)), (v) => { stability = Number(v); })
        : (() => { const r = h('input', { type: 'range', min: 0, max: 1, step: 0.05, value: stability }); const lbl = h('span.mono', stability.toFixed(2)); r.addEventListener('input', () => { stability = Number(r.value); lbl.textContent = stability.toFixed(2); }); return h('span.row', r, lbl); })();
      const sp = h('input', { type: 'number', min: 0.7, max: 1.2, step: 0.05, value: speed, style: { width: '70px' } });
      sp.addEventListener('change', () => { speed = Number(sp.value) || 1; });
      settings.append(h('div.tgroup', h('label', 'Stability'), stab), h('div.tgroup', h('label', 'Speed'), sp),
        V.seed != null ? h('div.tgroup', h('label', 'Seed'), switchEl(false, (v) => { keepSeed = v; }, `Keep ${V.seed}`, { title: 'Off: a new seed every try (different takes). On: the voice pack\'s seed (the same take for the same text).' })) : null,
        h('div.tgroup', h('label', 'Context'), switchEl(tagsAsContext, (v) => { tagsAsContext = v; }, 'Leading tags as context', { disabled: !V.ctxAvailable,
          title: V.ctxAvailable ? 'On: the [tags] at the start go to ElevenLabs as context (not billed, a little weaker). Off: they are part of the text and billed. The default comes from Global Settings → General & tools → Leading tags as context.' : `${V.model} takes no context: the tags stay in the text.` })));
    } else if (V.engine !== 'voxcpm') {
      const sp = h('input', { type: 'number', min: 0.5, max: 2, step: 0.05, value: speed, style: { width: '70px' } });
      sp.addEventListener('change', () => { speed = Number(sp.value) || 1; });
      settings.append(h('div.tgroup', h('label', 'Speed'), sp));
    }
    const status = h('span.faint', '');
    const genBtn = h('button.btn.primary', { title: 'Make a new try with this text and these settings (Ctrl+Enter)', disabled: !V.ready }, '▶ Generate try');
    const tries = h('div.gr-tries');
    const triesLbl = h('div.field-label');
    const saveBtn = h('button.btn.primary', {}, '');
    // Events that take any number of lines (not a part): every try can become a line. Redoing a line, the picked try replaces it.
    const many = !slot && e.kind !== 'slots';
    const saveAllBtn = h('button.btn', { title: line ? `The picked try replaces ${line.file}; every other try in the list is added after it as a line of its own (throw away the ones you don't want with 🗑 first)` : `Save every try in the list as a line of its own in ${e.label} (throw away the ones you don't want with 🗑 first)` }, '');
    const audioT = new Audio();
    const paintTries = () => {
      clear(tries);
      triesLbl.textContent = dr.tries.length ? `Tries (${dr.tries.length}) · pick the one to save` : 'Tries';
      if (!dr.tries.length) tries.append(h('div.dim', { style: { padding: '10px 4px' } }, 'No tries yet. Write the spoken text, add tags, Generate, listen; change and try again. Nothing reaches the event until you save a try.'));
      dr.tries.forEach((t, n) => {
        const sel = t.id === dr.selectedId;
        const row = h('div.gr-try' + (sel ? '.sel' : ''), { title: 'Click to pick this try', onclick: () => { dr.selectedId = t.id; rpc('grunts.draftText', { id, ...key, selectedId: t.id }).catch(() => {}); paintTries(); } },
          h('input', { type: 'radio', name: 'gr-try', checked: sel }),
          h('button.icon-btn', { title: 'Play this try', onclick: (ev) => { ev.stopPropagation(); audioT.src = t.url + '?t=' + n; audioT.play().catch(fail); } }, '▶'),
          h('b.mono', '#' + (n + 1)), h('span.mono.faint', fmtSec(t.seconds)),
          h('span.ellipsis.grow', { title: t.spoken }, t.spoken),
          h('span.faint.ellipsis', { style: { maxWidth: '240px' }, title: t.settings }, t.settings),
          h('button.icon-btn', { title: 'Throw this try away', onclick: async (ev) => { ev.stopPropagation(); try { dr = await rpc('grunts.tryDelete', { id, ...key, tryId: t.id }); paintTries(); } catch (err) { fail(err); } } }, '🗑'));
        tries.append(row);
      });
      tries.scrollTop = tries.scrollHeight;
      const target = line ? `Replace ${line.file}` : slot ? `Save to ${dr.slotLabel || 'the part'}` : `Save to ${e.label}`;
      saveBtn.textContent = dr.selectedId ? `${target} (try #${dr.tries.findIndex((t) => t.id === dr.selectedId) + 1})` : target;
      saveBtn.disabled = !dr.selectedId;
      const others = dr.tries.length - 1;
      saveAllBtn.textContent = line ? `Save all ${dr.tries.length} (#${dr.tries.findIndex((t) => t.id === dr.selectedId) + 1} replaces ${line.file}, ${others} added)` : `Save all ${dr.tries.length} tries to ${e.label}`;
      saveAllBtn.disabled = !!line && !dr.selectedId;
      saveAllBtn.style.display = many && dr.tries.length > 1 ? '' : 'none';
    };
    async function generate() {
      if (!spoken.value.trim()) { toast('Write the spoken text first.', true); spoken.focus(); return; }
      genBtn.disabled = true; status.textContent = 'Generating…';
      try {
        const r = await rpc('grunts.try', { id, ...key, spoken: spoken.value, subtitle: sub.value, stability, speed, keepSeed, sendTags, tagsAsContext: V.ctxAvailable && tagsAsContext });
        dr = r.draft; paintTries(); status.textContent = '';
        const t = dr.tries.find((x) => x.id === r.tryId);
        if (t) { audioT.src = t.url; audioT.play().catch(() => {}); }
      } catch (err) { status.textContent = ''; fail(err); } finally { genBtn.disabled = !V.ready; }
    }
    genBtn.addEventListener('click', generate);
    spoken.addEventListener('keydown', (ev) => { if (ev.key === 'Enter' && (ev.ctrlKey || ev.metaKey)) { ev.preventDefault(); generate(); } });
    let committed = null;
    saveBtn.addEventListener('click', async () => {
      try {
        const r = await rpc('grunts.commit', { id, ...key, tryId: dr.selectedId, subtitle: sub.value });
        committed = r; d = r.project; byId = evById();
        closeDialogOf(saveBtn);
      } catch (err) { fail(err); }
    });
    saveAllBtn.addEventListener('click', async () => {
      try {
        const r = await rpc('grunts.commitAll', { id, ...key, tryId: dr.selectedId || '', subtitle: sub.value });
        committed = r; d = r.project; byId = evById();
        closeDialogOf(saveAllBtn);
      } catch (err) { fail(err); }
    });
    const discard = h('button.btn.ghost.danger', { title: 'Throw away every try and the texts of this workspace' }, 'Discard all');
    let armed = false;
    discard.addEventListener('click', async () => {
      // A second click confirms (a dialog on top would close this workspace).
      if (dr.tries.length && !armed) { armed = true; discard.textContent = `Delete ${dr.tries.length} tr${dr.tries.length === 1 ? 'y' : 'ies'}? Click again`; setTimeout(() => { armed = false; discard.textContent = 'Discard all'; }, 4000); return; }
      try { d = await rpc('grunts.discard', { id, ...key }); byId = evById(); closeDialogOf(discard); } catch (err) { fail(err); }
    });
    paintTries();
    const voiceLine = V.ready ? [V.voicePack, ENGINE_NAMES[V.engine] || V.engine, V.voiceName !== V.voicePack ? V.voiceName : null, V.model].filter(Boolean).join(' · ') : (V.voicePack ? `${V.voicePack} has no ${ENGINE_NAMES[V.engine] || V.engine} voice yet.` : 'Pick a DBVO voice pack in Setup & export first.');
    await modal(`Text-to-speech · ${e.label}${dr.slotLabel ? ' · ' + dr.slotLabel : ''}`, [
      h('div.row', { style: { gap: '10px' } }, h('span.dim', 'Voice: ', h('b', voiceLine)), dr.words ? h('span.faint', `Words: “${dr.words}”`) : null),
      h('div.col', h('div.field-label', 'Subtitle'), sub),
      h('div.col', h('div.field-label', 'Spoken text · [tags] and formatting for the voice'), spoken, tagbar, tagNote),
      settings.childNodes.length ? settings : null,
      h('div.row', genBtn, status, h('div.spacer'), h('span.faint', 'Ctrl+Enter generates')),
      h('div.col', triesLbl, tries),
      h('div.row', discard, h('div.spacer'), saveAllBtn, saveBtn),
    ], [{ label: 'Close (keeps the tries)', value: null }], { wide: true, help: 'text-to-speech-workspace' });
    audioT.pause();
    if (committed) { toast(line && !committed.saved ? 'Line replaced.' : committed.replaced ? `Line replaced${committed.saved > 1 ? `, ${committed.saved - 1} added after it` : ''}.${committed.missing ? ` ${committed.missing} tr${committed.missing === 1 ? 'y was' : 'ies were'} skipped: the audio file was gone.` : ''}` : committed.saved ? `${committed.saved} lines saved to ${e.label}.${committed.missing ? ` ${committed.missing} tr${committed.missing === 1 ? 'y was' : 'ies were'} skipped: the audio file was gone.` : ''}` : 'Saved to the event.'); selId = e.id; }
    else { try { d = await rpc('grunts.get', { id }); byId = evById(); } catch { /* keep */ } }
    renderAll();
  }

  // ---------------------------------------------------------------- inspector
  // Drawing a panel again keeps its scroll position and the focused field (by data-key, else by its place), so editing,
  // removing or restoring a line, or Tab to the next line, doesn't jump to the top.
  function keepPlace(roots, draw) {
    const ae = document.activeElement;
    const inside = roots.find((r) => r && r.contains(ae));
    // Fields by place; buttons only by their data-key (a button that appears, such as ↺, would shift the places).
    const fields = (r) => [...r.querySelectorAll('input, textarea, select')];
    const focus = inside ? { root: roots.indexOf(inside), key: ae.dataset && ae.dataset.key, index: fields(inside).indexOf(ae), sel: [ae.selectionStart, ae.selectionEnd] } : null;
    const scrolls = roots.map((r) => (r ? [r.scrollTop, ...[...r.querySelectorAll('.form-page, .gr-custom-list, .gr-lines')].map((x) => x.scrollTop)] : []));
    draw();
    const restore = () => {
      roots.forEach((r, i) => {
        if (!r) return;
        if (scrolls[i][0]) r.scrollTop = scrolls[i][0];
        [...r.querySelectorAll('.form-page, .gr-custom-list, .gr-lines')].forEach((x, k) => { if (scrolls[i][k + 1]) x.scrollTop = scrolls[i][k + 1]; });
      });
      if (focus) {
        const r = roots[focus.root];
        const el = (focus.key && r.querySelector(`[data-key="${CSS.escape(focus.key)}"]`)) || (focus.index >= 0 ? fields(r)[focus.index] : null);
        if (el && document.activeElement !== el) { el.focus({ preventScroll: true }); try { if (focus.sel[0] != null) el.setSelectionRange(focus.sel[0], focus.sel[1]); } catch { /* not a text field */ } }
      }
    };
    restore();
    requestAnimationFrame(restore);
  }
  let inspFor = null;
  function renderInspector() {
    if (inspFor === selId) { inspFor = null; keepPlace([insp], () => { inspFor = selId; renderInspectorNow(); }); return; }
    inspFor = selId;
    renderInspectorNow();
    // The first drawing after the page was drawn again (Undo) goes back to where the panel was; another event starts at the top.
    const top = restoreInsp;
    restoreInsp = 0;
    insp.scrollTop = top;
    if (top) requestAnimationFrame(() => { insp.scrollTop = top; });
  }
  insp.addEventListener('scroll', debounce(() => { mem.insp = { sel: selId, top: insp.scrollTop }; }, 200));
  function renderInspectorNow() {
    clear(insp);
    const e = selId && byId.get(selId);
    if (!e) {
      insp.append(h('h3', 'Event'), h('div.dim', 'Click a block to see its lines. Drop audio files on a block to add them.'),
        h('div.help',
          ...({
            pcht: [h('p', 'PCHT plays a random file of the event. Its own plugin lists 5 per event (greetings 10); the export lists exactly your lines, so any number works.'), h('p', 'Shouts have fixed parts: one file each, matched to the words.')],
            spvs: [h('p', "SPVS plays a random file of the event's folder, any names and any number. Text becomes the subtitle (.toml)."), h('p', 'Shouts have fixed parts: one file each, matched to the words.')],
            ddf: [h('p', 'Each block is a topic of a dialogue pack. Every line of it (and the question and the answer of each pair) is one file.'), h('p', "The text is the pack's: in your own copy of a pack you can change it, add lines and remove them.")],
            ppa: [h('p', "Each block is a group: PPA plays one of its files at random when the group's triggers fire (speed, interval, chance, cum…)."), h('p', "The group's PPA settings are in the event panel.")],
            ostim: [h('p', 'Sound groups (moans, climax, reactions) are pools of takes: OStim plays one at random. Dialogue groups are written lines: each is one line of dialogue with its own audio.'), h('p', "Each group's place in the voice set and its condition are shown in its panel.")],
          }[P().target] || [])));
      return;
    }
    const p = P();
    const st = h('span.badge.' + ({ full: 'b-valid', partial: 'b-toolong', broken: 'b-broken', skipped: 'b-skip', empty: 'b-skip' }[e.status]), STATUS_TIP[e.status]);
    const gamePath = {
      pcht: () => (e.kind === 'pool' ? `Sound\\FX\\PC Head Tracking\\${p.pcht.multi ? (p.pcht.prefix || '<prefix>') + '\\' : ''}${e.folder}\\01.wav …` : 'Sound\\Voice\\PC Head Tracking - …esp\\<voice type>\\<fixed name>'),
      spvs: () => (e.kind === 'pool' ? `Sound\\SPVS_AdditionalVoice\\CustomVoiceType\\${p.spvs.slot}\\${e.folder}` : `Sound\\Voice\\SPVS_VanillaShout.esp\\SPVS_Replace${p.spvs.slot}\\…`),
      ddf: () => (p.ddf.mode === 'player' ? `Sound\\TMSDynamicDialogue\\${p.ddf.root || '<folder>'}\\…\\0001_First_four_words.${p.audio.format}` : "Where the pack's NPC voice file says: …\\VoiceTypes\\<voice type>\\….fuz"),
      ppa: () => `Sound\\Fx\\${p.ppa.packName || '<pack name>'}\\${e.folder}\\${ppaStem(e.folder)}-01.wav …`,
      ostim: () => (e.kind === 'pool' ? `Sound\\fx\\${p.ostim.root}\\${e.folder}\\001.wav …` : `Sound\\Voice\\${p.ostim.pluginFile}\\${p.ostim.voiceTypeId}\\….fuz`),
    }[p.target]();
    const drop = h('div.dropzone.gr-drop', h('b', 'Drop audio here'), h('div.faint', e.kind === 'slots' ? (p.target === 'ddf' ? 'Fills the lines without audio in order' : 'Fills the empty parts in order') : 'WAV, XWM, FUZ, MP3, OGG, FLAC…'));
    dropTarget(drop, (paths) => addFiles(e, paths));
    const canTts = !!p.voicePackId;
    const noSlots = e.kind === 'slots' && !e.slots.length; // a topic of your copy with every line removed
    const noSlotsWhy = isOstim() ? 'The group has no written lines: write one first (below)' : 'The topic has no lines: add one first';
    insp.append(
      h('div.row', h('h3.grow', e.category), st),
      h('div.gr-insp-title', e.label, e.origin === 'custom' ? h('span.badge.b-player', { style: { marginLeft: '8px' } }, 'custom') : null),
      e.description ? h('div.dim', { style: { fontSize: '12.5px' } }, e.description) : null,
      e.notes ? h('div.banner.info', { style: { margin: 0 } }, e.notes) : null,
      h('div.kv2',
        h('div', 'Folder'), h('div.kv-v.mono', { title: gamePath }, gamePath),
        p.target === 'pcht' && e.kind === 'pool' ? [h('div', 'PCHT lists'), h('div.kv-v', { title: 'How many files PCHT\'s own plugin lists for this event' }, `${e.baseSlots} (${e.sndr})`)] : null,
        p.target === 'spvs' && e.key ? [h('div', 'Category'), h('div.kv-v.mono', { title: 'The Audio Util category SPVS asks for' }, e.key)] : null,
        p.target === 'spvs' && e.vanilla ? [h('div', 'Vanilla-based'), h('div.kv-v', { title: 'The vanilla-based method uses this many fixed file names; your lines are cycled into them' }, `${e.vanilla} fixed files`)] : null,
        p.target === 'ddf' ? [h('div', 'Pack'), h('div.kv-v', { title: e.packId }, e.editable ? 'Your copy (lines can be changed)' : 'Original (read only)')] : null),
      p.target === 'ddf' ? ddfTopicTools(e) : null,
      p.target === 'ppa' ? ppaGroupTools(e) : null,
      isOstim() ? ostimGroupTools(e) : null,
      e.prompts ? renderPpaPrompts(e) : null,
      e.kind === 'pool' ? drop : null,
      h('div.row.wrap', { style: { gap: '6px' } },
        h('button.btn.sm', { title: noSlots ? noSlotsWhy : 'Choose audio files', disabled: noSlots, onclick: () => pickFiles(e) }, 'Add files…'),
        h('button.btn.sm', { title: noSlots ? noSlotsWhy : 'Record with your microphone (optionally through the Voice Changer)', disabled: !!app.job || noSlots, onclick: () => record(e) }, '🎙 Record'),
        h('button.btn.sm', { title: noSlots ? noSlotsWhy : canTts ? 'Open the text-to-speech workspace: write, tag and try until a take is right, then save it to the event' : 'Pick a DBVO voice pack in Setup & export first', disabled: !canTts || noSlots, onclick: () => tts(e, e.kind === 'slots' ? (e.slots.find((x) => !e.lines.some((l) => l.slot === x.id)) || e.slots[0]).id : '') }, 'Text-to-speech'),
        p.target === 'ddf' || (isOstim() && e.kind === 'slots') ? h('button.btn.sm', { title: noSlots ? noSlotsWhy : canTts ? `Text-to-speech for every line of this ${isOstim() ? 'group' : 'topic'} without audio, saved straight to the lines (you see the count and the cost first)` : 'Pick a DBVO voice pack in Setup & export first', disabled: !canTts || noSlots || !!app.job, onclick: () => bulkGenerateDialog('topic') }, 'Generate lines…') : null,
        e.lines.some((l) => l.exists && l.wav) ? (() => {
          const all = e.lines.filter((l) => l.exists && l.wav);
          const on = all.every((l) => l.reverb);
          return h('button.btn.sm', { title: on ? 'Take the effect off every line of this event (the originals come back)' : `${fxName(P().defaultEffect)} on every line of this event (Setup → Effects picks which effect)`, onclick: () => effectLines(on ? all : all.filter((l) => !l.reverb), on ? '' : P().defaultEffect) }, on ? `${fxShort(P().defaultEffect)} off for all` : `${fxShort(P().defaultEffect)} all lines`);
        })() : null,
        p.target === 'spvs' && e.kind === 'pool' && e.lines.length && p.audio.format !== 'xwm' ? (() => {
          const off = e.lines.every((l) => l.lipsOff);
          return h('button.btn.sm', { title: off ? 'Let the mouth move for every line of this event' : 'Keep the mouth still for every line of this event (inner thoughts, narration). The Lips switch on a line changes just that one.', onclick: () => evAction(e, { lipsOff: !off }) }, off ? 'Lips on for all' : 'Lips off for all');
        })() : null,
        p.target !== 'ddf' && !isOstim() && e.lines.some((l) => !l.text) ? h('button.btn.sm', { title: p.target === 'ppa' ? "Let Whisper fill in the empty words of this group's lines (used for the optional .lip files)" : 'Let Whisper fill in the empty subtitles of this event', onclick: () => whisperAll(e.id) }, p.target === 'ppa' ? 'Whisper the words' : 'Whisper subtitles') : null,
        h('div.spacer'),
        h('button.act-btn' + (e.skipped ? '.on.bad' : ''), { title: e.skipped ? 'Skipped (left out of the export) - click to include' : 'Skip: leave this event out of the export', onclick: () => evAction(e, { skipped: !e.skipped }) }, icon('ban')),
        e.lines.length ? h('button.act-btn', { title: 'Remove every line of this event (your files stay on disk)', onclick: async () => { if (await confirmBox('Remove all lines?', `Removes the ${e.lines.length} line(s) of ${e.label} from the project. Your audio files stay where they are; the project's own recordings and takes are deleted, and that can't be undone.`, 'Remove', true)) evAction(e, { clear: true }); } }, icon('x')) : null),
      (e.drafts || []).length ? h('div.col', { style: { gap: '4px' } }, e.drafts.map((dd) => h('button.btn.sm.gr-draft', { title: 'Open the text-to-speech workspace you left', onclick: () => tts(e, dd.slot, dd.lineId ? e.lines.find((l) => l.id === dd.lineId) || null : null) },
        `▶ ${dd.tries} unsaved tr${dd.tries === 1 ? 'y' : 'ies'}${dd.slot ? ' · ' + ((e.slots.find((x) => x.id === dd.slot) || {}).label || dd.slot) : ''}${dd.lineId ? ' · redoing a line' : ''}`))) : null,
      p.target === 'ppa' ? renderPpaPreset(e) : null,
      e.kind === 'slots' ? (p.target === 'ddf' ? renderDdfSlots(e) : isOstim() ? renderOstimLines(e) : renderSlots(e)) : renderPool(e));
  }
  async function evAction(e, o) { try { await call('grunts.event', { eventId: e.id, ...o }); renderAll(); } catch { renderAll(); } }

  function lineRow(e, l, i, slot) {
    const p = P();
    const showName = p.target === 'spvs' && e.kind === 'pool';
    // DDF lines show the pack's text in their slot row instead (it is the subtitle).
    const showText = p.target !== 'ddf' && p.target !== 'ostim' && ((p.target === 'spvs' && e.kind === 'pool') || (p.target === 'ppa' && e.spoken) || l.origin === 'generated');
    const nn = String(i + 1).padStart(e.lines.length >= 100 ? 3 : 2, '0');
    const outName = e.kind === 'slots' ? '' : {
      pcht: () => nn + '.wav',
      spvs: () => l.fileName || `${(e.key || e.folder.replace(/[^A-Za-z0-9]/g, '')).toLowerCase()}_${nn}`,
      ppa: () => `${ppaStem(e.folder)}-${nn}.wav`,
      ostim: () => `${String(i + 1).padStart(3, '0')}.wav`,
      ddf: () => '',
    }[p.target]();
    const name = showName ? h('input.gr-fname', { type: 'text', value: l.fileName, placeholder: outName, title: 'File name to export as (no extension). Empty: numbered.' }) : null;
    if (name) name.addEventListener('change', () => line(e, l, { fileName: name.value.trim() }));
    const text = showText ? h('input.gr-text', { type: 'text', value: l.text, placeholder: p.target === 'ppa' ? 'The words (optional)' : 'Subtitle (optional)', title: p.target === 'ppa' ? 'Kept with the line; the optional .lip file is made from it' : p.target === 'spvs' && e.vanilla ? 'Written to a .toml subtitle file next to the audio. SPVS shows it when this sound is set to Script-based in its MCM.' : 'Written to a .toml subtitle file next to the audio' }) : null;
    if (text) text.addEventListener('change', () => line(e, l, { text: text.value }));
    // SPVS moves the mouth for .wav and .fuz lines, never for .xwm: Lips off writes this line as .xwm.
    const allXwm = p.target === 'spvs' && p.audio.format === 'xwm';
    const lips = showName ? h('button.gr-rv.gr-lips' + (l.lipsOff || allXwm ? '' : '.on'), {
      'data-key': 'llips:' + l.id, disabled: allXwm,
      title: allXwm ? 'The export format is XWM, which SPVS always plays with a still mouth. Pick WAV or FUZ in Setup & export → Audio to choose per line.'
        : (l.lipsOff ? 'Lips off: the mouth stays still while this line plays (inner thoughts, narration). Exported as .xwm. Click to let the mouth move.' : 'Lips on: the mouth moves while this line plays. Click to keep it still (inner thoughts, narration).')
          + (e.vanilla ? ' Set this sound to Script-based in the SPVS MCM: with Vanilla-based, WAV lines never move the mouth.' : ''),
      onclick: () => line(e, l, { lipsOff: !l.lipsOff }),
    }, h('i'), 'Lips') : null;
    const meta = `${fmtSec(l.durationSeconds)}${l.channels > 1 ? ' · stereo' : ''}${l.sampleRate && l.sampleRate !== 44100 ? ' · ' + (l.sampleRate / 1000) + ' kHz' : ''}${l.origin === 'import' ? '' : ' · ' + l.origin}`;
    return h('div.gr-line' + (l.exists ? '' : '.missing'),
      h('div.row', { style: { gap: '6px', flexWrap: 'nowrap' } },
        h('button.icon-btn', { 'data-key': 'lplay:' + l.id, title: l.exists ? 'Play' : 'The file is missing: ' + l.path, disabled: !l.exists, onclick: () => playLine(l) }, '▶'),
        slot ? (p.target === 'ddf' || p.target === 'ostim' ? null : h('span.gr-slot', { title: slot.text }, slot.label)) : h('span.gr-num.mono', { title: outName ? 'Exported as ' + outName : '' }, p.target === 'pcht' && e.kind === 'pool' ? outName.replace('.wav', '') : String(i + 1)),
        h('span.ellipsis.grow', { title: l.path + (slot ? `\n“${slot.text}”` : '') }, slot && p.target !== 'ddf' && p.target !== 'ostim' ? h('span.dim', `“${slot.text}” `) : null, l.file, l.exists ? null : h('span.badge.b-broken', { style: { marginLeft: '6px' } }, 'missing')),
        h('span.gr-dur.faint', { title: meta }, fmtSec(l.durationSeconds)),
        h('button.gr-rv' + (l.reverb ? '.on' : ''), {
          'data-key': 'lrv:' + l.id,
          title: !l.exists ? 'The file is missing' : !l.wav ? 'Effects work on WAV files (replace this line with a WAV first)'
            : l.reverb ? `${fxName(l.effectId)} is on: the file itself has it (the original is kept in the project). Click to take it off; ⋯ → Effect… picks another.`
            : `${fxName(P().defaultEffect)}: ${fxDesc(P().defaultEffect)} Changes the file itself; the original is kept so it can be taken off. ⋯ → Effect… for another one; Setup → Effects to change them.`,
          disabled: !l.exists || !l.wav, onclick: () => reverb(e, l, !l.reverb),
        }, h('i'), fxShort(l.reverb ? l.effectId : P().defaultEffect)),
        e.kind === 'pool' ? h('button.icon-btn', { title: 'Move up', disabled: i === 0, onclick: () => line(e, l, { to: i - 1 }) }, '↑') : null,
        e.kind === 'pool' ? h('button.icon-btn', { title: 'Move down', disabled: i === e.lines.length - 1, onclick: () => line(e, l, { to: i + 1 }) }, '↓') : null,
        h('button.icon-btn', { 'data-key': 'lmore:' + l.id, title: 'More: replace the file, move to another event, open its folder' , onclick: (ev) => lineMenu(ev.currentTarget, e, l) }, '⋯'),
        h('button.icon-btn', { 'data-key': 'lx:' + l.id, title: "Remove this line. A file you imported stays on disk; the project's own recording or take is deleted, and that can't be undone.", onclick: () => line(e, l, { remove: true }) }, '×')),
      name || text || l.lufs != null || hasTrim(l) ? h('div.row' + (lips ? '.gr-line2' : ''), { style: { gap: '6px', paddingLeft: '26px', flexWrap: lips ? 'wrap' : 'nowrap' } }, name, text, text ? null : h('div.spacer'), lips,
        hasTrim(l) ? h('span.badge.b-skip', { title: `Trimmed ${l.trimStart.toFixed(2)} s – ${l.trimEnd ? l.trimEnd.toFixed(2) + ' s' : 'end'}${l.fadeInMs ? `, fade in ${l.fadeInMs} ms` : ''}${l.fadeOutMs ? `, fade out ${l.fadeOutMs} ms` : ''} (when listening and exporting; the file isn't changed)` }, '✂') : null,
        lufsTag(l)) : null);
  }
  // ---- effects (reverb, filters, voices), loudness, trim, variants
  const fxList = () => P().effects || [];
  const fxOf = (fid) => fxList().find((x) => x.id === fid) || (P().builtInEffects || []).find((x) => x.id === fid) || { id: fid, name: fid, description: '' };
  const fxName = (fid) => fxOf(fid).name;
  const fxDesc = (fid) => fxOf(fid).description || '';
  const fxShort = (fid) => (fid === 'inner' ? 'Reverb' : fxName(fid).split(' (')[0]);
  const hasTrim = (l) => l.trimStart > 0.0005 || l.trimEnd > 0.0005 || l.fadeInMs > 0.5 || l.fadeOutMs > 0.5;
  function lufsTag(l) {
    if (l.lufs == null) return null;
    if (l.lufs <= -70) return h('span.gr-lufs.bad', { title: 'Silent or too short to measure' }, 'silent');
    const mid = d.project.packLufs;
    const off = mid == null ? 0 : l.lufs - mid;
    const cls = Math.abs(off) > 4 ? '.bad' : l.peakDb != null && l.peakDb > -0.1 ? '.warn' : '';
    const w = Math.max(4, Math.min(100, ((l.lufs + 40) / 34) * 100));
    return h('span.gr-lufs' + cls, { title: `Loudness ${l.lufs.toFixed(1)} LUFS${l.peakDb != null ? ` · peak ${l.peakDb.toFixed(1)} dBTP` : ''}${mid != null ? ` · the pack's middle is ${mid.toFixed(1)} LUFS (${off >= 0 ? '+' : ''}${off.toFixed(1)} LU)` : ''}${Math.abs(off) > 4 ? (off > 0 ? ' · too loud compared with the pack' : ' · too quiet compared with the pack') : ''}` },
      h('i', h('b', { style: { width: w + '%' } })), `${l.lufs.toFixed(1)} LUFS`);
  }
  async function effectLines(lines, fid, force = false, soften = undefined) {
    try {
      const r = await withBusy(call('grunts.effect', { lineIds: lines.map((x) => x.id), effect: fid, force, ...(soften === undefined ? {} : { soften }) }), fid || soften ? 'Post-processing' : 'Taking the effect off', `${lines.length} line(s)…`);
      if (r.changed) { if (await confirmBox('Put the original back?', r.message, 'Put the original back', true)) return effectLines(lines, fid, true, soften); return; }
      if (r.problems && r.problems.length) toast(r.problems.slice(0, 3).join(' · '), true);
      audio.pause(); playing = null;
      renderAll();
    } catch { renderAll(); }
  }
  async function effectDialog(e, l) {
    // A click picks an effect and plays the line with it (the file isn't changed until Apply); Normal is the line as it is.
    let pick = l.reverb ? l.effectId : '';
    let soft = !!l.soften;
    const groups = {};
    for (const fx of fxList()) (groups[fx.group] = groups[fx.group] || []).push(fx);
    const tiles = [];
    const pa = new Audio();
    let playTicket = 0;
    const status = h('span.fx-play', '');
    const paint = () => tiles.forEach(([t, fid]) => t.classList.toggle('on', fid === pick));
    async function listen(fid, name) {
      const ticket = ++playTicket;
      status.textContent = `Making ${name}…`;
      try {
        const r = await rpc('grunts.fxPreview', { id, lineId: l.id, effect: fid, soften: soft });
        if (ticket !== playTicket) return;
        pa.src = r.url; await pa.play();
        status.textContent = `▶ ${name}`;
      } catch (err) { if (ticket === playTicket) status.textContent = ''; fail(err); }
    }
    const tile = (fid, name, desc, o = {}) => {
      const t = h('button.fx-tile' + (o.empty ? '.empty' : '') + (o.normal ? '.normal' : ''), {
        title: o.empty ? 'An empty slot: give it a filter or a reverb in Setup & export → Effects' : `${desc} Click to hear the line with it; double-click to apply.`, disabled: !!o.empty,
        onclick: () => { pick = fid; paint(); listen(fid, name); }, ondblclick: () => { pick = fid; document.querySelector('#modal .btn.primary')?.click(); },
      }, h('div.fx-name', name, o.badge || null), h('div.fx-desc', o.empty ? 'Empty · set it up in Setup & export → Effects' : desc));
      tiles.push([t, fid]);
      return t;
    };
    const cols = h('div.fx-cols', Object.entries(groups).map(([g, list], gi) => h('div.fx-col',
      h('div.fx-col-head', g),
      gi === 0 ? tile('', 'Normal', 'No effect: the line as it is.', { normal: true, badge: !l.reverb ? h('span.fx-badge', 'now') : null }) : null,
      list.map((fx) => tile(fx.id, fx.name, fx.description, {
        empty: fx.isEmpty,
        badge: l.reverb && fx.id === l.effectId ? h('span.fx-badge', 'now') : fx.id === P().defaultEffect ? h('span.fx-badge.dim', 'toggle') : null,
      })))));
    paint();
    const v = await modal(`Post-processing · ${l.file}`, [cols,
      h('div.row.fx-foot', status, h('div.spacer'),
        h('div.fx-soften', { title: 'Soften peaks after the effect: sharp peaks (hard consonants, clicks) turned down to 8 dB above the voice, so they don\'t distort at a high in-game gain. Works with Normal too.' },
          switchEl(soft, (x) => { soft = x; const t = tiles.find(([, fid]) => fid === pick); listen(pick, (t && t[0].querySelector('.fx-name').firstChild.textContent) || 'Normal'); }, 'Soften peaks'))),
      h('div.row.fx-foot', h('span.fx-note', 'Click an effect to hear the line with it. Apply changes the WAV file itself; the original is kept, so Normal (with Soften peaks off) puts it back.'))],
      [{ label: 'Cancel', value: false }, { label: 'Apply', primary: true, value: 'on' }], { wide: true, help: 'grunt-events' });
    pa.pause(); playTicket++;
    if (v !== 'on') return;
    const sameFx = pick ? l.reverb && pick === l.effectId : !l.reverb;
    if (!sameFx || soft !== !!l.soften) effectLines([l], pick, false, soft);
  }
  async function trimDialog(e, l) {
    const dur = l.durationSeconds || 0;
    if (!dur) { toast('The length of this line isn\'t known yet.', true); return; }
    const startIn = h('input', { type: 'range', min: 0, max: dur, step: 0.01, value: l.trimStart || 0 });
    const endIn = h('input', { type: 'range', min: 0, max: dur, step: 0.01, value: l.trimEnd || dur });
    const sl = h('span.mono'), el = h('span.mono');
    const fin = h('input', { type: 'number', min: 0, max: 2000, step: 5, value: l.fadeInMs || 0, style: { width: '80px' } });
    const fout = h('input', { type: 'number', min: 0, max: 2000, step: 5, value: l.fadeOutMs || 0, style: { width: '80px' } });
    const sync = () => { if (+startIn.value > +endIn.value - 0.05) startIn.value = Math.max(0, +endIn.value - 0.05); sl.textContent = (+startIn.value).toFixed(2) + ' s'; el.textContent = (+endIn.value).toFixed(2) + ' s'; };
    startIn.addEventListener('input', sync); endIn.addEventListener('input', sync); sync();
    const a = new Audio();
    const playSel = async () => {
      try {
        // the whole file, played from Start to End (the fades are heard after saving)
        a.src = await rpc('grunts.audio', { id, lineId: l.id, raw: true });
        a.currentTime = +startIn.value;
        const stop = +endIn.value;
        const tick = () => { if (a.currentTime >= stop) { a.pause(); a.removeEventListener('timeupdate', tick); } };
        a.addEventListener('timeupdate', tick);
        await a.play();
      } catch (err) { fail(err); }
    };
    const v = await modal(`Trim and fade · ${l.file}`, [
      h('div.rec-trim', h('div.row', h('span.faint', 'Start'), startIn, sl), h('div.row', h('span.faint', 'End'), endIn, el)),
      h('div.row', { style: { gap: '10px' } }, h('span.faint', 'Fade in'), fin, h('span.faint', 'ms · Fade out'), fout, h('span.faint', 'ms'), h('div.spacer'), h('button.btn.sm', { title: 'Play from Start to End', onclick: playSel }, '▶ Play selection')),
      h('div.faint', 'The file isn\'t changed: the cut and the fades are used when listening and exporting, and can be changed or reset any time.'),
    ], [{ label: 'Cancel', value: false }, { label: 'Reset', value: 'reset' }, { label: 'Save', primary: true, value: true }], { help: 'grunt-events' });
    a.pause();
    if (!v) return;
    const o = v === 'reset' ? { start: 0, end: 0, fadeIn: 0, fadeOut: 0 } : { start: +startIn.value, end: +endIn.value >= dur - 0.005 ? 0 : +endIn.value, fadeIn: +fin.value || 0, fadeOut: +fout.value || 0 };
    try { await call('grunts.trim', { lineId: l.id, ...o }); renderAll(); } catch { /* shown */ }
  }
  async function variantsDialog(e, l) {
    const count = h('input', { type: 'number', min: 1, max: 12, value: 4, style: { width: '70px' } });
    const pitch = h('input', { type: 'number', min: 0, max: 25, step: 0.5, value: 3, style: { width: '70px' } });
    const speed = h('input', { type: 'number', min: 0, max: 25, step: 0.5, value: 3, style: { width: '70px' } });
    const ok = await modal(`Variants of ${l.file}`, [
      h('div.dim', 'New lines made from this one, each a little higher or lower and faster or slower, so a pool doesn\'t repeat the same grunt.'),
      h('div.row', { style: { gap: '10px' } }, h('span.faint', 'How many'), count, h('span.faint', 'Pitch ±'), pitch, h('span.faint', '% · Speed ±'), speed, h('span.faint', '%')),
      h('div.faint', 'They are spread evenly over the range (never the original itself) and added right after this line. Its trim, fades and subtitle carry over.'),
    ], [{ label: 'Cancel', value: false }, { label: 'Make them', primary: true, value: true }], { help: 'grunt-events' });
    if (!ok) return;
    try { const r = await withBusy(call('grunts.variants', { eventId: e.id, lineId: l.id, count: +count.value || 4, pitch: +pitch.value || 0, speed: +speed.value || 0 }), 'Making variants', '…'); toast(`${r.added} variant(s) added.`); renderAll(); } catch { /* shown */ }
  }
  async function whisperAll(eventId) {
    try { const r = await call('grunts.whisperAll', { eventId: eventId || '' }); toast(r.queued ? 'Whisper subtitles: queued after the running task.' : `Whisper is filling in ${r.lines} empty subtitle(s)…`); } catch { /* shown */ }
  }
  async function measure(all) {
    try { const r = await call('grunts.measure', { all: !!all }); if (r.queued) toast('Loudness measuring: queued after the running task.'); } catch { /* shown */ }
  }
  async function reverb(e, l, on, force = false) {
    try {
      const r = await call('grunts.reverb', { lineId: l.id, on, force });
      if (r.changed) {
        if (await confirmBox('Take the reverb off?', r.message, 'Put the original back', true)) return reverb(e, l, on, true);
        return;
      }
      if (playing === l.id) { audio.pause(); playing = null; }
      renderAll();
    } catch { renderAll(); }
  }
  // Subtitle for any line (not only text-to-speech ones), with Whisper's suggestion from the audio.
  async function subtitleDialog(e, l) {
    const inp = h('input', { type: 'text', value: l.text || '', placeholder: { spvs: 'What the subtitle shows', pcht: 'The words (PCHT shows no subtitles; .fuz files get lip sync from it)', ppa: 'The words (PPA shows no subtitles; the optional .lip files use them)' }[P().target] || '', style: { width: '100%' } });
    const note = h('span.faint', '');
    const sug = h('button.btn.sm', { title: 'Let Whisper (the WAV to LIP Tool\'s settings) listen to the line and suggest the words' }, 'Suggest with Whisper');
    sug.addEventListener('click', async () => {
      sug.disabled = true; note.textContent = 'Whisper is listening…';
      try { const r = await rpc('grunts.transcribe', { id, lineId: l.id }); if (r.text) { inp.value = r.text; inp.focus(); inp.select(); note.textContent = 'Suggested: check it before saving.'; } else note.textContent = 'Whisper heard no words.'; }
      catch (err) { note.textContent = ''; fail(err); } finally { sug.disabled = false; }
    });
    inp.addEventListener('keydown', (ev) => { if (ev.key === 'Enter') { ev.preventDefault(); document.querySelector('#modal .btn.primary')?.click(); } });
    const ok = await modal(`Subtitle · ${l.file}`, [
      h('div.dim', `${e.category} · ${e.label}`),
      inp, h('div.row', sug, note, h('div.spacer'), h('button.btn.sm.ghost', { title: 'Play the line', onclick: () => playLine(l) }, '▶ Play')),
    ], [{ label: 'Cancel', value: false }, { label: 'Save', primary: true, value: true }], { help: 'grunt-events' });
    if (ok) line(e, l, { text: inp.value.trim() });
  }
  function lineMenu(anchor, e, l) {
    popupMenu(anchor, [
      P().target === 'ppa' ? { label: 'Words…', sub: l.text ? `“${l.text}”` : 'Write the words (for the optional .lip file), or let Whisper suggest them from the audio', onclick: () => subtitleDialog(e, l) }
        : P().target !== 'ddf' && !isOstim() ? { label: 'Apply subtitles…', sub: l.text ? `“${l.text}”` : 'Write the subtitle, or let Whisper suggest it from the audio', onclick: () => subtitleDialog(e, l) } : null,
      l.exists && l.wav ? { label: 'Post-processing…', sub: [l.reverb ? `On: ${fxName(l.effectId)}` : null, l.soften ? 'Soften peaks' : null].filter(Boolean).join(' · ') || 'Effects (reverb, cave, radio, telepathy…) and Soften peaks', onclick: () => effectDialog(e, l) }
        : l.exists ? { label: 'Post-processing…', sub: `Effects and Soften peaks change the WAV file itself, and this line is a .${(l.file.split('.').pop() || '').toLowerCase()}. Replace the file with a WAV first.`, disabled: true, onclick: () => {} } : null,
      l.exists ? { label: 'Trim and fade…', sub: hasTrim(l) ? 'Trimmed (click to change or reset)' : 'Cut the start or end, fade in or out (the file isn\'t changed)', onclick: () => trimDialog(e, l) } : null,
      l.exists && e.kind === 'pool' ? { label: 'Make variants…', sub: 'Pitch and speed variants of this line to fill the pool', onclick: () => variantsDialog(e, l) } : null,
      { label: 'Replace the file…', sub: 'Keep the line (its place, name and text), use another audio file', onclick: async () => { const f = await rpc('pick.file', { title: 'Replacement audio', filter: 'Audio|*.wav;*.xwm;*.fuz;*.mp3;*.ogg;*.flac;*.m4a;*.opus' }); if (f) line(e, l, { replace: f }); } },
      P().voicePackId ? { label: 'New tries with text-to-speech…', sub: 'Make takes for this line in the workspace; saving one replaces this line\'s audio', onclick: () => tts(e, l.slot || '', l) } : null,
      e.kind === 'pool' ? { label: 'Move to another event…', onclick: () => moveDialog(e, l) } : null,
      l.exists ? { label: 'Show in its folder', sub: l.path, onclick: () => rpc('open.path', { path: l.path.replace(/[\\/][^\\/]*$/, '') }).catch(fail) } : null,
    ].filter(Boolean));
  }
  async function moveDialog(e, l) {
    const sel = h('select', { style: { width: '100%' } }, d.events.filter((x) => x.kind === 'pool' && x.id !== e.id).map((x) => h('option', { value: x.id }, `${x.category} · ${x.label}`)));
    const ok = await modal('Move the line', [h('div', l.file), sel], [{ label: 'Cancel', value: false }, { label: 'Move', primary: true, value: true }]);
    if (ok) line(e, l, { moveTo: sel.value });
  }
  function renderPool(e) {
    if (!e.lines.length) return h('div.faint', { style: { padding: '6px 0' } }, { pcht: "No lines: the event stays silent (as with PCHT's own empty folders).", spvs: 'No lines: SPVS skips this event.', ppa: 'No lines: no preset is written for this group.', ostim: 'No takes: the group gets no sound descriptor and stays silent.' }[P().target] || 'No lines.');
    return h('div', h('div.field-label', `Lines (${e.lines.length})`), h('div.gr-lines', e.lines.map((l, i) => lineRow(e, l, i))));
  }
  function renderSlots(e) {
    return h('div', h('div.field-label', `Parts (${e.lines.length}/${e.slots.length})`),
      h('div.gr-lines', e.slots.map((s) => {
        const l = e.lines.find((x) => x.slot === s.id);
        if (l) return lineRow(e, l, 0, s);
        const row = h('div.gr-line.empty-slot', h('div.row', { style: { gap: '6px', flexWrap: 'nowrap' } },
          h('span.gr-slot', { title: s.text }, s.label), h('span.grow.dim', `“${s.text}”`, s.patch ? h('span.faint', { title: 'Dawnguard / Dragonborn shout (PC Head Tracking - Patch.esp)' }, ' · DLC') : null),
          h('button.btn.sm', { title: 'Choose a file for this part', onclick: () => pickFiles(e, s.id) }, 'Add…'),
          h('button.icon-btn', { title: 'Record this part', onclick: () => record(e, s.id) }, '🎙'),
          P().voicePackId ? h('button.icon-btn', { title: 'Text-to-speech for this part', onclick: () => tts(e, s.id) }, 'T') : null));
        dropTarget(row, (paths) => addFiles(e, paths.slice(0, 1), s.id));
        return row;
      })));
  }

  function renderStatus() {
    const c = counts();
    const lines = d.events.reduce((n, e) => n + e.lines.length, 0);
    const missing = d.events.reduce((n, e) => n + e.missing, 0);
    clear(statusbar).append(
      h('span.stat', h('b', String(c.has)), ` of ${c.all - c.skipped} ${isOstim() ? 'groups' : P().target === 'ddf' ? 'topics' : 'events'} have audio · `, h('b', String(lines)), ' lines', missing ? h('span', { style: { color: 'var(--bad)' } }, ` · ${missing} file(s) missing`) : null,
        { ddf: () => h('span.faint', ' · topics of the dialogue packs'), ppa: () => h('span.faint', " · built-in groups and this project's own"), ostim: () => h('span.faint', " · built-in groups and this project's own") }[P().target]?.()
          || (d.catalog.source === 'installed' ? h('span.faint', { title: d.catalog.sourceInfo }, ` · events read from the installed ${TARGET[P().target]}`) : h('span.faint', ' · built-in event list'))),
      h('div.spacer'),
      d.orphans.length ? h('button.btn.sm.ghost', { title: isOstim() ? "Audio of groups this project doesn't have now (removed groups: restore them in Setup & export)" : 'Lines of events the current event list doesn\'t have', onclick: orphansDialog }, `${d.orphans.length} unknown ${isOstim() ? 'group' : 'event'}(s)`) : null,
      lines ? h('button.btn.sm.ghost', { title: 'Measure every line\'s loudness (LUFS) and peak; lines far from the pack\'s middle are flagged in Check', onclick: () => measure(true) }, 'Measure loudness') : null,
      lines && P().target !== 'ddf' && !isOstim() ? h('button.btn.sm.ghost', { title: P().target === 'ppa' ? "Let Whisper fill in every line's empty words (one model load for all)" : 'Let Whisper fill in every empty subtitle of the project (one model load for all)', onclick: () => whisperAll('') }, P().target === 'ppa' ? 'Whisper all words' : 'Whisper all subtitles') : null,
      h('button.btn.sm', { title: 'List every problem before exporting', onclick: () => check(false) }, 'Check'));
  }
  async function orphansDialog() {
    const why = {
      pcht: "A custom event was deleted, or the installed mod no longer has them. Adding the event again brings its lines back.",
      spvs: "A custom event was deleted, or the installed mod no longer has them. Adding the event again brings its lines back.",
      ddf: "Their dialogue pack isn't voiced by this project any more (unticked in Dialogue packs), your copy was deleted, or a topic was removed from the pack. Ticking the pack again (or adding it back) brings the lines back.",
      ppa: "A group of this project was removed, or a custom group was deleted. Adding a group with the same folder again brings its lines back.",
      ostim: "A group of this project was removed (Ctrl+Z brings it back), or the audio belongs to a group this version doesn't have.",
    }[P().target] || '';
    const box = h('div.col', { style: { gap: '4px', maxHeight: '260px', overflow: 'auto' } });
    const paint = () => {
      clear(box);
      if (!d.orphans.length) { box.append(h('div.dim', 'None left.')); return; }
      for (const o of d.orphans) box.append(h('div.row', { style: { gap: '6px' } }, h('span.mono.grow', { style: { wordBreak: 'break-all' } }, `${o.id}  (${o.lines} lines)`),
        h('button.btn.sm.ghost.danger', { title: 'Take these lines out of the project', onclick: async () => {
          if (!(await confirmBox('Forget these lines?', `Takes the ${o.lines} line(s) of ${o.id} out of the project. Your imported files stay on disk; the project's own recordings of them stay in the project folder until it is deleted.`, 'Forget', true))) return;
          try { await call('grunts.event', { eventIds: [o.id], forget: true }); paint(); } catch { /* shown */ }
        } }, 'Forget')));
    };
    paint();
    const v = await modal('Lines of unknown events', [
      h('div', "These events have lines in the project but aren't in the event list any more. They are not exported. " + why), box,
    ], [{ label: 'Close', value: false }, { label: 'Forget all of them', danger: true, value: true }]);
    if (v && d.orphans.length && (await confirmBox('Forget all of them?', `Takes the lines of ${d.orphans.length} unknown event(s) out of the project. Your imported files stay on disk.`, 'Forget all', true))) {
      try { await call('grunts.event', { eventIds: d.orphans.map((o) => o.id), forget: true }); } catch { /* shown */ }
    }
    renderAll();
  }

  async function openSubtitles() {
    try { const r = await call('grunts.subtitles', { action: 'open' }); toast(`Opened ${r.path}. Save it and come back here: the changes are read in.`); } catch { /* shown */ }
  }
  // Coming back from the editor: read the subtitles .toml if it was saved.
  async function syncSubtitles() {
    if (!document.body.contains(view)) { window.removeEventListener('focus', syncSubtitles); return; }
    try { const r = await call('grunts.subtitles', { action: 'sync' }, { quiet: true }); if (r.changed) { toast(`${r.changed} subtitle(s) read from the .toml.`); renderAll(); } } catch { /* ignore */ }
  }
  window.addEventListener('focus', syncSubtitles);

  // ---------------------------------------------------------------- import
  async function importPack() {
    const f = await rpc('pick.folder', { title: 'The voice pack\'s mod folder (the one holding Sound)' });
    if (!f) return;
    try {
      const r = await withBusy(call('grunts.importPack', { path: f }), 'Importing', 'Matching the pack\'s files to the events…');
      toast(r.files ? `${r.files} file(s) added to ${r.events} event(s).${r.notes.length ? ' ' + r.notes.join(' ') : ''}` : (r.notes.join(' ') || 'Nothing new found.'), !r.files);
      renderAll();
    } catch { /* shown */ }
  }
  async function importDdf() {
    if (!P().ddf.packs.length) { toast('Pick the dialogue packs the voice pack is for first (Setup & export → Dialogue packs).', true); return; }
    const f = await rpc('pick.folder', { title: "The DDF voice pack's mod folder (the one holding TMSDynamicDialogue and Sound)" });
    if (!f) return;
    try {
      let r = await withBusy(call('grunts.importDdf', { path: f }), 'Importing', "Matching the voice pack's files to the lines…");
      if (r.choose) {
        const sel = h('select', { style: { width: '100%' } }, r.choose.map((x) => h('option', { value: x.key }, `${x.name} · ${x.files} file(s)`)));
        const ok = await modal('Which voice?', [h('div', 'That folder holds several voices (voice profiles, or NPC voice files). Pick the one to import; the others are left out.'), sel],
          [{ label: 'Cancel', value: false }, { label: 'Import', primary: true, value: true }], { help: 'ddf-packs' });
        if (!ok) return;
        r = await withBusy(call('grunts.importDdf', { path: f, voice: sel.value }), 'Importing', "Matching the voice pack's files to the lines…");
      }
      await modal('DDF voice pack imported', [h('div', r.files ? `${r.files} file(s) added to ${r.events} topic(s).` : 'Nothing new was added.'), r.notes.length ? h('ul', r.notes.slice(0, 20).map((x) => h('li', x))) : null]);
      renderAll();
    } catch { /* shown */ }
  }
  async function importPpa() {
    const how = await modal('Import a PPA voice pack', [h('div', "Pick the pack's mod folder (the one with SKSE and Sound) or its .toml. A preset that is one of the built-in groups (by its name, like Moancalm → Calm moans, or its one cum or orgasm trigger) goes into that group with the pack's settings; every other preset becomes a group of this project. The files are used where they are. This project's own settings (pack name, who speaks, voice, master volume) stay as they are; each group keeps the pack's own who-settings. Importing the same pack again only adds files that aren't there yet.")],
      [{ label: 'Cancel', value: false }, { label: 'The .toml…', value: 'file' }, { label: 'The mod folder…', primary: true, value: 'folder' }], { help: 'ppa-packs' });
    if (!how) return;
    const f = how === 'file' ? await rpc('pick.file', { title: 'The PPA voice config', filter: 'PPA voice config|*.toml' }) : await rpc('pick.folder', { title: "The PPA voice pack's mod folder" });
    if (!f) return;
    try {
      const r = await withBusy(call('grunts.importPpa', { path: f }), 'Importing', 'Reading the voice config and its files…');
      await modal('PPA voice pack imported', [h('div', `${r.groups} group(s), ${r.files} file(s) added.`), r.notes.length ? h('ul', r.notes.slice(0, 20).map((x) => h('li', x))) : null]);
      renderAll();
    } catch { /* shown */ }
  }
  async function importProject() {
    const tgt = P().target;
    const sel = h('select', { style: { width: '100%' } }, d.others.filter((o) => canCopy(o.target, tgt)).map((o) => h('option', { value: o.id }, `${o.name} · ${TARGET[o.target] || o.target} · ${o.lines} lines`)));
    const how = tgt === 'pcht' || tgt === 'spvs' ? "Each of its lines is added to the matching event here (between PCHT and SPVS, with SPVS's own event mapping)."
      : tgt === 'ostim' ? "Its own groups and its written lines come along (as new lines here, with their audio), and its sound groups' takes go to the same groups here. Your own lines stay as they are. Only OStim voice projects can be copied from."
        : `Each of its lines is added to the same event here (only ${TARGET[tgt]} projects can be copied from).`;
    const ok = await modal('Copy from another project', [sel, h('div.faint', how + ' Lines already here are skipped; its recordings are copied.')],
      [{ label: 'Cancel', value: false }, { label: 'Copy', primary: true, value: true }]);
    if (!ok) return;
    try {
      const r = await call('grunts.importProject', { fromId: sel.value });
      toast(tgt === 'ostim'
        ? (r.lines || r.takes || r.groups ? `${r.lines || 0} written line(s) (${r.lineAudio || 0} with audio), ${r.takes || 0} sound take(s) and ${r.groups || 0} group(s) copied.` : 'Nothing to copy.')
        : r.added ? `${r.added} line(s) copied${r.groups ? `, with ${r.groups} of its own group(s)` : ''}.` : 'Nothing to copy.');
      renderAll();
    } catch { /* shown */ }
  }
  async function relink() {
    const f = await rpc('pick.folder', { title: 'A folder holding the moved audio files (searched with its subfolders)' });
    if (!f) return;
    try { const r = await call('grunts.relink', { path: f }); toast(r.found ? `${r.found} missing file(s) found again.` : 'None of the missing files are in that folder.', !r.found); renderAll(); } catch { /* shown */ }
  }

  // ---------------------------------------------------------------- check and export
  async function pickOutput() {
    const f = await rpc('pick.folder', { title: 'Output folder for the voice pack (e.g. a new MO2 mod folder)' });
    if (f) await saveProject({ outputFolder: f });
  }
  function issueList(c) {
    const sev = { error: ['b-broken', 'Error'], warning: ['b-toolong', 'Warning'], info: ['b-skip', 'Note'] };
    const row = (i) => h('div.gr-issue' + (i.eventId ? '.link' : ''), { title: i.eventId ? 'Show this event' : '', onclick: i.eventId ? (e) => { closeDialogOf(e.currentTarget); tab = 'events'; selId = i.eventId; renderAll(); } : null },
      h('span.badge.' + sev[i.severity][0], sev[i.severity][1]), h('span', i.text));
    const main = c.issues.filter((i) => i.severity !== 'info').slice(0, 200);
    const notes = c.issues.filter((i) => i.severity === 'info');
    return h('div.gr-issues', main.map(row),
      notes.length ? h('details', { open: !main.length && notes.length < 12 }, h('summary.faint', `${notes.length} note(s): events without audio and other details`), notes.slice(0, 300).map(row)) : null,
      !main.length && !notes.length ? h('div.dim', 'No problems found.') : null);
  }
  async function check(thenExport) {
    let c;
    try { c = await withBusy(call('grunts.check', {}), 'Checking', 'Planning the export and building the plugin in memory…'); } catch { return; }
    const infos = c.issues.filter((i) => i.severity === 'info').length;
    const v = await modal(c.errors ? 'Fix these before exporting' : 'Ready to export', [
      h('div.stat-row', h('span', h('b', String(c.audio)), ' audio files'), h('span', h('b', String(c.files - c.audio)), ' other files'), h('span', h('b', String(c.errors)), ' errors'), h('span', h('b', String(c.warnings)), ' warnings'), infos ? h('span', h('b', String(infos)), ' notes') : null),
      c.plugins.length ? h('div.box', c.plugins.map((pl) => h('div', h('b.mono', pl.fileName), ` · ${pl.overrides ? pl.overrides + ' sound descriptor override(s)' : pl.newRecords + ' new records'} · masters ${pl.masters.join(', ')} · ESL-flagged · checked`))) : null,
      c.notes.length ? h('ul.gr-notes', c.notes.map((n) => h('li', n))) : null,
      issueList(c),
    ], c.errors ? [{ label: 'Close', primary: true, value: false }] : [{ label: 'Close', value: false }, { label: 'Export now', primary: true, value: true }], { wide: true, help: 'checking-and-exporting-packs' });
    if (v) doExport();
  }
  async function doExport(overwrite = false) {
    if (!P().outputFolder) { toast('Choose the output folder first (Export ▾ → Output folder…).', true); return; }
    try {
      const r = await call('grunts.export', { overwrite });
      if (r.started) return; // the bar at the top shows progress
      if (r.confirm) {
        const c = r.check;
        const ok = await modal('Replace files in the output folder?', [
          h('div', `${c.overwriteCount} file(s) in ${c.output} weren't written by this project and would be replaced:`),
          pathList(c.overwrite, { more: c.overwriteCount - c.overwrite.length }),
          h('div.faint', 'Pick an empty folder (a new mod folder) to keep them, or replace them.'),
        ], [{ label: 'Cancel', value: false }, { label: 'Replace them', danger: true, value: true }]);
        if (ok) doExport(true);
        return;
      }
      check(false); // errors: show them
    } catch { /* shown */ }
  }
  async function showReport(text) {
    const v = await modal('Export report', [h('pre.box.gr-report', text)], [{ label: 'Open folder', value: 'open' }, { label: 'OK', primary: true, value: true }], { wide: true, help: 'checking-and-exporting-packs' });
    if (v === 'open') rpc('grunts.openFolder', { id, which: 'output' }).catch(fail);
  }

  // ---------------------------------------------------------------- custom events
  async function customEventsDialog() {
    const target = P().target;
    let list = (await rpc('grunts.custom', { target, action: 'list' }).catch(fail)) || { events: [] };
    const box = h('div.gr-custom-list');
    const paint = () => {
      clear(box);
      if (!list.events.length) box.append(h('div.dim', { style: { padding: '8px 0' } }, 'No custom events yet.'));
      for (const e of list.events) box.append(h('div.gr-custom-row',
        h('div.grow', h('b', e.label), h('span.faint', ` · ${e.category}`), h('div.mono.faint', target === 'spvs' ? `${e.key} → ${e.folder}` : target === 'ppa' ? `Sound\\Fx\\<pack>\\${e.folder}` : `${e.sndr} → ${e.folder}`)),
        h('button.btn.sm', { title: target === 'ppa' ? 'Edit this group' : 'Edit this event', onclick: async () => { const r = await editCustom(e); if (r) { list = r; paint(); } } }, 'Edit'),
        h('button.icon-btn', { title: target === 'ppa' ? 'Delete this group (projects keep its lines; they show as an unknown event)' : 'Delete this event (projects keep its lines; they show as an unknown event)', onclick: async () => { list = await rpc('grunts.custom', { target, action: 'delete', eventId: e.id }).catch(fail) || list; paint(); } }, '×')));
    };
    paint();
    const add = h('button.btn.sm.primary', { title: target === 'ppa' ? 'Define a new group' : 'Define a new event', onclick: async () => { const r = await editCustom(null); if (r) { list = r; paint(); } } }, target === 'ppa' ? '+ Add group' : '+ Add event');
    const imp = h('button.btn.sm', { title: target === 'spvs' ? 'Import DBVO Studio event definitions (.json) or an SPVS Audio Util config (.toml): its categories become events' : 'Import DBVO Studio event definitions (.json)', onclick: async () => {
      const f = await rpc('pick.file', { title: 'Event definitions', filter: target === 'spvs' ? 'Event definitions|*.json;*.toml' : 'Event definitions|*.json' });
      if (!f) return;
      try {
        const r = await rpc('grunts.custom', { target, action: 'import', path: f });
        list = r.list; paint();
        await modal('Imported', [h('div', `${r.added} event(s) added.`), r.problems.length ? h('ul', r.problems.slice(0, 30).map((x) => h('li', x))) : null]);
      } catch (e) { fail(e); }
    } }, 'Import…');
    const exp = h('button.btn.sm', { title: 'Save your custom events to share them or use them on another PC', onclick: async () => {
      const f = await rpc('pick.folder', { title: 'Folder to save the event definitions in' });
      if (!f) return;
      try { const r = await rpc('grunts.custom', { target, action: 'export', path: f.replace(/[\\/]$/, '') + '\\DBVO Studio ' + TARGET[target] + ' events.json' }); toast(`${r.written} event(s) saved to ${r.path}.`); } catch (e) { fail(e); }
    } }, 'Export…');
    await modal(target === 'ppa' ? 'Custom PPA groups' : `Custom ${TARGET[target]} events`, [
      h('div.faint', {
        spvs: "Add an event SPVS plays that this list doesn't have yet (e.g. from a newer SPVS version): its Audio Util category key and folder. Setting the SPVS folder reads its own event list, which covers most new events by itself.",
        pcht: "Only for sound descriptors (SNDR) another plugin adds to PCHT's voice events. PCHT's own events are all listed already.",
        ppa: "Groups you want in every PPA project: a name and a folder. A new group starts with simple settings (every 2 seconds, 50% chance); change them in each project's event panel. Groups for one project only: Setup & export → Penetration Physics → Add a group.",
      }[target] || ''),
      box,
      h('div.row', add, imp, exp, h('div.spacer'), h('span.faint.mono', { title: list.path || '' }, 'Saved in the library')),
    ], [{ label: 'Close', primary: true, value: true }], { help: 'custom-events' });
    d = await rpc('grunts.get', { id }); byId = evById(); renderAll();
  }
  async function editCustom(e) {
    const target = P().target;
    const v = e || { label: '', category: 'Custom', key: '', folder: '', sndr: '', description: '', spoken: target === 'spvs' || target === 'ppa' };
    const f = (val, ph, title) => h('input', { type: 'text', value: val || '', placeholder: ph, title, style: { width: '100%' } });
    const label = f(v.label, 'e.g. Swimming', 'The name shown on the block');
    const cat = f(v.category, 'e.g. Custom', 'The category it is listed under');
    const key = f(v.key, 'e.g. SwimStart', 'The Audio Util category key SPVS\'s scripts ask for (letters, digits, _)');
    const folder = f(v.folder, { spvs: 'e.g. Swim\\Start', pcht: 'e.g. Combat\\Taunt', ppa: 'e.g. moan_soft' }[target], { spvs: "Folder under the voice slot, as in SPVS's config", pcht: 'Folder under Sound\\FX\\PC Head Tracking', ppa: "One folder name under Sound\\Fx\\<pack name> (letters, digits, _ and -)" }[target]);
    const sndr = f(v.sndr, 'e.g. _ComTaunt', 'Editor ID of the sound descriptor to override');
    const desc = f(v.description, 'When it plays (optional)', 'Shown in the event panel');
    let spoken = !!v.spoken;
    if (target === 'spvs') key.addEventListener('input', () => { if (!folder.value.trim() && !e) folder.placeholder = key.value.replace(/([a-z])([A-Z])/, '$1\\$2'); });
    const grid = h('div.gr-form',
      h('div.col', h('div.field-label', 'Name'), label), h('div.col', h('div.field-label', 'Category'), cat),
      target === 'spvs' ? h('div.col', h('div.field-label', 'Audio Util category key'), key) : target === 'pcht' ? h('div.col', h('div.field-label', 'Sound descriptor (SNDR)'), sndr) : h('div'),
      h('div.col', h('div.field-label', 'Folder'), folder),
      h('div.col.span2', h('div.field-label', 'Description'), desc),
      target === 'spvs' || target === 'ppa' ? h('div.span2', switchEl(spoken, (x) => { spoken = x; }, target === 'ppa' ? 'Spoken words (shows a text field on each line)' : 'Spoken lines (subtitles, text-to-speech)')) : null);
    const ok = await modal(target === 'ppa' ? (e ? 'Edit custom group' : 'New custom group') : e ? 'Edit custom event' : 'New custom event', [grid,
      h('div.faint', { spvs: "SPVS only plays an event its scripts ask for. A key the installed SPVS doesn't know is exported, with a warning, and plays once an SPVS version with that event is installed.", pcht: "The export overrides this descriptor like PCHT's own ones.", ppa: 'PPA plays any group the voice config lists, so a new group works without a PPA update.' }[target] || '')],
    [{ label: 'Cancel', value: false }, { label: 'Save', primary: true, value: true }], { help: 'custom-events' });
    if (!ok) return null;
    try {
      return await rpc('grunts.custom', { target, action: 'save', oldId: e ? e.id : '', event: { label: label.value.trim(), category: cat.value.trim(), key: key.value.trim(), folder: folder.value.trim() || folder.placeholder.replace(/^e\.g\. .*$/, ''), sndr: sndr.value.trim(), description: desc.value.trim(), spoken, kind: 'pool' } });
    } catch (err) { fail(err); return editCustom({ ...v, id: e ? e.id : undefined, label: label.value, category: cat.value, key: key.value, folder: folder.value, sndr: sndr.value, description: desc.value, spoken }); }
  }

  // ---------------------------------------------------------------- setup tab
  function renderSetup() {
    const p = P();
    const wrap = h('div.view-body.form-page');
    const sec = (title, help, extra, ...rows) => h('div.section', h('div.section-head', h('h2', title), help ? helpButton(help) : null, h('div.spacer'), extra), h('div.section-body', rows));
    const srow = (label, help, control) => h('div.srow', h('div.lbl', h('span', label), help ? h('small', help) : null), h('div', control));
    const text = (val, onSet, o = {}) => { const i = h('input', { type: 'text', value: val || '', placeholder: o.placeholder || '', style: { width: o.width || '100%' }, title: o.title || '' }); i.addEventListener('change', () => onSet(i.value.trim())); return i; };
    const num = (val, onSet, o = {}) => { const i = h('input', { type: 'number', value: val, min: o.min, max: o.max, step: o.step || 'any', style: { width: o.width || '90px' }, title: o.title || '' }); i.addEventListener('change', () => onSet(Number(i.value))); return i; };
    const banner = pathsBanner(d.paths, p.target, async () => { d = await rpc('grunts.get', { id }); byId = evById(); renderAll(); });
    const vsel = h('select', { style: { width: '320px' } }, h('option', { value: '' }, '— none —'), d.voices.map((v) => h('option', { value: v.id, selected: v.id === p.voicePackId }, v.name)));
    vsel.addEventListener('change', () => saveProject({ voicePackId: vsel.value }));

    wrap.append(banner || '',
      sec('Project', 'grunts-setup', null,
        srow('Name', null, text(p.name, (v) => saveProject({ name: v }))),
        voiceRow(p, srow),
        srow('DBVO voice pack', 'Its voice converts recordings (Voice Changer) and reads text-to-speech lines', vsel)),
      sec('Installed mod folders', 'player-grunts-tool', h('button.btn.sm', { title: 'Change the folders', onclick: () => pathsDialog(d.paths, async () => { d = await rpc('grunts.get', { id }); byId = evById(); renderAll(); }) }, 'Change…'),
        p.target === 'pcht' || p.target === 'spvs' ? srow('PC Head Tracking', d.paths.pchtState || 'Not set', h('div.row', h('span.mono.ellipsis.grow', d.paths.pchtFolder || '— not set —'), h('span.badge.' + (d.paths.pchtOk ? 'b-valid' : 'b-broken'), d.paths.pchtOk ? (d.paths.pchtMulti ? 'MPCHT ✓' : '✓') : '✕'))) : null,
        p.target === 'pcht' || p.target === 'spvs' ? srow('Smart Player Voice System', d.paths.spvsState || 'Not set', h('div.row', h('span.mono.ellipsis.grow', d.paths.spvsFolder || '— not set —'), h('span.badge.' + (d.paths.spvsOk ? 'b-valid' : 'b-broken'), d.paths.spvsOk ? '✓' : '✕'))) : null,
        p.target === 'ddf' ? srow('DDF packs folder', d.paths.ddfState || 'Not set', h('div.row', h('span.mono.ellipsis.grow', d.paths.ddfFolder || '— not set —'), h('span.badge.' + (d.paths.ddfOk ? 'b-valid' : 'b-broken'), d.paths.ddfOk ? '✓' : '✕'))) : null,
        p.target === 'ostim' ? srow('OStim folder', d.paths.ostimState || 'Not set', h('div.row', h('span.mono.ellipsis.grow', d.paths.ostimFolder || '— not set —'), h('span.badge.' + (d.paths.ostimOk ? 'b-valid' : 'b-broken'), d.paths.ostimOk ? '✓' : '✕'))) : null,
        p.target === 'ppa' ? srow('PPA folder', d.paths.ppaState || 'Not set', h('div.row', h('span.mono.ellipsis.grow', d.paths.ppaFolder || '— not set —'), h('span.badge.' + (d.paths.ppaOk ? 'b-valid' : 'b-broken'), d.paths.ppaOk ? '✓' : '✕'))) : null,
        srow('Event list', d.catalog.notes.join(' ') || null, h('span', {
          pcht: () => (d.catalog.source === 'installed' ? 'Read from the installed mod' : "Built in (the mod folder isn't set)"),
          spvs: () => (d.catalog.source === 'installed' ? 'Read from the installed mod' : "Built in (the mod folder isn't set)"),
          ddf: () => `The topics of the dialogue packs picked below (${d.events.length})`,
          ppa: () => `Built-in groups and ${(d.kind && d.kind.groups.length) || 0} of this project's own`,
          ostim: () => `Built-in groups and ${(d.kind && d.kind.groups.length) || 0} of this project's own`,
        }[p.target](), d.catalog.customs ? h('span.faint', ` · ${d.catalog.customs} custom`) : null))));

    if (p.target === 'ddf') wrap.append(...renderDdfSetup(sec, srow, text));
    else if (p.target === 'ppa') wrap.append(...renderPpaSetup(sec, srow, text, num));
    else if (p.target === 'ostim') wrap.append(...renderOstimSetup(sec, srow, text));
    else if (p.target === 'pcht') {
      const m = p.pcht;
      wrap.append(sec('PC Head Tracking', 'pcht-packs', null,
        srow('Multi Voice Packs (MPCHT)', 'A voice set players pick per character. Needs "Multi Voice Packs support for PC Head Tracking" and FormList Manipulator.', switchEl(m.multi, (v) => saveProject({ pcht: { multi: v } }), m.multi ? 'On: PCHTV_<prefix>.esp voice set' : 'Off: the default PCHT voice')),
        m.multi ? srow('Prefix', 'Letters and digits: the plugin, folder and voice type names', text(m.prefix, (v) => saveProject({ pcht: { prefix: v } }), { width: '220px', placeholder: 'e.g. Vampira' })) : null,
        m.multi ? srow('Name in the MCM', null, text(m.fullName, (v) => saveProject({ pcht: { fullName: v } }), { width: '320px' })) : null,
        m.multi ? srow('FormList Manipulator .ini', 'Registers the voice set in the MCM lists (needed unless you add the lines by hand)', switchEl(m.writeFlmIni, (v) => saveProject({ pcht: { writeFlmIni: v } }), `PCHTV_${m.prefix || '<prefix>'}_FLM.ini`)) : null,
        !m.multi ? srow('Plugin name', 'Only written when an event has more or fewer lines than PCHT\'s own', text(m.pluginName, (v) => saveProject({ pcht: { pluginName: v } }), { width: '320px', placeholder: p.defaultPlugin })) : null,
        srow('Dawnguard and Dragonborn shouts', 'PC Head Tracking - Patch.esp\'s shouts (Drain Vitality, Soul Tear, Durnehviir, Dragon Aspect, Cyclone, Bend Will, Battle Fury)', switchEl(m.patchShouts, (v) => saveProject({ pcht: { patchShouts: v } }), 'Write them'))));
    } else if (p.target === 'spvs') {
      const s = p.spvs;
      const slotSel = h('select', SLOTS.map((x) => h('option', { value: x, selected: x === s.slot }, x)));
      slotSel.addEventListener('change', () => saveProject({ spvs: { slot: slotSel.value } }));
      const langSel = h('select', SUB_LANGS.map(([v, n]) => h('option', { value: v, selected: v === s.subtitleLanguage }, n)));
      langSel.addEventListener('change', () => saveProject({ spvs: { subtitleLanguage: langSel.value } }));
      wrap.append(sec('Smart Player Voice System', 'spvs-packs', null,
        srow('Voice slot', 'Pick it in the SPVS MCM as Custom 1–5 (female or male)', slotSel),
        srow('Script-based method', 'Every event\'s folder: any file names and counts, lip sync with WAV and FUZ, subtitles', switchEl(s.scriptBased, (v) => saveProject({ spvs: { scriptBased: v } }), 'Write the folders')),
        srow('Vanilla-based method', 'Attacks, blocks, hits, breathing and death into the game\'s fixed file names (no delay, fixed count). SPVS recommends shipping both.', switchEl(s.vanillaBased, (v) => saveProject({ spvs: { vanillaBased: v } }), 'Write the fixed names')),
        srow('Subtitles', 'A .toml next to each line that has text', h('div.row', switchEl(s.subtitles, (v) => saveProject({ spvs: { subtitles: v } }), ''), langSel))));
    }
    const a = p.audio;
    const formatRow = {
      pcht: () => srow('Format', a.format === 'wav' ? 'WAV works everywhere (PCHT, SPVS lip sync without .lip files)' : a.format === 'xwm' ? 'Smaller; needs xWMAEncode. SPVS plays XWM without lip sync.' : 'FUZ for dialogue files (shouts, vanilla-based); pool folders get XWM. Needs xWMAEncode.',
        segmented([['wav', 'WAV'], ['xwm', 'XWM'], ['fuz', 'FUZ']], a.format, (v) => saveProject({ audio: { format: v } }))),
      spvs: () => srow('Format', a.format === 'wav' ? 'WAV works everywhere (PCHT, SPVS lip sync without .lip files)' : a.format === 'xwm' ? 'Smaller; needs xWMAEncode. SPVS plays XWM without lip sync.' : 'FUZ for dialogue files (shouts, vanilla-based); pool folders get XWM. Needs xWMAEncode.',
        segmented([['wav', 'WAV'], ['xwm', 'XWM'], ['fuz', 'FUZ']], a.format, (v) => saveProject({ audio: { format: v } }))),
      ddf: () => (p.ddf.mode === 'player'
        ? srow('Format', a.format === 'wav' ? 'A WAV with a .lip next to it (the .lip needs FaceFXWrapper and FonixData.cdf)' : ".fuz with the lip sync inside, as DDF's own packs ship them. Needs xWMAEncode; the lip sync needs FaceFXWrapper and FonixData.cdf.", segmented([['fuz', 'FUZ'], ['wav', 'WAV']], a.format, (v) => saveProject({ audio: { format: v } })))
        : srow('Format', "NPC voices are .fuz files: the dialogue pack's NPC voice file names .fuz files. Needs xWMAEncode; the lip sync needs FaceFXWrapper and FonixData.cdf.", h('span', 'FUZ'))),
      ppa: () => srow('Format', 'PPA plays PCM WAV files: mono, 16-bit, 44.1 kHz. The export also trims the silence at both ends (below -50 dB).', h('span', 'WAV, 44.1 kHz')),
      ostim: () => srow('Format', "Sound groups: WAV, mono, 16-bit, 44.1 kHz (the sound descriptors name them). Dialogue lines: .fuz with lip sync from the line's text, as the game plays dialogue (needs xWMAEncode; the lip sync needs FaceFXWrapper and FonixData.cdf).", h('span', 'WAV and FUZ, 44.1 kHz')),
    }[p.target];
    wrap.append(sec('Audio', 'loudness-and-format', null,
      formatRow(),
      srow('Soften peaks', 'On every file at export, before the loudness: sharp peaks (hard consonants, clicks) turned down so they don\'t distort at a high in-game gain. Your files aren\'t changed. Standard limits peaks to 8 dB above the voice, Strong to 6 dB. Lines with Soften peaks on in their effect are left as they are.',
        segmented([['', 'Off'], ['standard', 'Standard'], ['strong', 'Strong']], a.softenPeaks || '', (v) => saveProject({ audio: { softenPeaks: v } }))),
      srow('Loudness', 'Every file brought to the same loudness, without peaks above the ceiling', h('div.row', { style: { gap: '10px' } },
        switchEl(a.normalize, (v) => saveProject({ audio: { normalize: v } }), ''),
        h('span.faint', 'Target'), num(a.targetLufs, (v) => saveProject({ audio: { targetLufs: v } }), { min: -40, max: -6, step: 0.5, title: 'Integrated loudness (LUFS). Vanilla grunts sit around -18 to -16.' }), h('span.faint', 'LUFS'),
        h('span.faint', 'Peak ceiling'), num(a.peakDb, (v) => saveProject({ audio: { peakDb: v } }), { min: -12, max: 0, step: 0.5 }), h('span.faint', 'dBTP'))),
      srow('Extra gain', 'After normalizing, e.g. to sit the grunts under dialogue', h('div.row', num(a.gainDb, (v) => saveProject({ audio: { gainDb: v } }), { min: -24, max: 12, step: 0.5 }), h('span.faint', 'dB'))),
      p.target === 'ppa' || isOstim() ? null : srow('Sample rate', 'Mono, 16-bit', segmented([[22050, '22.05 kHz'], [44100, '44.1 kHz'], [48000, '48 kHz']], a.sampleRate, (v) => saveProject({ audio: { sampleRate: Number(v) } })))));
    wrap.append(renderEffects());
    wrap.append(sec('Output', 'checking-and-exporting-packs', null,
      srow('Output folder', 'A new mod folder is best. Exports only replace their own earlier files; others are asked about first.', h('div.row', h('span.mono.ellipsis.grow', p.outputFolder || '— not set —'), h('button.btn.sm', { title: 'Choose the output folder', onclick: pickOutput }, 'Choose…'),
        p.outputFolder ? h('button.btn.sm', { title: 'Open it', onclick: () => rpc('grunts.openFolder', { id, which: 'output' }).catch(fail) }, 'Open') : null)),
      srow('Last export', p.lastExportUtc ? new Date(p.lastExportUtc).toLocaleString() + ` · ${p.exported} files` : 'Not exported yet', h('div.row', h('button.btn.sm', { title: 'List problems and what would be written', onclick: () => check(false) }, 'Check'), p.lastReport ? h('button.btn.sm', { title: 'Show the report', onclick: () => showReport(p.lastReport) }, 'Report') : null, h('div.spacer'), h('button.btn.accent', { title: 'Write the voice pack', onclick: () => doExport() }, icon('export', { size: 15 }), ' Export')))),
      p.target === 'ddf' || isOstim() ? null : sec(p.target === 'ppa' ? 'Custom groups' : 'Custom events', 'custom-events', h('button.btn.sm', { title: p.target === 'ppa' ? 'Add, edit, import or export your own PPA groups' : 'Add, edit, import or export your own event definitions', onclick: customEventsDialog }, 'Manage…'),
        h('div.faint', { style: { padding: '10px 0' } }, `${d.catalog.customs} custom ${p.target === 'ppa' ? 'group' : 'event'}(s) for ${TARGET[p.target]}. They are kept in the library, shared by every ${TARGET[p.target]} project, and can be exported to share.`)));
    return wrap;
  }

  // The project's voice (who the files are for), per mod.
  function voiceRow(p, srow) {
    const g = (opts, help) => srow('Voice', help, segmented(opts, p.gender, (v) => saveProject({ gender: v })));
    const fmb = [['female', 'Female'], ['male', 'Male'], ['both', 'Both']];
    switch (p.target) {
      case 'pcht': return g(fmb, 'Which BYO voice type the shouts go to');
      case 'spvs': return null; // the voice slot says it
      case 'ddf':
        if (p.ddf.mode === 'player') return g(fmb, "Which DDF voice the files fill: voiceFemale, voiceMale, or both with the same files. Female or Male also hides the lines only the other sex says (both shows every line)");
        if (p.ddf.mode === 'npc') return g([['female', 'Female'], ['male', 'Male']], "The new voice types are marked female or male, and the lines only the other sex says are hidden");
        return null; // voice types say it
      case 'ppa': return p.ppa.who === 'player' ? g(fmb, "The player's sex PPA checks before playing a group (both: no check)") : null;
      case 'ostim': return g([['female', 'Female'], ['male', 'Male']], "The voice set's new voice type is marked female or male");
      default: return null;
    }
  }

  // ---------------------------------------------------------------- DDF setup
  function listEditor(values, onSave, { placeholder = '', suggestions = null, check = null, title = '' } = {}) {
    const box = h('div.col', { style: { gap: '6px' } });
    const listId = suggestions ? 'gr-sugg-' + Math.random().toString(36).slice(2, 8) : null;
    const inp = h('input', { type: 'text', placeholder, title, style: { width: '260px' }, list: listId || undefined });
    const add = () => {
      const v = inp.value.trim();
      if (!v) return;
      const why = check ? check(v) : null;
      if (why) { toast(why, true); return; }
      if (values.some((x) => x.toLowerCase() === v.toLowerCase())) { toast('That one is in the list already.', true); return; }
      onSave([...values, v]);
    };
    inp.addEventListener('keydown', (ev) => { if (ev.key === 'Enter') { ev.preventDefault(); add(); } });
    box.append(
      h('div.row.wrap', { style: { gap: '6px' } }, values.length ? values.map((v) => h('span.chip', { title: v }, v, ' ', h('button.icon-btn', { title: 'Remove ' + v, onclick: () => onSave(values.filter((x) => x !== v)) }, '×'))) : h('span.faint', '(none yet)')),
      h('div.row', { style: { gap: '6px' } }, inp, h('button.btn.sm', { title: 'Add it to the list', onclick: add }, 'Add'), suggestions ? h('datalist', { id: listId }, suggestions.map((x) => h('option', { value: x }))) : null));
    return box;
  }
  const formRef = (v) => (/^[^|]+\.(esp|esm|esl)\|(0x)?[0-9A-Fa-f]{1,8}$/i.test(v) ? null : 'Write it as Plugin|FormID, e.g. Skyrim.esm|013746.');
  const editorId = (v) => (/^[A-Za-z0-9_]+$/.test(v) ? null : 'A voice type editor ID has only letters, digits and _.');

  function renderDdfSetup(sec, srow, text) {
    const p = P();
    const dd = p.ddf;
    const K = d.kind || { packs: [], missing: [], problems: [], voiceTypes: [] };
    const out = [];
    out.push(sec('Dynamic Dialogue Framework', 'ddf-packs', null,
      srow('Who speaks', 'Your player, every NPC with some voice types, or NPCs you pick by ID', segmented(Object.entries(DDF_MODES), dd.mode, (v) => saveProject({ ddf: { mode: v } }))),
      dd.mode === 'player' ? srow('Voice profile', `The name DDF groups this voice's files under: one voice in its menu. Not "auto". Packs that share a profile count as one voice.`, text(dd.voiceProfile, (v) => saveProject({ ddf: { voiceProfile: v } }), { width: '260px', placeholder: 'e.g. Vampira.player' })) : null,
      dd.mode === 'player' ? srow('Display name', 'The name DDF shows for the voice', text(dd.displayName, (v) => saveProject({ ddf: { displayName: v } }), { width: '320px', placeholder: p.name })) : null,
      dd.mode === 'voicetype' ? srow('Voice types', 'Every NPC with one of these voice types speaks the lines with this voice (NPCs from other mods too). Type the editor ID, e.g. FemaleSultry.',
        listEditor(dd.voiceTypes, (list) => saveProject({ ddf: { voiceTypes: list } }), { placeholder: 'e.g. FemaleSultry', suggestions: K.voiceTypes, check: editorId })) : null,
      dd.mode === 'npc' ? srow('NPCs', 'Each NPC gets a new voice type (a small ESL plugin and a SkyPatcher file, which needs iEnableNPCPatching=1). Their other voiced dialogue is made for their old voice type, so it plays without a voice for them. An NPC with a voice type of its own (most named followers) is better voiced with "NPCs by voice type". Not tested in game.', npcEditor(dd)) : null,
      dd.mode !== 'player' ? null : srow('Folder name', "Keeps this voice's files apart from other packs: Sound\\TMSDynamicDialogue\\<folder> and TMSDynamicDialogue\\Packs\\<folder>. Letters, digits, _ and -.", text(dd.root, (v) => saveProject({ ddf: { root: v } }), { width: '220px', placeholder: p.defaultRoot })),
      dd.mode !== 'player' ? srow('BSA', 'Pack the audio into one BSA with a small plugin that loads it, as the official NPC voice packs ship. Off: loose files.', switchEl(dd.bsa, (v) => saveProject({ ddf: { bsa: v } }), dd.bsa ? `${p.ddfPlugin}.bsa + .esp` : 'Loose files')) : null,
      dd.mode !== 'player' ? srow('Plugin name', dd.mode === 'npc' ? 'The plugin with the new voice types (it also loads the BSA)' : 'The plugin that loads the BSA (only written with BSA on)', text(dd.pluginName, (v) => saveProject({ ddf: { pluginName: v } }), { width: '320px', placeholder: p.ddfPlugin })) : null,
      srow('Your copies', "Write the dialogue file and the NPC voice file of each of your copies (below) with this export. Turn it off in all but one project when several projects voice the same copy, or DDF finds two packs with one ID. The copy's NPC voice file keeps the original's NPC voices for unchanged lines.", switchEl(dd.writeDialogueCopies, (v) => saveProject({ ddf: { writeDialogueCopies: v } }), "Write the copy's dialogue file"))));

    // Dialogue packs: pick, add, copy, remove.
    const add = h('button.btn.sm', { title: 'Add a dialogue pack to DBVO Studio from its JSON, its mod folder or its .zip (the NPC voice files in it come along)', onclick: () => ddfAddPack() }, 'Add dialogue pack…');
    const refresh = h('button.btn.sm.ghost', { title: 'Read the DDF packs folder and your copies again', onclick: async () => { try { await call('grunts.ddfRefresh', {}); renderAll(); } catch { /* shown */ } } }, '↻');
    const origin = (x) => (x.origin === 'copy' ? h('span.badge.b-player', { title: 'Your own copy: its lines can be changed, added and removed' }, 'your copy')
      : x.origin === 'library' ? h('span.badge.b-fixed', { title: 'Added to DBVO Studio (kept in its library): ' + x.path }, 'added')
        : h('span.badge.b-skip', { title: 'Found in the DDF packs folder: ' + x.path }, 'installed'));
    const rows = K.packs.filter((x) => !x.shadowed).map((x) => h('div.gr-custom-row',
      h('input', { type: 'checkbox', checked: x.picked, title: x.picked ? 'Voiced by this project: click to take it out (its lines stay in the project)' : 'Voice this pack in this project', onchange: (ev) => {
        const set = new Set(dd.packs);
        if (ev.target.checked) set.add(x.id); else set.delete(x.id);
        saveProject({ ddf: { packs: [...set] } });
      } }),
      h('div.grow', h('b', x.name), ' ', origin(x), x.template ? null : h('span.badge.b-toolong', { style: { marginLeft: '6px' }, title: 'No NPC voice file with [VOICE_TYPE] paths was found for this pack, so NPC voices need your own copy of it' }, 'no NPC voice file'),
        h('div.mono.faint.ellipsis', { title: x.path }, `${x.id} · ${x.lines} lines, ${x.pairs} pairs${x.copiedFrom ? ' · copy of ' + x.copiedFrom : ''}${x.usedBy.length ? ' · also in ' + x.usedBy.join(', ') : ''}`)),
      x.origin !== 'copy' ? h('button.btn.sm', { title: "Make your own editable copy of this pack (the original isn't changed)", onclick: () => ddfMakeCopy(x) }, 'Make my own copy…') : null,
      x.origin === 'copy' ? h('button.btn.sm.ghost.danger', { title: x.usedBy.length || x.picked ? 'Take it out of every project that voices it first' : 'Delete this copy (a backup of the copy is made first)', disabled: x.usedBy.length > 0 || x.picked, onclick: () => ddfDeleteCopy(x) }, 'Delete copy') : null,
      x.origin === 'library' ? h('button.btn.sm.ghost', { title: "Take this pack out of DBVO Studio's library (the installed mod isn't touched)", onclick: () => ddfRemovePack(x) }, 'Remove') : null));
    const missing = (K.missing || []).map((mid) => h('div.gr-custom-row', h('div.grow', h('b', mid), ' ', h('span.badge.b-broken', 'not found'), h('div.faint', 'Picked, but not in the DDF packs folder, not added and not one of your copies. Its lines stay in the project.')),
      h('button.btn.sm', { title: 'Take it out of this project', onclick: () => saveProject({ ddf: { packs: dd.packs.filter((x) => x !== mid) } }) }, 'Take out')));
    out.push(sec('Dialogue packs', 'ddf-packs', h('div.row', { style: { gap: '6px' } }, refresh, add),
      h('div.faint', { style: { padding: '6px 0' } }, "Tick the packs this project voices. Original packs are read only; to change, add or remove lines, make your own copy: it gets its own pack ID and name, the project voices the copy, and your export writes it as its own dialogue pack. The original must be switched off in MO2 while you use the copy: DDF refuses two packs with the same line IDs (Check tells you when it is still on). NPCs keep the original's NPC voices for lines you didn't change; lines you change or add have no NPC voice until an NPC project of the copy voices them. Player voice packs made for the original (Bella, Vampira, the vanilla player voices) don't play the copy."),
      K.profile ? h('div.faint', `DDF packs folder: MO2 profile ${K.profile} (only its switched-on mods are read).`) : null,
      K.packs.length || missing.length ? h('div.gr-custom-list', rows, missing) : h('div.dim', { style: { padding: '8px 0' } }, 'No dialogue packs yet. Set the DDF packs folder (Installed mod folders) or add a pack.'),
      K.problems.length ? h('details', h('summary', { style: { color: 'var(--warn)' } }, `${K.problemCount || K.problems.length} file(s) can't be read and are left out`), h('div.mono.faint', { style: { whiteSpace: 'pre-wrap' } }, K.problems.join('\n'))) : null));
    return out;
  }

  function npcEditor(dd) {
    const list = dd.npcs.map((n) => ({ ...n }));
    const save = () => saveProject({ ddf: { npcs: list } });
    const rowsBox = h('div.col', { style: { gap: '6px' } });
    const paint = () => {
      clear(rowsBox);
      if (!list.length) rowsBox.append(h('span.faint', '(none yet)'));
      list.forEach((n, i) => {
        const f = (k, ph, w, tip) => { const x = h('input', { type: 'text', value: n[k] || '', placeholder: ph, title: tip, style: { width: w } }); x.addEventListener('change', () => { n[k] = x.value.trim(); save(); }); return x; };
        rowsBox.append(h('div.row', { style: { gap: '6px' } },
          f('ref', 'Skyrim.esm|013BAB', '170px', 'The NPC as Plugin|FormID (a load-order byte you type is dropped)'),
          f('name', 'Name (for you)', '140px', 'Only shown in the SkyPatcher file as a note'),
          f('voiceType', 'New voice type, e.g. DDF_Ysolda', '200px', 'The editor ID of the new voice type this NPC gets (letters, digits and _)'),
          h('button.icon-btn', { title: 'Take this NPC out', onclick: () => { list.splice(i, 1); save(); } }, '×')));
      });
    };
    paint();
    return h('div.col', { style: { gap: '6px' } }, rowsBox,
      h('div.faint', `The new voice types are ${P().gender === 'male' ? 'male' : 'female'} (Setup & export → Project → Voice).`),
      h('div', h('button.btn.sm', { title: 'Add an NPC', onclick: () => { list.push({ ref: '', name: '', voiceType: `DDF_${P().ddf.root || 'Voice'}_${list.length + 1}`.replace(/[^A-Za-z0-9_]/g, '') }); paint(); } }, '+ NPC')));
  }

  async function ddfAddPack() {
    const how = await modal('Add dialogue pack', [h('div', "Pick the pack's JSON file, its mod folder (the one with TMSDynamicDialogue), or the .zip you downloaded. Its dialogue packs and their NPC voice files are added to DBVO Studio's library; the mod itself isn't changed.")],
      [{ label: 'Cancel', value: false }, { label: 'A JSON or .zip file…', value: 'file' }, { label: 'A mod folder…', primary: true, value: 'folder' }], { help: 'ddf-packs' });
    if (!how) return;
    const f = how === 'file' ? await rpc('pick.file', { title: 'A DDF pack JSON or the downloaded .zip', filter: 'DDF pack|*.json;*.zip' }) : await rpc('pick.folder', { title: "The dialogue pack's mod folder" });
    if (!f) return;
    try {
      const r = await withBusy(call('grunts.ddfAdd', { path: f }), 'Adding', 'Reading the pack files…');
      const what = [`${r.dialogues} dialogue pack${r.dialogues === 1 ? '' : 's'}`, r.npcFiles ? `${r.npcFiles} NPC voice file${r.npcFiles === 1 ? '' : 's'}` : null].filter(Boolean).join(' and ');
      await modal('Dialogue packs added', [h('div', `${what} added${r.replaced ? ` (${r.replaced} replaced an earlier copy of the same pack in the library)` : ''}.`), r.names.length ? h('div.faint', r.names.join(', ')) : null,
        r.problems.length ? h('ul', r.problems.slice(0, 20).map((x) => h('li', x))) : null, h('div.faint', 'Tick a pack in Dialogue packs to voice it.')]);
      renderAll();
    } catch { /* shown */ }
  }
  async function ddfRemovePack(x) {
    if (!(await confirmBox('Remove the pack from DBVO Studio?', `Takes "${x.name}" out of DBVO Studio's library. The installed mod isn't touched. Undo (Ctrl+Z) puts it back, or add it again with Add dialogue pack.`, 'Remove', true))) return;
    try { await call('grunts.ddfRemove', { packId: x.id }); renderAll(); } catch { /* shown */ }
  }
  async function ddfMakeCopy(x) {
    const r = await prompt(`Your own copy of ${x.name}`, [
      { name: 'name', label: 'Short name (letters and digits, added to the pack ID)', value: (P().name || 'mine').replace(/[^A-Za-z0-9]/g, '') || 'mine', help: `The copy's pack ID: ${x.id}.<short name>. The original must be switched off in MO2 while you use the copy (DDF refuses two packs with the same line IDs), and player voice packs made for the original don't play the copy.` },
      { name: 'title', label: 'Name DDF shows', value: `${x.name} (${P().name})` },
    ]);
    if (!r) return;
    try {
      const res = await call('grunts.ddfCopy', { packId: x.id, name: r.name.trim(), title: r.title.trim() });
      // The open topic follows to the copy.
      const pre = 'ddf:' + x.id + ':';
      if (selId && selId.startsWith(pre)) { selId = 'ddf:' + res.copyId + ':' + selId.slice(pre.length); store.set('gr-sel:' + id, selId); }
      toast(`Your copy is made (${res.copyId}). The project voices it now${res.moved ? `; ${res.moved} line(s) moved to it` : ''}. The original must be switched off in MO2 while you use the copy. Undo (Ctrl+Z) takes the copy back.`);
      renderAll();
    } catch { /* shown */ }
  }
  async function ddfDeleteCopy(x) {
    if (!(await confirmBox('Delete your copy?', `Deletes "${x.name}" (${x.id}) with every change you made to its lines. A backup of the copy is made first (Global Settings → backups); Undo can't bring it back. Exports that wrote it keep their files until you export again.`, 'Delete', true))) return;
    try { await call('grunts.ddfDeleteCopy', { packId: x.id }); renderAll(); } catch { /* shown */ }
  }
  async function ddfEdit(e, o) {
    try { await call('grunts.ddfEdit', { packId: e.packId, ...o }); renderAll(); } catch { renderAll(); }
  }

  // DDF topic panel: original or copy, lines removed from the copy, audio of lines that aren't in the pack any more.
  function ddfTopicTools(e) {
    const parts = [];
    const hasPairs = e.slots.some((s) => s.part !== 'line');
    const hasLines = e.slots.some((s) => s.part === 'line');
    if (!e.editable) {
      const pk = ((d.kind && d.kind.packs) || []).find((x) => x.id === e.packId);
      parts.push(h('div.banner.info', { style: { margin: 0 } }, h('span', "The original pack: its lines can't be changed here. Make your own copy to change, add or remove lines."), h('div.spacer'),
        pk ? h('button.btn.sm', { title: 'Make your own editable copy of this pack', onclick: () => ddfMakeCopy(pk) }, 'Make my own copy…') : null));
    } else {
      parts.push(h('div.row', { style: { gap: '6px' } },
        hasLines || !hasPairs ? h('button.btn.sm', { title: 'Add a line at the end of this topic of your copy', onclick: () => ddfAddLine(e) }, '+ Add line at the end') : null,
        hasPairs || !hasLines ? h('button.btn.sm', { title: 'Add a question and its answer at the end of this topic of your copy', onclick: () => ddfAddPair(e) }, '+ Add pair at the end') : null,
        h('span.faint', 'Changes to your copy can be undone with Ctrl+Z.')));
      if (e.removed && e.removed.length) parts.push(h('details', h('summary.faint', `${e.removed.length} line(s) of the original aren't in your copy`),
        h('div.col', { style: { gap: '4px' } }, e.removed.map((r) => h('div.row', { style: { gap: '6px' } }, h('span.grow.dim', { title: r.text, style: { whiteSpace: 'normal' } }, `“${r.text}”`),
          h('button.btn.sm', { title: 'Put this line back into your copy, at its old place', onclick: () => ddfEdit(e, { action: 'restore', entryId: r.entryId }) }, 'Restore'))))));
    }
    if (e.loose) {
      let busy = false;
      const btn = h('button.btn.sm', { title: 'Remove that audio from the project (your own files stay on disk)', onclick: async () => {
        if (busy) return;
        if (!(await confirmBox('Remove that audio?', `Removes ${e.loose} line(s) of audio whose dialogue line is gone. Your imported files stay on disk; the project's own recordings and generated takes are deleted.`, 'Remove', true))) return;
        busy = true; btn.disabled = true;
        for (const l of e.lines.filter((x) => !e.slots.some((s) => s.id === x.slot))) { try { await call('grunts.line', { eventId: e.id, lineId: l.id, remove: true }); } catch { break; } }
        renderAll();
      } }, 'Remove that audio');
      parts.push(h('div.banner.warn', { style: { margin: 0 } }, h('span', `${e.loose} line(s) of audio belong to dialogue lines that aren't in the pack any more. They aren't exported. ${e.restorable ? "Restore a line of the original to use its audio again (lines you added yourself and then removed can't be restored), or remove the audio." : "The original pack isn't found, so they can't be restored: remove the audio, or add the original pack again."}`), h('div.spacer'), btn));
    }
    return parts.length ? h('div.col', { style: { gap: '6px' } }, parts) : null;
  }
  const partnerHint = "Use {partnerName} for the partner's name: DDF puts the name into the subtitle, and the voice leaves it out (a recording can't say every name), as the official packs do.";
  async function ddfAddLine(e) {
    const K = d.kind || { speakers: ['target', 'actor'], mouths: ['free', 'occupied', 'any'] };
    const sp = h('select', K.speakers.map((x) => h('option', { value: x, selected: x === 'target' }, x)));
    const mo = h('select', K.mouths.map((x) => h('option', { value: x }, x)));
    const tx = h('input', { type: 'text', placeholder: 'What the line says (also the subtitle)', style: { width: '100%' } });
    const ok = await modal(`New line · ${e.label}`, [
      h('div.row', { style: { gap: '10px' } }, h('span.faint', 'Speaker'), sp, h('span.faint', 'Mouth'), mo),
      tx, h('div.faint', `The line gets a new ID and goes at the end of the topic, with the topic's conditions. ${partnerHint} Curly quotes and long dashes become plain ones (the game's fonts show boxes for them).`)],
    [{ label: 'Cancel', value: false }, { label: 'Add', primary: true, value: true }], { help: 'ddf-packs' });
    if (!ok) return;
    if (!tx.value.trim()) { toast("Write the line's text first.", true); return; }
    ddfEdit(e, { action: 'add', topic: e.topic, speaker: sp.value, mouth: mo.value, text: tx.value.trim() });
  }
  async function ddfAddPair(e) {
    const K = d.kind || { speakers: ['target', 'actor'], mouths: ['free', 'occupied', 'any'] };
    const spk = (v) => h('select', K.speakers.map((x) => h('option', { value: x, selected: x === v }, x)));
    const qs = spk('actor'), as = spk('target');
    const mo = h('select', K.mouths.map((x) => h('option', { value: x }, x)));
    const q = h('input', { type: 'text', placeholder: 'The question', style: { width: '100%' } });
    const a = h('input', { type: 'text', placeholder: 'The answer', style: { width: '100%' } });
    const ok = await modal(`New pair · ${e.label}`, [
      h('div.row', { style: { gap: '10px' } }, h('span.faint', 'Question by'), qs, h('span.faint', 'Answer by'), as, h('span.faint', 'Mouth'), mo), q, a,
      h('div.faint', `The pair gets a new ID and goes at the end of the topic. Its question and its answer are one file each. ${partnerHint}`)],
    [{ label: 'Cancel', value: false }, { label: 'Add', primary: true, value: true }], { help: 'ddf-packs' });
    if (!ok) return;
    if (!q.value.trim() || !a.value.trim()) { toast('Write the question and the answer first.', true); return; }
    ddfEdit(e, { action: 'addPair', topic: e.topic, questionSpeaker: qs.value, answerSpeaker: as.value, mouth: mo.value, question: q.value.trim(), answer: a.value.trim() });
  }
  // A text box that grows with its text (the line's whole text is always visible).
  // compact: one line until it has the focus, then the whole text.
  function growBox(value, attrs, { compact = false } = {}) {
    const t = h('textarea.gr-ddf-text' + (compact ? '.compact' : ''), { rows: 1, ...attrs }, value);
    const fit = () => { t.style.height = 'auto'; t.style.height = t.scrollHeight + 2 + 'px'; };
    t.addEventListener('input', fit);
    if (compact) {
      t.addEventListener('focus', fit);
      t.addEventListener('blur', () => { t.style.height = ''; });
    } else requestAnimationFrame(fit);
    return t;
  }
  // The spoken text of a line (DDF, OStim dialogue): one line until clicked; Tab goes on to the next line's.
  function saysRow(e, s) {
    // What the voice is given: the subtitle without {partnerName} unless changed here, in the text-to-speech window or by Bulk ▾.
    const said = growBox(s.spoken || '', { 'data-key': 'ddfsp:' + s.id, placeholder: isOstim() ? 'What the voice says (empty: the written line)' : 'Nothing to say (the line is only {partnerName})', title: `Spoken text: what text-to-speech gets for this line, with [tags]. Empty: the subtitle${isOstim() ? '' : ' without {partnerName}'}.${s.spoken ? '\n' + s.spoken : ''}` }, { compact: true });
    said.classList.add('gr-ddf-said');
    said.addEventListener('keydown', (ev) => {
      if (ev.key === 'Enter' && !ev.shiftKey) { ev.preventDefault(); said.blur(); return; }
      // Tab goes from one line's spoken text to the next one's (Shift+Tab back).
      if (ev.key === 'Tab') {
        const all = [...insp.querySelectorAll('textarea.gr-ddf-said')];
        const next = all[all.indexOf(said) + (ev.shiftKey ? -1 : 1)];
        if (next) { ev.preventDefault(); next.focus(); }
      }
    });
    said.addEventListener('change', async () => {
      const v = said.value.replace(/\s+/g, ' ').trim();
      if (v === (s.spoken || '')) return;
      try { await call('grunts.spoken', { eventId: e.id, slotId: s.id, text: v }); } catch { /* shown */ }
      renderAll();
    });
    const saidRow = h('div.row.gr-ddf-saidrow', { style: { gap: '6px', flexWrap: 'nowrap', alignItems: 'flex-start' } },
      h('span.gr-said-lbl', { title: 'Spoken text (what the voice gets)' }, 'Says'), said,
      s.spokenStale ? h('span.badge.b-toolong', { title: `This spoken text was written for an older subtitle: “${s.spokenBase || ''}”. The subtitle is now “${s.text}”. Change the spoken text (it then counts as up to date), or ↺ to say the subtitle.` }, 'older words') : null,
      s.spokenOwn ? h('button.icon-btn', { 'data-key': 'ddfspr:' + s.id, title: isOstim() ? 'Back to the written line. Ctrl+Z undoes it.' : 'Back to the subtitle (without {partnerName}). Ctrl+Z undoes it.', onclick: async () => { try { await call('grunts.spoken', { eventId: e.id, slotId: s.id, text: '' }); } catch { /* shown */ } renderAll(); } }, '↺') : null);
    return saidRow;
  }
  // DDF topic lines: the pack's text (editable in your copy), then the line's audio or the ways to add it.
  function renderDdfSlots(e) {
    const filled = e.slots.filter((s) => e.lines.some((l) => l.slot === s.id)).length;
    const hasPairs = e.slots.some((s) => s.part !== 'line'), hasLines = e.slots.some((s) => s.part === 'line');
    const title = hasPairs && hasLines ? 'Lines and pairs' : hasPairs ? 'Pairs (question and answer)' : 'Lines';
    return h('div', h('div.field-label', `${title} (${filled}/${e.slots.length} with audio)`),
      h('div.gr-lines', e.slots.map((s) => {
        const l = e.lines.find((x) => x.slot === s.id);
        const head = h('div.row', { style: { gap: '6px', flexWrap: 'nowrap', alignItems: 'flex-start' } },
          h('span.gr-slot', { title: `Speaker: ${s.speaker || 'any'} · mouth: ${s.mouth || 'any'} · ${s.entryId}` }, s.label));
        const added = e.editable && s.orig == null; // a line you added (or one the original doesn't have): it can't be restored once removed
        if (e.editable) {
          const t = growBox(s.text, { title: s.text, 'data-key': 'ddf:' + s.id });
          t.addEventListener('keydown', (ev) => { if (ev.key === 'Enter' && !ev.shiftKey) { ev.preventDefault(); t.blur(); } });
          t.addEventListener('change', () => { const v = t.value.replace(/\s+/g, ' ').trim(); if (v && v !== s.text) ddfEdit(e, { action: 'text', entryId: s.entryId, part: s.part, text: v }); else t.value = s.text; });
          head.append(t,
            s.orig != null && s.orig !== s.text ? h('button.icon-btn', { 'data-key': 'ddfor:' + s.id, title: `Put back the original text: “${s.orig}”`, onclick: () => ddfEdit(e, { action: 'text', entryId: s.entryId, part: s.part, text: s.orig }) }, '↺') : null,
            s.part !== 'answer' ? h('button.btn.sm.ghost', { 'data-key': 'ddfrm:' + s.id, title: s.part === 'line' ? 'Remove this line from your copy' : 'Remove this pair (its question and its answer) from your copy', onclick: async () => {
              const what = s.part === 'line' ? 'the line' : 'the pair (its question and its answer)';
              const how = added || !e.restorable
                ? `Removes ${what} from your copy of the pack. ${added ? "You added it yourself, so it can't be restored from the original" : "The original pack isn't found, so it can't be restored from it"}; Undo (Ctrl+Z) takes the removal back. Its audio stays in the project until you remove it.`
                : `Removes ${what} from your copy of the pack. Audio you have for it stays in the project and comes back when you restore it (the topic panel lists the removed lines) or undo (Ctrl+Z).`;
              if (await confirmBox('Remove from your copy?', how, 'Remove', true)) ddfEdit(e, { action: 'remove', entryId: s.entryId });
            } }, s.part === 'line' ? 'Remove line' : 'Remove pair') : null);
        } else head.append(h('span.grow.dim', { title: s.text, style: { whiteSpace: 'normal' } }, `“${s.text}”`));
        const saidRow = saysRow(e, s);
        const body = l ? lineRow(e, l, 0, s) : (() => {
          const row = h('div.gr-line.empty-slot', h('div.row', { style: { gap: '6px', flexWrap: 'nowrap' } }, h('span.grow.faint', 'No audio'),
            h('button.btn.sm', { 'data-key': 'ddfadd:' + s.id, title: 'Choose a file for this line', onclick: () => pickFiles(e, s.id) }, 'Add…'),
            h('button.icon-btn', { 'data-key': 'ddfrec:' + s.id, title: app.job ? 'Wait for the running task (the bar at the top)' : 'Record this line', disabled: !!app.job, onclick: () => record(e, s.id) }, '🎙'),
            P().voicePackId ? h('button.icon-btn', { 'data-key': 'ddftts:' + s.id, title: 'Text-to-speech for this line', onclick: () => tts(e, s.id) }, 'T') : null));
          dropTarget(row, (paths) => addFiles(e, paths.slice(0, 1), s.id));
          return row;
        })();
        return h('div.gr-ddf-slot', head, saidRow, body);
      })));
  }

  // ---------------------------------------------------------------- bulk tools (DDF and PPA)
  // Which topics (groups) a bulk tool works on. Lines hidden for the other sex are never in it (the count says how many).
  function scopePicker(onChange, prefer = '', withRetry = true) {
    const ppa = P().target !== 'ddf'; // PPA and OStim have groups, DDF topics
    const [one, many] = ppa ? ['group', 'groups'] : ['topic', 'topics'];
    // Counted as the line under the picker counts them: topics with a line the voice says (every PPA group).
    const inView = (eid) => { const e = byId.get(eid); return !!e && (!!e.prompts || e.slots.length > 0); };
    const n = (ids) => ids.filter(inView).length;
    // "On screen" = the blocks you see: the search and filters, without folded categories (as Shift+click picks them).
    const shown = shownOrder();
    const narrowed = shown.length !== d.events.length;
    const sel = [...multi].filter((x) => byId.has(x));
    const cur = selId ? byId.get(selId) : null;
    const packs = ppa ? [] : [...new Map(d.events.filter((e) => e.packId).map((e) => [e.packId, e.category])).entries()];
    const failedKept = mem.failed || 0;
    const opts = [
      ['project', `Whole project (${plural(n(d.events.map((e) => e.id)), one, many)})`],
      packs.length ? ['pack', 'One dialogue pack'] : null,
      cur ? ['topic', `This ${one}: ${cur.label}`] : null,
      narrowed && shown.length ? ['shown', `The ${many} on screen: search, filters, open categories (${n(shown)})`] : null,
      sel.length ? ['selected', `Selected ${many} (${n(sel)})`] : null,
      failedKept && withRetry ? ['retry', `The ${plural(failedKept, 'take')} that failed last time`] : null,
    ].filter(Boolean);
    let kind = prefer && opts.some((o) => o[0] === prefer) ? prefer : sel.length ? 'selected' : cur ? 'topic' : narrowed && shown.length ? 'shown' : 'project';
    let pack = cur && cur.packId ? cur.packId : packs.length ? packs[0][0] : '';
    const kindSel = h('select', { title: `Which ${many} this works on` }, opts.map(([v, l]) => h('option', { value: v, selected: v === kind }, l)));
    const packSel = h('select', { title: 'The dialogue pack' }, packs.map(([v, l]) => h('option', { value: v, selected: v === pack }, l)));
    const sync = () => { packSel.style.display = kind === 'pack' ? '' : 'none'; };
    kindSel.addEventListener('change', () => { kind = kindSel.value; sync(); onChange(); });
    packSel.addEventListener('change', () => { pack = packSel.value; onChange(); });
    sync();
    const get = () => (kind === 'project' ? { kind: 'project' } : kind === 'pack' ? { kind: 'pack', packId: pack } : kind === 'retry' ? { kind: 'retry' }
      : { kind: 'events', eventIds: kind === 'topic' ? [cur.id] : kind === 'shown' ? shown : sel });
    const describe = () => ({
      project: 'the whole project',
      pack: `the dialogue pack ${(packs.find((x) => x[0] === pack) || [pack, pack])[1]}`,
      topic: cur ? `the ${one} ${cur.label}` : '',
      shown: `the ${plural(n(shown), one, many)} on screen`,
      selected: `the ${plural(n(sel), 'selected ' + one, 'selected ' + many)}`,
      retry: `the ${plural(failedKept, 'take')} that failed last time`,
    }[kind]);
    return { el: h('div.row.wrap', { style: { gap: '8px' } }, h('span.field-label', { style: { margin: 0 } }, 'Scope'), kindSel, packSel), get, describe };
  }
  function plural(n, one, many = one + 's') { return `${Number(n).toLocaleString()} ${n === 1 ? one : many}`; }
  function scopeText(c) {
    if (c.target === 'ppa') return `${plural(c.topics, 'group')} with ${plural(c.lines, 'prompt')}.`;
    if (c.target === 'ostim') return `${plural(c.lines, 'prompt or written line', 'prompts and written lines')} in ${plural(c.topics, 'group')}${c.withAudio ? ` (${c.withAudio.toLocaleString()} with audio)` : ''}.`;
    return `${plural(c.lines, 'line')} in ${plural(c.topics, 'topic')}${c.withAudio ? ` (${c.withAudio.toLocaleString()} with audio)` : ''}.`
      + (c.hidden ? ` ${plural(c.hidden, 'line')} for the other sex ${c.hidden === 1 ? 'is' : 'are'} hidden and left out.` : '');
  }

  // Bulk tagging: one operation on the spoken text of every line in scope (PPA: the groups' prompts). The preview counts
  // what would change; Apply is one undo step.
  async function bulkTagDialog(prefer = '') {
    const ppa = P().target === 'ppa', os = isOstim();
    const unit = ppa ? 'prompt' : os ? 'prompt or line' : 'line';
    const unitMany = ppa ? 'prompts' : os ? 'prompts and lines' : 'lines';
    let kind = 'add-start', merge = true;
    const countEl = h('div.dim', 'Counting…');
    const tagIn = h('input', { type: 'text', placeholder: 'e.g. breathy or [breathy]', style: { width: '260px' }, title: 'The tag: with or without [ ]' });
    const findIn = h('input', { type: 'text', placeholder: 'Find (exact text, case matters)', style: { width: '240px' } });
    const replIn = h('input', { type: 'text', placeholder: 'Replace with (empty: remove it)', style: { width: '240px' } });
    const chips = h('div.row.wrap.gr-tagbar');
    const preview = h('div.gr-bulk-preview');
    const applyBtn = h('button.btn.primary', { disabled: true }, 'Change');
    const needsTag = () => kind === 'add-start' || kind === 'add-end' || kind === 'remove';
    const op = () => ({ kind, tag: tagIn.value, merge, find: findIn.value, replace: replIn.value });
    let seq = 0, chipsDone = false;
    const refresh = debounce(async () => {
      const my = ++seq;
      const scope = sc.get();
      try {
        const c = await rpc('grunts.bulkScope', { id, scope });
        if (my !== seq) return;
        countEl.textContent = scopeText(c);
        if (!chipsDone) {
          chipsDone = true;
          const tags = [...new Set([...(c.projectTags || []), ...(c.voiceTags || [])].map((t) => t.toLowerCase()))].map((l) => [...(c.projectTags || []), ...(c.voiceTags || [])].find((t) => t.toLowerCase() === l));
          clear(chips).append(h('span.field-label', { style: { margin: 0 } }, 'Tags'), tags.length ? tags.map((t) => {
            const chip = h('span.chip.tag-chip', { title: (c.projectTags || []).some((x) => x.toLowerCase() === t.toLowerCase()) ? 'Used in this project · click to use it' : "A tag this voice pack's engine performs · click to use it" }, t);
            chip.addEventListener('click', () => { tagIn.value = t; refresh(); });
            return chip;
          }) : h('span.faint', 'No tags in this project or the voice pack yet.'));
        }
        if ((needsTag() && !tagIn.value.replace(/[[\]\s]/g, '')) || (kind === 'replace' && !findIn.value)) {
          clear(preview).append(h('span.faint', kind === 'replace' ? 'Write the text to find.' : 'Write a tag or click one above.'));
          applyBtn.disabled = true; applyBtn.textContent = 'Change';
          return;
        }
        const r = await rpc('grunts.bulkTag', { id, scope, op: op(), apply: false });
        if (my !== seq) return;
        clear(preview).append(
          h('div', r.changed ? `Changes ${plural(r.changed, unit, unitMany)} of ${r.lines.toLocaleString()}.` : `Nothing to change in these ${plural(r.lines, unit, unitMany)}.`),
          r.samples.length ? h('div.col', { style: { gap: '2px', marginTop: '4px' } }, r.samples.map((x) => h('div.mono.gr-bulk-sample', h('span.dim', x.before), ' → ', h('span', x.after || '(empty)')))) : null);
        applyBtn.disabled = !r.changed;
        applyBtn.textContent = r.changed ? `Change ${plural(r.changed, unit, unitMany)}` : 'Nothing to change';
      } catch (err) {
        if (my !== seq) return;
        clear(preview).append(h('span', { style: { color: 'var(--bad)' } }, (err && err.message) || String(err)));
        applyBtn.disabled = true;
      }
    }, 250);
    const sc = scopePicker(refresh, prefer, false);
    const ops = [['add-start', 'Add at the start', 'A [tag] before the words'], ['add-end', 'Add at the end', 'A [tag] after the words'], ['remove', 'Remove a tag', 'Takes the tag out everywhere, also out of merged tags ([A, b] → [A])'], ['replace', 'Find & replace', 'Plain text, case matters']];
    if (!ppa) ops.push(['reset', 'Back to the subtitle', os ? "The written lines' own spoken text goes: they say their subtitle again (prompts have no subtitle and stay)" : "The line's own spoken text goes: it says the subtitle again (without {partnerName})"]);
    const mergeRow = h('div.row.wrap', { style: { gap: '8px' } }, h('span.faint', 'With a leading tag'),
      segmented([['merge', 'Merge into it: [British Baleful, breathy]', 'One tag, not two: two leading tags weaken each other'], ['own', 'A tag of its own: [breathy] [British Baleful]']], 'merge', (v) => { merge = v === 'merge'; refresh(); }));
    const tagRow = h('div.row.wrap', { style: { gap: '8px' } }, h('span.faint', 'Tag'), tagIn);
    const findRow = h('div.row.wrap', { style: { gap: '8px' } }, findIn, replIn);
    const paint = () => {
      tagRow.style.display = needsTag() ? '' : 'none';
      mergeRow.style.display = kind === 'add-start' ? '' : 'none';
      chips.style.display = needsTag() ? '' : 'none';
      findRow.style.display = kind === 'replace' ? '' : 'none';
    };
    [tagIn, findIn, replIn].forEach((x) => x.addEventListener('input', refresh));
    applyBtn.addEventListener('click', async () => {
      applyBtn.disabled = true;
      try {
        const r = await call('grunts.bulkTag', { scope: sc.get(), op: op(), apply: true });
        toast(`${plural(r.changed, unit, unitMany)} changed. Ctrl+Z (or ↶ at the top) takes all of it back in one step.`);
        closeDialogOf(applyBtn);
        renderAll();
      } catch { applyBtn.disabled = false; }
    });
    paint();
    refresh();
    await modal(ppa ? 'Tag the prompts' : os ? 'Tag the prompts and spoken text' : 'Tag the spoken text', [
      sc.el, countEl,
      h('div.faint', ppa ? "Changes the groups' prompts (what bulk generation sends). Audio you have stays as it is." : os ? "Changes the sound groups' prompts and the written lines' spoken text (what bulk generation sends). Subtitles and audio you have stay as they are." : "Changes what the voice is given for each line (the spoken text). The subtitle stays as it is, and so does audio you have: redo a line to hear the change."),
      segmented(ops, kind, (v) => { kind = v; paint(); refresh(); }),
      tagRow, mergeRow, chips, findRow,
      h('div.field-label', 'Preview'), preview,
      h('div.row', h('span.faint', 'Undo (Ctrl+Z) takes the whole change back in one step.'), h('div.spacer'), applyBtn),
    ], [{ label: 'Close', value: null }], { wide: true, help: 'bulk-tools' });
  }

  // Bulk generation: one take per line without audio (redo: every line), or each PPA group's takes from its prompts.
  // The dialog shows what it would make and cost; Generate asks once more, then runs as a Studio job.
  async function bulkGenerateDialog(prefer = '') {
    if (app.job) { toast('Another task is running (the bar at the top). Wait for it to finish, or press Cancel there.', true); return; }
    if (!P().voicePackId) { toast('Pick a DBVO voice pack in Setup & export first.', true); return; }
    const ppa = P().target === 'ppa', os = isOstim();
    let redo = false, stability = null, speed = null, keepSeed = false, ctx = null, info = null, built = false, seq = 0;
    const voiceEl = h('div.dim');
    const settingsEl = h('div.row.wrap', { style: { gap: '14px' } });
    const ctxEl = h('div.row.wrap', { style: { gap: '8px' } });
    const summary = h('div.col.gr-bulk-summary', { style: { gap: '4px' } }, h('span.faint', 'Counting…'));
    const firstEl = h('div.col', { style: { gap: '2px' } });
    const goBtn = h('button.btn.primary', { disabled: true }, 'Generate…');
    const params = () => ({ id, scope: sc.get(), redo, stability, speed, keepSeed, tagsAsContext: ctx, sendTags: !info || info.engine !== 'voxcpm' });
    // Any change makes the count stale: Generate waits until the new count has come back.
    const changed = () => { goBtn.disabled = true; goBtn.textContent = 'Counting…'; refresh(); };
    function buildSettings() {
      built = true;
      clear(settingsEl);
      if (info.engine === 'elevenlabs') {
        stability = info.discrete ? [0, 0.5, 1].reduce((a, b) => (Math.abs(b - info.stability) < Math.abs(a - info.stability) ? b : a)) : info.stability;
        const stab = info.discrete
          ? segmented([[0, 'Creative'], [0.5, 'Natural'], [1, 'Robust']], stability, (v) => { stability = Number(v); changed(); })
          : (() => { const r = h('input', { type: 'range', min: 0, max: 1, step: 0.05, value: stability }); const l = h('span.mono', stability.toFixed(2)); r.addEventListener('input', () => { stability = Number(r.value); l.textContent = stability.toFixed(2); changed(); }); return h('span.row', r, l); })();
        settingsEl.append(h('div.tgroup', h('label', 'Stability'), stab));
      }
      if (info.engine !== 'voxcpm') {
        speed = Math.min(info.speedMax, Math.max(info.speedMin, info.speed));
        const sp = h('input', { type: 'number', min: info.speedMin, max: info.speedMax, step: 0.05, value: speed, style: { width: '70px' }, title: `${info.speedMin} to ${info.speedMax} for ${info.engineName}` });
        sp.addEventListener('change', () => {
          // A typo would fail every take: kept inside what the engine takes.
          const v = Number(sp.value);
          const ok = Number.isFinite(v) && v > 0 ? Math.min(info.speedMax, Math.max(info.speedMin, v)) : speed;
          if (ok !== v) toast(`Speed: ${info.speedMin} to ${info.speedMax} for ${info.engineName}; set to ${ok}.`, true);
          speed = ok; sp.value = ok; changed();
        });
        settingsEl.append(h('div.tgroup', h('label', 'Speed'), sp));
      }
      if (info.engine === 'elevenlabs') {
        settingsEl.append(h('div.tgroup', h('label', 'Seed'), ppa || info.seed == null
          ? h('span.faint', ppa ? 'A new seed for every take (different takes of the same prompt)' : 'A new seed for every take (the voice pack has no fixed seed)')
          : h('span.row', segmented([['new', 'New for every take'], ['fixed', `Fixed: ${info.seed}`, "The voice pack's seed: the same text gives the same take"]], 'new', (v) => { keepSeed = v === 'fixed'; changed(); }),
            os ? h('span.faint', ' (written lines only: sound groups always get a new seed)') : null)));
      }
      if (!ppa && sc.get().kind !== 'retry') settingsEl.append(switchEl(false, (v) => { redo = v; changed(); }, os ? 'Also redo written lines that already have audio' : 'Also redo lines that already have audio', { title: "Off: lines that have audio keep it. On: they get a new take, which replaces their audio (the project's own old file is deleted)." }));
      ctx = info.ctxAvailable ? info.ctxDefault : false;
      paintCtx();
    }
    function paintCtx() {
      const why = info.ctxAvailable ? 'On: the [tags] at the start of a line go to ElevenLabs as context (previous_text): not billed, a little weaker. Off: they are part of the text and billed. The default comes from Global Settings → General & tools → Leading tags as context.'
        : info.engine === 'elevenlabs' ? `${info.model} takes no context: the tags stay in the text (and are billed).` : 'Only ElevenLabs takes context: the tags stay in the text.';
      clear(ctxEl).append(
        switchEl(!!ctx, (v) => { ctx = v; paintCtx(); changed(); }, 'Leading tags as context', { disabled: !info.ctxAvailable, title: why }),
        h('span.badge.' + (ctx ? 'b-valid' : 'b-skip'), { title: why }, ctx ? 'tags as context: on' : info.ctxAvailable ? 'tags as context: off (billed)' : 'tags as context: not available'),
        info.ctxAvailable && ctx !== info.ctxDefault ? h('span.faint', `Global Settings default: ${info.ctxDefault ? 'on' : 'off'}`) : null);
    }
    const refresh = debounce(async () => {
      const my = ++seq;
      goBtn.disabled = true;
      try {
        const r = await rpc('grunts.bulkPlan', params());
        if (my !== seq) return;
        info = r;
        if (!built) buildSettings();
        voiceEl.textContent = `Voice: ${[r.voicePack, r.engineName, r.voiceName, r.model].filter(Boolean).join(' · ')}`;
        const lines = [];
        if (r.retry) {
          lines.push(h('div', h('b', plural(r.items, 'take')), ppa ? ': exactly the takes that failed last time, from the same prompts, a new seed each. They are added to their groups.'
            : `: exactly the lines that failed last time${r.redone ? ` (${plural(r.redone, 'line')} with audio get${r.redone === 1 ? 's' : ''} a new take that replaces it, as in that run)` : ''}.`));
          if (r.failedKept > r.items) lines.push(h('div.faint', `${plural(r.failedKept - r.items, 'failed take')} ${r.failedKept - r.items === 1 ? "isn't" : "aren't"} needed any more (the line got audio, or it was removed).`));
        } else if (os) {
          lines.push(h('div', h('b', plural(r.items, 'take')), ` in ${plural(r.events, 'group')}: ${plural(r.poolItems, 'take')} for sound groups (cycling through each group's prompts, a new seed each, added after the takes you have) and ${plural(r.lineItems, 'take')} for written lines ${redo ? '' : 'without audio '}(saved straight to the line).`));
          if (r.keptWithAudio) lines.push(h('div', `${plural(r.keptWithAudio, 'written line')} that ${r.keptWithAudio === 1 ? 'has' : 'have'} audio ${r.keptWithAudio === 1 ? 'is' : 'are'} kept as ${r.keptWithAudio === 1 ? 'it is' : 'they are'} (redo is off).`));
          if (r.redone) lines.push(h('div', { style: { color: 'var(--warn)' } }, `Redo is on: ${plural(r.redone, 'written line')} with audio get${r.redone === 1 ? 's' : ''} a new take that replaces ${r.redone === 1 ? 'its' : 'their'} audio.`));
          if (r.emptyGroups) lines.push(h('div.faint', `${plural(r.emptyGroups, 'sound group')} without prompts or with 0 takes to make ${r.emptyGroups === 1 ? 'is' : 'are'} left out.`));
          if (r.audioStale) lines.push(h('div', { style: { color: 'var(--warn)' } }, `${plural(r.audioStale, 'written line')} ${r.audioStale === 1 ? 'was' : 'were'} changed after ${r.audioStale === 1 ? 'its' : 'their'} audio was made (“audio says older words”): turn on redo to give ${r.audioStale === 1 ? 'it' : 'them'} new takes.`));
        } else if (ppa) {
          lines.push(h('div', h('b', `${plural(r.items, 'take')} in ${plural(r.events, 'group')}`), ", cycling through each group's prompts, a new seed each. They are added after the group's lines (lines you have stay)."));
          if (r.empty) lines.push(h('div.faint', `${plural(r.empty, 'group')} without prompts or with 0 takes to make ${r.empty === 1 ? 'is' : 'are'} left out.`));
        } else {
          lines.push(h('div', h('b', plural(r.items, 'take')), `: one per line ${redo ? '' : 'without audio '}in ${plural(r.events, 'topic')}, saved straight to the line (subtitle and .lip text stay the pack's).`));
          if (r.keptWithAudio) lines.push(h('div', `${plural(r.keptWithAudio, 'line')} that ${r.keptWithAudio === 1 ? 'has' : 'have'} audio ${r.keptWithAudio === 1 ? 'is' : 'are'} kept as ${r.keptWithAudio === 1 ? 'it is' : 'they are'} (redo is off).`));
          if (r.redone) lines.push(h('div', { style: { color: 'var(--warn)' } }, `Redo is on: ${plural(r.redone, 'line')} with audio get${r.redone === 1 ? 's' : ''} a new take that replaces ${r.redone === 1 ? 'its' : 'their'} audio.`));
          if (r.hidden) lines.push(h('div.faint', `${plural(r.hidden, 'line')} for the other sex ${r.hidden === 1 ? 'is' : 'are'} hidden and left out.`));
          if (r.empty) lines.push(h('div.faint', `${plural(r.empty, 'line')} with nothing to say (only {partnerName}) ${r.empty === 1 ? 'is' : 'are'} left out.`));
        }
        if (r.skippedEvents) lines.push(h('div.faint', `${plural(r.skippedEvents, ppa ? 'skipped group' : 'skipped topic')} ${r.skippedEvents === 1 ? 'is' : 'are'} left out.`));
        if (r.stale) lines.push(h('div', { style: { color: 'var(--warn)' } }, `${plural(r.stale, 'line')} ${r.stale === 1 ? 'has a' : 'have'} spoken text written for an older subtitle (marked “older words” in the panel): check ${r.stale === 1 ? 'it' : 'them'} first, or ${r.stale === 1 ? 'it says' : 'they say'} the older words.`));
        if (r.tagOnly && r.engine === 'elevenlabs' && !r.silent) lines.push(h('div.faint', `${plural(r.tagOnly, 'take')} ${r.tagOnly === 1 ? 'is' : 'are'} only a tag (e.g. [soft moan]): ElevenLabs gets the tag as the text, so it is billed (leading tags as context doesn't apply to a tag on its own).`));
        lines.push(h('div', r.engine === 'elevenlabs'
          ? `Characters billed: ${r.chars.toLocaleString()}${r.ctx && r.charsNoCtx !== r.chars ? ` (${r.charsNoCtx.toLocaleString()} with the tags in the text)` : ''} · ${r.credits != null ? `about ${r.credits.toLocaleString()} credits (${r.model})` : `credits: unknown (${r.rateWhy})`}`
          : r.cloud ? `Characters sent: ${r.chars.toLocaleString()} (${r.engineName} bills by its own plan)` : `${r.engineName} runs on your computer: no credits.`));
        if (r.problem) lines.push(h('div.banner.warn', { style: { margin: 0 } }, r.problem));
        clear(summary).append(...lines);
        clear(firstEl).append(r.first.length ? h('div.field-label', 'First takes') : null, r.first.map((x) => h('div.mono.gr-bulk-sample', h('span.dim', x.label + ': '), x.spoken)));
        goBtn.disabled = !r.items || !!r.problem || !!app.job;
        goBtn.textContent = r.items ? `Generate ${plural(r.items, 'take')}…` : 'Nothing to generate';
      } catch (err) {
        if (my !== seq) return;
        clear(summary).append(h('span', { style: { color: 'var(--bad)' } }, (err && err.message) || String(err)));
      }
    }, 250);
    const sc = scopePicker(changed, prefer);
    goBtn.addEventListener('click', async () => {
      if (!info || !info.items) return;
      const r = info;
      const what = ppa ? `${plural(r.items, 'take')} for ${plural(r.events, 'group')}` : os ? `${plural(r.items, 'take')} in ${plural(r.events, 'group')} (${r.poolItems} for sound groups, ${r.lineItems} for written lines)` : `${plural(r.items, 'take')} for ${plural(r.items, 'line')} in ${plural(r.events, 'topic')}`;
      const cost = r.engine === 'elevenlabs' ? `Characters billed: ${r.chars.toLocaleString()} (leading tags as context ${r.ctx ? 'on' : 'off'})\nCredits: ${r.credits != null ? 'about ' + r.credits.toLocaleString() : `unknown (${r.rateWhy})`}`
        : r.cloud ? `Characters sent: ${r.chars.toLocaleString()} (${r.engineName})` : `${r.engineName} runs on your computer: no credits`;
      const keep = ppa ? "The takes are added to the groups; their lines stay." : os && !r.redone ? 'Sound group takes are added to the groups; written lines that already have audio keep it (redo is off).' : r.redone ? `Redo is on: ${plural(r.redone, 'line')} with audio lose${r.redone === 1 ? 's' : ''} ${r.redone === 1 ? 'its' : 'their'} current audio.` : 'Lines that already have audio keep it (redo is off).';
      if (!(await confirmBox('Generate takes?', `Scope: ${sc.describe()}\n${what}\nVoice: ${[r.voicePack, r.engineName, r.model].filter(Boolean).join(' · ')}\n${cost}\n${keep}\n\nEach take is saved as soon as it is made. Cancel (the bar at the top) stops the queue: requests already sent finish and their takes are kept.`, `Generate ${plural(r.items, 'take')}`))) return;
      // The generate and record buttons wait from now on (not only once the first progress report comes in).
      const before = app.job;
      app.job = app.job || { kind: 'grunts-bulk', id, done: 0, total: r.items };
      try {
        // The start is refused when what the confirm showed (takes, characters, context) isn't true any more.
        const s2 = await rpc('grunts.bulkGenerate', { ...params(), expect: r.items, expectChars: r.chars, expectCtx: r.ctx });
        closeDialogOf(goBtn);
        toast(`Generating ${plural(s2.total, 'take')}: see the bar at the top.`);
        renderAll();
      } catch (err) { app.job = before; fail(err); changed(); }
    });
    changed();
    await modal(ppa ? 'Generate takes' : os ? 'Generate takes and lines' : 'Generate lines', [
      sc.el, voiceEl, settingsEl, ctxEl, summary, firstEl,
      h('div.row', h('span.faint', 'Nothing is sent until you confirm.'), h('div.spacer'), goBtn),
    ], [{ label: 'Close', value: null }], { wide: true, help: 'bulk-tools' });
  }

  // PPA group: the prompts bulk generation sends and how many takes it makes.
  function renderPpaPrompts(e) {
    if (!e.prompts) return null;
    const texts = [...e.prompts.texts];
    let takes = e.prompts.takes;
    const save = (o) => call('grunts.ppaPrompts', { eventId: e.id, ...o }).then(() => renderAll()).catch(() => renderAll());
    const saveAll = () => save({ texts: texts.filter((x) => x.trim()), takes });
    const rows = texts.map((t, i) => {
      const box = growBox(t, { 'data-key': 'ppaprompt:' + i, placeholder: 'e.g. [soft moan] Mmm...' });
      box.addEventListener('keydown', (ev) => { if (ev.key === 'Enter' && !ev.shiftKey) { ev.preventDefault(); box.blur(); } });
      box.addEventListener('change', () => { const v = box.value.replace(/\s+/g, ' ').trim(); if (v === t) return; texts[i] = v; saveAll(); });
      return h('div.row', { style: { gap: '6px', flexWrap: 'nowrap' } }, box, h('button.icon-btn', { title: 'Remove this prompt', onclick: () => { texts.splice(i, 1); saveAll(); } }, '×'));
    });
    // A new prompt is saved after the ones saved before it (the list is read again each time); a failed save throws.
    const add = newEntryBox('ppaprompt:new:' + e.id, '+ New prompt, then Enter', async (text) => {
      const cur = byId.get(e.id) && byId.get(e.id).prompts ? byId.get(e.id).prompts : { texts: [], takes };
      await call('grunts.ppaPrompts', { eventId: e.id, texts: [...cur.texts, text], takes: cur.takes });
      renderAll();
    });
    const tk = h('input', { type: 'number', min: 0, max: 100, step: 1, value: takes, style: { width: '70px' }, title: 'How many takes bulk generation makes for this group (0 to 100)' });
    tk.addEventListener('change', () => { const v = Math.round(Number(tk.value)); if (!(v >= 0 && v <= 100)) { toast('Takes to make: 0 to 100.', true); tk.value = takes; return; } takes = v; saveAll(); });
    // Folded by default (the page remembers it), so the prompts don't push the group's lines down.
    const openKey = 'gr-ppa-prompts-open:' + id;
    const box = h('details.gr-ppa-prompts', { open: !!store.get(openKey, false) },
      h('summary', h('span.field-label', { style: { margin: 0, display: 'inline' } }, `Text-to-speech prompts (${texts.length})`), h('span.faint', ` · ${takes} take${takes === 1 ? '' : 's'} to make${texts.length ? '' : ' · none yet'}`)),
      h('div.col', { style: { gap: '4px', paddingTop: '4px' } },
        h('div.row', { style: { gap: '8px' } }, h('span.faint.grow', e.promptsOwn ? '' : e.origin === 'built-in' && texts.length ? 'Starting prompts' : ''),
          e.promptsOwn ? h('button.btn.sm.ghost', { title: "Back to this group's starting prompts and 5 takes (undo with Ctrl+Z)", onclick: () => save({ reset: true }) }, 'Back to the defaults') : null),
        texts.length ? null : h('div.faint', "No prompts yet: bulk generation leaves this group out until it has one. Write what the voice gets, with [tags]."),
        rows, add,
        h('div.row', { style: { gap: '8px' } }, h('span.faint', 'Takes to make'), tk, h('div.spacer'),
          h('button.btn.sm', { title: texts.length && takes ? `Make ${takes} take(s) for this group from these prompts (you see the count and the cost first)` : 'Write a prompt and set the takes first', disabled: !texts.length || !takes || !!app.job || !P().voicePackId, onclick: () => bulkGenerateDialog('topic') }, 'Generate takes…'))));
    box.addEventListener('toggle', () => store.set(openKey, box.open));
    return box;
  }


  // ---------------------------------------------------------------- OStim voice: setup, groups, written lines
  function renderOstimSetup(sec, srow, text) {
    const p = P();
    const w = p.ostim;
    const K = d.kind || { conditions: [], groups: [], voiceTypes: [] };
    const who = segmented([['mcm', OSTIM_WHO.mcm], ['player', OSTIM_WHO.player], ['npcs', OSTIM_WHO.npcs]], w.who, (v) => saveProject({ ostim: { who: v } }));
    return [sec('OStim voice', 'ostim-voices', null,
      h('div.banner.info', { style: { margin: '4px 0 8px' } }, "The export writes one ESL plugin (a new voice type, a sound descriptor per sound group, condition perks, a quest with a topic per dialogue group), its voice-set JSON for OStim, the SEQ file and the audio. It never writes into Naughty Voices or another mod. Not tested in game by the tool."),
      srow('Name in OStim\'s menu', 'What OStim lists under Sound → Player voice (or an actor\'s voice)', text(w.voiceName, (v) => saveProject({ ostim: { voiceName: v } }), { width: '320px', placeholder: w.defaultVoiceName })),
      srow('Plugin', `ESL-flagged ${w.pluginFile}: its masters are Skyrim.esm and OStim.esp, and it holds at most 2048 records`, text(w.pluginName, (v) => saveProject({ ostim: { pluginName: v } }), { width: '320px', placeholder: w.defaultPlugin })),
      srow('Voice type', 'The editor ID of the new voice type (letters, digits and _). Dialogue files go under Sound\\Voice\\<plugin>\\<voice type>', text(w.voiceType, (v) => saveProject({ ostim: { voiceType: v } }), { width: '320px', placeholder: w.defaultVoiceType })),
      srow('Sound folder', `Sound\\fx\\${w.root}\\<group>\\001.wav …: letters, digits, _ and -. Use one no other voice uses`, text(w.rootSet, (v) => saveProject({ ostim: { root: v } }), { width: '220px', placeholder: w.defaultRoot })),
      srow('Who uses it', w.who === 'mcm' ? "Nobody until it is picked in OStim's menu: the voice set's target is its own voice type, so other voice sets stay as they are"
        : w.who === 'player' ? "Target: your player (Skyrim.esm 0x7). OStim uses it for the player unless its menu picks another voice. Only one voice set can target the player: Check says when another one does"
          : 'Target: its own voice type, with every voice type, NPC and race listed below as an alias: those NPCs get it automatically', who),
      w.who === 'npcs' ? srow('Voice types', 'NPCs with one of these voice types, as Plugin|FormID (e.g. Skyrim.esm|013ADC for FemaleYoungEager)', listEditor(w.voiceTypes, (list) => saveProject({ ostim: { voiceTypes: list } }), { placeholder: 'e.g. Skyrim.esm|013ADC', check: formRef })) : null,
      w.who === 'npcs' ? srow('NPCs', "These NPCs' base records (the ID the NPC has in the Actors list, not a placed reference), as Plugin|FormID, e.g. Skyrim.esm|013BAB for Ysolda. Check says when one isn't an NPC (where the plugin can be read)", listEditor(w.npcIds, (list) => saveProject({ ostim: { npcIds: list } }), { placeholder: 'e.g. Skyrim.esm|013BAB', check: formRef })) : null,
      w.who === 'npcs' ? srow('Races', 'NPCs of these races, as Plugin|FormID, e.g. Skyrim.esm|013746 for Nords', listEditor(w.races, (list) => saveProject({ ostim: { races: list } }), { placeholder: 'e.g. Skyrim.esm|013746', check: formRef })) : null,
      w.who === 'npcs' ? srow('Give the NPCs this voice type', "Off: OStim plays this voice's sounds for them; for its dialogue it picks the line itself and plays the .fuz (first response only, no emotion, probably no subtitles). On: a SkyPatcher file gives the NPCs listed by ID this voice set's voice type, so the dialogue plays as normal dialogue, but the rest of their voiced dialogue (greetings, quests, combat) is made for their old voice type and plays silent. Needs SkyPatcher with iEnableNPCPatching=1. Not tested in game.",
        switchEl(w.giveNpcsVoiceType, (v) => saveProject({ ostim: { giveNpcsVoiceType: v } }), `Write the SkyPatcher file (${w.npcIds.length} NPC${w.npcIds.length === 1 ? '' : 's'})`, { disabled: !w.npcIds.length, title: w.npcIds.length ? '' : 'Add NPCs by ID first' })) : null,
      srow('Groups of this project', `${K.groups.length} group(s) of this project (sounds or dialogue with a condition), next to the built-in ones`, h('button.btn.sm', { title: 'Add a sound or dialogue group of this project', onclick: () => ostimAddGroup() }, '+ Add a group…')),
      (K.removedGroups || []).length ? srow('Removed groups', 'Groups of this project that were removed, with their written lines and audio. Restore puts one back as it was.',
        h('div.col', { style: { gap: '4px' } }, K.removedGroups.map((g) => h('div.row', { style: { gap: '6px' } }, h('span.grow', `${g.label} · ${g.kind === 'slots' ? `${g.written} written line(s), ` : ''}${g.lines} audio file(s)`),
          h('button.btn.sm', { title: 'Put this group back with its lines', onclick: async () => { try { await call('grunts.ostimGroup', { action: 'restore', eventId: g.id }); renderAll(); } catch { /* shown */ } } }, 'Restore'))))) : null,
      srow('Form IDs', `The plugin's form IDs are kept between exports (${K.idsKept || 0} kept), so an update keeps every record's ID and every dialogue file's name. Removed lines and groups keep theirs.`,
        h('button.btn.sm', { title: 'Number every record again from the first ID at the next export', onclick: async () => {
          if (!(await confirmBox('Renumber the form IDs?', "The next Check or export numbers every record again from the first ID, without gaps for removed lines and groups. Records then get other IDs, and the dialogue .fuz files other names: an update of an installed voice works (the old files are removed by the export), but a save that knows the old IDs may lose what OStim's menu stored for this voice. Ctrl+Z takes it back until the next export.", 'Renumber', true))) return;
          try { await call('grunts.ostimRenumber', {}); toast('The form IDs are numbered again at the next Check or export.'); renderAll(); } catch { /* shown */ }
        } }, 'Renumber…')))];
  }
  // The conditions as dropdown options, under their headings (Excitement, What's happening, ...), in the catalog's order.
  function condOptions(list, selected, disabled = () => false) {
    const out = [];
    let grp = null;
    for (const c of list) {
      const opt = h('option', { value: c.id, title: c.description, selected: c.id === selected, disabled: disabled(c) }, c.label);
      if (!c.group) { out.push(opt); grp = null; continue; }
      if (!grp || grp.label !== c.group) { grp = h('optgroup', { label: c.group }); out.push(grp); }
      grp.append(opt);
    }
    return out;
  }
  async function ostimAddGroup() {
    const K = d.kind || { conditions: [] };
    let kind = 'sound', cond = '';
    const name = h('input', { type: 'text', placeholder: 'e.g. Soft whimpers', style: { width: '100%' } });
    const condSel = h('select', { style: { width: '100%' } });
    const desc = h('div.faint');
    const clash = h('div', { style: { color: 'var(--warn)' } });
    const chosen = () => K.conditions.find((x) => x.id === cond);
    const blocked = () => kind === 'dialogue' && !!(chosen() || {}).soundOnly;
    const paint = () => {
      const c = chosen();
      desc.textContent = c ? c.description : '';
      // A sounds-only choice stays chosen when Kind changes to Dialogue: it is named, and Add refuses it.
      clash.textContent = blocked() ? `Dialogue can't use "${c.label}": OStim doesn't talk while the mouth is busy. Pick another condition, or switch Kind back to Sounds.` : '';
    };
    // Dialogue can't have a sound-only condition (OStim doesn't talk while the mouth is busy): those are greyed out for it.
    const fill = () => {
      clear(condSel).append(...condOptions(K.conditions, cond, (c) => kind === 'dialogue' && c.soundOnly && c.id !== cond));
      condSel.value = cond;
      paint();
    };
    condSel.addEventListener('change', () => { cond = condSel.value; fill(); });
    fill();
    const kindSeg = segmented([['sound', 'Sounds (takes)'], ['dialogue', 'Dialogue (written lines)']], kind, (v) => { kind = v; fill(); });
    for (;;) {
    const ok = await modal('New OStim group', [
      h('div.col', h('div.field-label', 'Name'), name),
      h('div.col', h('div.field-label', 'Kind'), kindSeg),
      h('div.col', h('div.field-label', 'When it plays'), condSel, desc, clash,
        h('div.faint', "The group goes into the voice set's moans (sounds; with a sounds-only condition, such as giving oral or kissing, into the muffled moans) or its lines during sex (dialogue). Each condition is one test OStim makes with the voiced actor and its partner. Your groups with a condition are tried in their order (Move up / Move down in the group's panel), before the excitement steps; the first whose condition passes plays. Put narrow conditions (what's happening, the scene) above broad ones (the partner, the voiced actor, place and time), or the broad one plays every time and hides them. A group without a condition goes last, as the fallback.")),
    ], [{ label: 'Cancel', value: false }, { label: 'Add', primary: true, value: true }], { help: 'ostim-voices' });
    if (!ok) return;
    if (blocked()) { toast(`Not added: dialogue can't use "${chosen().label}". Pick another condition, or switch Kind back to Sounds.`, true); continue; }
    if (!name.value.trim()) { toast('Give the group a name.', true); continue; }
    break;
    }
    try { await call('grunts.ostimGroup', { action: 'add', label: name.value.trim(), kind, condition: cond }); toast('Group added.'); renderAll(); } catch { /* shown */ }
  }
  // Where a group goes in the voice set and when it plays; this project's own groups can change it, be renamed or removed.
  function ostimGroupTools(e) {
    const K = d.kind || { conditions: [] };
    const found = K.conditions.find((c) => c.id === (e.ostimCondition || '')) || { label: 'Any time', description: '', builtInLabel: 'Any time' };
    // A built-in group without a condition plays any time it is due; one of the project's own is its list's fallback.
    const cond = e.origin === 'project' ? found : { label: found.builtInLabel || found.label, description: (e.ostimCondition || '') ? found.description : '' };
    const where = { 'moan.sound': 'moans', 'moan.soundMuffled': 'muffled moans', 'climax.sound': 'climax', 'climax.soundMuffled': 'muffled climax', 'eventTargetReactions.spank.sound': 'reaction to a spank', 'eventTargetReactions.wash.sound': 'reaction to being washed',
      'moan.dialogue': 'lines during sex', 'climaxCommentSelf.dialogue': 'comment after own climax', 'climaxCommentOther.dialogue': "comment after a partner's climax", postSceneDialogue: 'line after the scene' }[e.ostimSlot] || e.ostimSlot;
    const info = h('div.faint', `In the voice set: ${where} · when: ${cond.fullLabel || cond.label}${cond.description ? ` (${cond.description})` : ''}`);
    if (e.origin !== 'project') return info;
    const sel = h('select', { title: 'When this group plays', style: { width: '100%' } }, condOptions(K.conditions.filter((c) => e.kind === 'pool' || !c.soundOnly), e.ostimCondition || ''));
    const move = (dir) => async () => { try { await call('grunts.ostimGroup', { action: 'move', eventId: e.id, dir }); renderAll(); } catch { /* shown */ } };
    sel.addEventListener('change', async () => { try { await call('grunts.ostimGroup', { action: 'rename', eventId: e.id, condition: sel.value }); renderAll(); } catch { renderAll(); } });
    return h('div.col', { style: { gap: '4px' } }, info,
      h('div.col', { style: { gap: '2px' } }, h('span.faint', 'A group of this project · when it plays'), sel),
      h('div.row', { style: { gap: '6px', flexWrap: 'wrap' } },
        h('button.btn.sm', { title: "Try this group before the group of yours above it in the same list (OStim plays the first group whose condition passes)", onclick: move('up') }, 'Move up'),
        h('button.btn.sm', { title: 'Try this group after the group of yours below it in the same list', onclick: move('down') }, 'Move down'), h('div.spacer'),
        h('button.btn.sm', { title: 'Rename this group', onclick: async () => { const r = await prompt('Rename the group', [{ name: 'label', label: 'Name', value: e.label }]); if (r) { try { await call('grunts.ostimGroup', { action: 'rename', eventId: e.id, label: r.label }); renderAll(); } catch { /* shown */ } } } }, 'Rename…'),
        h('button.btn.sm.ghost.danger', { title: 'Remove this group (Restore in Setup & export brings it back with its lines)', onclick: async () => {
            if (bulkRunsHere()) { toast('Bulk generation is running for this project: wait for it, or press Cancel in the bar at the top, then remove the group.', true); return; }
          if (!(await confirmBox('Remove the group?', `Removes "${e.label}" from this project: ${e.slots.length ? `${e.slots.length} written line(s) and ` : ''}${e.lines.length} audio file(s) stay with it, aren't exported, and come back with Restore (Setup & export → OStim voice → Removed groups).`, 'Remove', true))) return;
          try { await call('grunts.ostimGroup', { action: 'remove', eventId: e.id }); selId = null; renderAll(); } catch { /* shown */ }
        } }, 'Remove group…')));
  }
  const bulkRunsHere = () => !!(app.job && app.job.kind === 'grunts-bulk' && app.job.id === id);
  async function ostimLine(e, o) {
    try { const r = await call('grunts.ostimLine', { eventId: e.id, ...o }); renderAll(); return r; } catch { renderAll(); return null; }
  }
  // A box for new entries (Enter adds): what is typed is kept across the page being drawn again (also while the last entry
  // is being saved), and one Enter adds once.
  // Entries typed while one is saving wait their turn (one Enter = one entry); a save that fails puts its text back.
  const entryQueue = new Map();
  function newEntryBox(key, placeholder, onAdd) {
    mem.drafts = mem.drafts || {};
    const box = h('input', { type: 'text', placeholder, style: { width: '100%' }, 'data-key': key, value: mem.drafts[key] || '' });
    box.addEventListener('input', () => { mem.drafts[key] = box.value; });
    const scroll = () => requestAnimationFrame(() => insp.querySelector(`[data-key="${CSS.escape(key)}"]`)?.scrollIntoView({ block: 'nearest' }));
    box.addEventListener('keydown', (ev) => {
      if (ev.key !== 'Enter') return;
      ev.preventDefault();
      const text = box.value.trim();
      if (!text) return;
      box.value = ''; mem.drafts[key] = '';
      const prev = entryQueue.get(key) || Promise.resolve();
      const run = prev.then(async () => {
        try { await onAdd(text); scroll(); }
        catch {
          // shown already; the text goes back into the box (before anything typed since)
          mem.drafts[key] = (text + ' ' + (mem.drafts[key] || '')).trim();
          const now = insp.querySelector(`[data-key="${CSS.escape(key)}"]`);
          if (now) now.value = mem.drafts[key];
        }
      });
      entryQueue.set(key, run);
    });
    return box;
  }
  // An OStim dialogue group: its written lines (the subtitle; one INFO each), the spoken text, then the audio or the ways to add it.
  function renderOstimLines(e) {
    const filled = e.slots.filter((s) => e.lines.some((l) => l.slot === s.id)).length;
    const add = newEntryBox('ostimline:new:' + e.id, '+ New line (the subtitle), then Enter', async (text) => { await call('grunts.ostimLine', { eventId: e.id, action: 'add', text }); renderAll(); });
    return h('div', h('div.field-label', `Written lines (${filled}/${e.slots.length} with audio)`),
      e.slots.length ? null : h('div.faint', { style: { padding: '4px 0' } }, 'No lines yet. Write what the voice says; each line becomes one line of dialogue with its own audio. Curly quotes, long dashes and … become plain ones (the game shows boxes for them).'),
      h('div.gr-lines', e.slots.map((s) => {
        const l = e.lines.find((x) => x.slot === s.id);
        const t = growBox(s.text, { title: 'The subtitle (and the lip sync text). Enter saves.', 'data-key': 'ostimtext:' + s.id });
        t.addEventListener('keydown', (ev) => { if (ev.key === 'Enter' && !ev.shiftKey) { ev.preventDefault(); t.blur(); } });
        t.addEventListener('change', () => { const v = t.value.replace(/\s+/g, ' ').trim(); if (v && v !== s.text) ostimLine(e, { action: 'text', lineId: s.id, text: v }); else t.value = s.text; });
        const head = h('div.row', { style: { gap: '6px', flexWrap: 'nowrap', alignItems: 'flex-start' } }, h('span.gr-slot', { title: s.id }, s.label), t,
          h('button.btn.sm.ghost', { 'data-key': 'ostimrm:' + s.id, title: 'Remove this written line (it goes to the removed lines of this group, with its audio, until you restore it)', onclick: async () => {
            if (bulkRunsHere()) { toast('Bulk generation is running for this project: wait for it, or press Cancel in the bar at the top, then remove the line.', true); return; }
            if (await confirmBox('Remove the line?', `Removes “${s.text}” from ${e.label}. It goes to the removed lines of this group with its audio, and Restore brings both back (also later).`, 'Remove', true)) ostimLine(e, { action: 'remove', lineId: s.id });
          } }, 'Remove'));
        const body = l ? lineRow(e, l, 0, s) : (() => {
          const row = h('div.gr-line.empty-slot', h('div.row', { style: { gap: '6px', flexWrap: 'nowrap' } }, h('span.grow.faint', 'No audio'),
            h('button.btn.sm', { 'data-key': 'ostimadd:' + s.id, title: 'Choose a file for this line', onclick: () => pickFiles(e, s.id) }, 'Add…'),
            h('button.icon-btn', { 'data-key': 'ostimrec:' + s.id, title: app.job ? 'Wait for the running task (the bar at the top)' : 'Record this line', disabled: !!app.job, onclick: () => record(e, s.id) }, '🎙'),
            P().voicePackId ? h('button.icon-btn', { 'data-key': 'ostimtts:' + s.id, title: 'Text-to-speech for this line', onclick: () => tts(e, s.id) }, 'T') : null));
          dropTarget(row, (paths) => addFiles(e, paths.slice(0, 1), s.id));
          return row;
        })();
        const older = s.audioStale ? h('div.banner.warn', { style: { margin: '2px 0 0' } }, `Audio says older words: it was made for “${s.audioText}”. Redo it (⋯ → New tries with text-to-speech, record, or Bulk ▾ with redo on); the subtitle and lip sync are the new words.`) : null;
        return h('div.gr-ddf-slot', head, saysRow(e, s), body, older);
      })),
      // Removed written lines: kept with their audio until restored.
      (e.removedLines || []).length ? h('details', h('summary.faint', `${e.removedLines.length} removed line(s) (with their audio, not exported)`),
        h('div.col', { style: { gap: '4px' } }, e.removedLines.map((r) => h('div.row', { style: { gap: '6px' } }, h('span.grow.dim', { style: { whiteSpace: 'normal' } }, `“${r.text}”${r.audio ? ' · has audio' : ''}`),
          h('button.btn.sm', { title: 'Put this line back (with its audio)', onclick: () => ostimLine(e, { action: 'restore', lineId: r.id }) }, 'Restore'))))) : null,
      add);
  }
  async function importOstim() {
    const folder = await rpc('pick.folder', { title: "The OStim voice set's mod folder (with SKSE\\Plugins\\OStim\\voice sets)" });
    if (!folder) return;
    let sets;
    try { sets = await rpc('grunts.ostimVoiceSets', { folder }); } catch (err) { fail(err); return; }
    if (!sets.length) { toast('No voice set JSON was found in that folder (SKSE\\Plugins\\OStim\\voice sets).', true); return; }
    let file = sets[0].file;
    if (sets.length > 1) {
      const pick = await modal('Which voice set?', [h('div.faint', 'That folder holds several voice sets. Pick one to import (its sounds and lines go into this project).'),
        h('div.col', { style: { gap: '4px' } }, sets.map((x) => h('button.btn', { onclick: (ev) => closeDialogOf(ev.currentTarget, x.file) }, `${x.name} · ${x.file}${x.problems ? ` · ${x.problems} problem(s)` : ''}`)))],
      [{ label: 'Cancel', value: null }], { help: 'ostim-voices' });
      if (!pick) return;
      file = pick;
    }
    try {
      const r = await withBusy(call('grunts.importOstim', { folder, file }), 'Importing the voice set', 'Reading its JSON, plugin and audio…');
      renderAll();
      await modal('Voice set imported', [h('div', `${r.files} audio file(s) and ${r.lines} written line(s) added.`),
        r.notes.length ? h('div.box.mono', { style: { maxHeight: '260px', overflow: 'auto', whiteSpace: 'pre-wrap' } }, r.notes.join('\n')) : null,
        h('div.faint', 'Ctrl+Z takes the import back (the project as it was before).')], undefined, { help: 'ostim-voices' });
    } catch { /* shown */ }
  }
  // ---------------------------------------------------------------- PPA setup, groups and presets
  function renderPpaSetup(sec, srow, text, num) {
    const p = P();
    const w = p.ppa;
    const K = d.kind || { voiceTypes: [], groups: [] };
    return [sec('Penetration Physics', 'ppa-packs', null,
      h('div.banner.warn', { style: { margin: '4px 0 8px' } }, "PPA is in beta: its voice config format changed in 0.0.39, and this tool writes the format of PPA 0.0.41. PPA's page lists SkyrimNet as not compatible. The WAV files must stay loose (PPA finds them by wildcard, not in a BSA)."),
      srow('Pack name', "The .toml's name (SKSE\\Plugins\\ppa-voice-configs\\<name>.toml) and the sound folder (Sound\\Fx\\<name>). Use a name no other PPA pack uses.", text(w.packName, (v) => saveProject({ ppa: { packName: v } }), { width: '220px', placeholder: p.defaultRoot })),
      srow('Who speaks', 'Your player, or NPCs', segmented([['player', 'Your player'], ['npc', 'NPCs']], w.who, (v) => saveProject({ ppa: { who: v } }))),
      w.who === 'npc' ? srow('NPC sex', 'PPA only plays the groups for NPCs of this sex', segmented([['female', 'Female'], ['male', 'Male'], ['any', 'Any']], w.sex, (v) => saveProject({ ppa: { sex: v } }))) : null,
      w.who === 'npc' ? h('div.faint', { style: { padding: '2px 0 6px' } }, 'An NPC gets the groups when it is on any one of the lists below (its voice type, its ID or its race). PPA itself needs every list of a preset to match, so the export writes each group once per list you fill in. With all three lists empty the groups play for every actor of that sex, your player too.') : null,
      w.who === 'npc' ? srow('Voice types', 'NPCs with one of these voice types', listEditor(w.voiceTypes, (list) => saveProject({ ppa: { voiceTypes: list } }), { placeholder: 'e.g. FemaleYoungEager', suggestions: K.voiceTypes, check: editorId })) : null,
      w.who === 'npc' ? srow('NPCs', "These NPCs, as Plugin|FormID (a load-order byte you type is dropped). PPA's way of naming records from ESL-flagged plugins isn't confirmed.", listEditor(w.npcIds, (list) => saveProject({ ppa: { npcIds: list } }), { placeholder: 'e.g. Skyrim.esm|013BAB', check: formRef })) : null,
      w.who === 'npc' ? srow('Races', 'NPCs of these races, as Plugin|FormID, e.g. Skyrim.esm|013746 for Nords', listEditor(w.races, (list) => saveProject({ ppa: { races: list } }), { placeholder: 'e.g. Skyrim.esm|013746', check: formRef })) : null,
      srow('Master volume', 'The [Settings] MasterVolume of the voice config (1.0 = as recorded; empty = 1.0)', (() => {
        const i = h('input', { type: 'number', value: w.masterVolume, min: 0, max: 4, step: 0.05, style: { width: '90px' } });
        i.addEventListener('change', () => { const v = i.value.trim() === '' ? 1 : Number(i.value); if (!(v >= 0 && v <= 4)) { toast('The master volume must be between 0 and 4.', true); i.value = w.masterVolume; return; } saveProject({ ppa: { masterVolume: v } }); });
        return i;
      })()),
      srow('.lip files', 'A .lip next to each WAV that has words (needs FaceFXWrapper and FonixData.cdf). PPA only uses them with its expression system on.', switchEl(w.writeLip, (v) => saveProject({ ppa: { writeLip: v } }), 'Write them')),
      w.inherits && w.inherits.length ? srow('Inherits', 'Kept from the imported pack and written back as it was', h('span.mono', w.inherits.join(', '))) : null,
      srow('Groups of this project', `${K.groups.length} group(s) of this project only (imported or added here), next to the built-in ones`, h('button.btn.sm', { title: 'Add a group of this project', onclick: () => ppaAddGroup() }, '+ Add a group…')),
      (K.removedGroups || []).length ? srow('Removed groups', 'Groups of this project that were removed, with their settings and lines. Restore puts one back as it was.',
        h('div.col', { style: { gap: '4px' } }, K.removedGroups.map((g) => h('div.row', { style: { gap: '6px' } }, h('span.grow', `${g.label} · ${g.lines} line(s)`),
          h('button.btn.sm', { title: 'Put this group back with its settings and lines', onclick: async () => { try { await call('grunts.ppaGroup', { action: 'restore', eventId: g.id }); renderAll(); } catch { /* shown */ } } }, 'Restore'))))) : null)];
  }
  async function ppaAddGroup(likeId = '') {
    const r = await prompt('New PPA group', [
      { name: 'label', label: 'Name', placeholder: 'e.g. Soft moans' },
      { name: 'folder', label: 'Folder (letters, digits, _ and -; empty: from the name)', placeholder: 'e.g. moan_soft' },
      { name: 'category', label: 'Category', value: 'My groups' },
    ]);
    if (!r) return;
    try { await call('grunts.ppaGroup', { action: 'add', label: r.label, folder: r.folder, category: r.category, likeId, spoken: true }); toast('Group added. Set when it plays in its event panel.'); renderAll(); } catch { /* shown */ }
  }
  function ppaGroupTools(e) {
    if (e.origin !== 'project') return null;
    return h('div.row', { style: { gap: '6px' } }, h('span.faint.grow', 'A group of this project only.'),
      h('button.btn.sm', { title: 'Rename this group', onclick: async () => { const r = await prompt('Rename the group', [{ name: 'label', label: 'Name', value: e.label }, { name: 'category', label: 'Category', value: e.category }]); if (r) { try { await call('grunts.ppaGroup', { action: 'rename', eventId: e.id, label: r.label, category: r.category }); renderAll(); } catch { /* shown */ } } } }, 'Rename…'),
      h('button.btn.sm.ghost.danger', { title: 'Remove this group and its settings (Restore in Setup & export brings it back with its lines)', onclick: async () => {
        if (bulkRunsHere()) { toast('Bulk generation is running for this project: wait for it, or press Cancel in the bar at the top, then remove the group.', true); return; }
        if (!(await confirmBox('Remove the group?', `Removes "${e.label}" and its PPA settings from this project. Its ${e.lines.length} line(s) stay in the project and aren't exported; Restore (Setup & export → Penetration Physics → Removed groups) brings the group back with its settings and lines.`, 'Remove', true))) return;
        try { await call('grunts.ppaGroup', { action: 'remove', eventId: e.id }); selId = null; renderAll(); } catch { /* shown */ }
      } }, 'Remove group…'));
  }
  // The group's PPA settings: who and when it plays. Every change is saved at once; Reset goes back to the group's defaults.
  function renderPpaPreset(e) {
    if (!e.ppa) return null;
    const K = d.kind || { sites: [], contexts: [], triggers: [], roles: [] };
    const pr = JSON.parse(JSON.stringify(e.ppa));
    const status = h('span.faint', e.ppaOwn ? 'Changed for this project' : "The group's defaults");
    const resetBtn = h('button.btn.sm.ghost', { title: "Throw this project's changes away: back to the group's defaults", style: { display: e.ppaOwn ? '' : 'none' }, onclick: async () => {
      if (!(await confirmBox('Back to the defaults?', `Throws away this project's PPA settings for "${e.label}" and uses the group's defaults again. Undo (Ctrl+Z) takes it back.`, 'Reset', true))) return;
      try { await call('grunts.ppaPreset', { eventId: e.id, reset: true }); renderAll(); } catch { /* shown */ }
    } }, 'Reset to the defaults');
    const save = debounce(async () => {
      try { await call('grunts.ppaPreset', { eventId: e.id, preset: pr }, { quiet: true }); status.textContent = 'Saved · changed for this project'; resetBtn.style.display = ''; } catch (err) { fail(err); }
    }, 400);
    const changed = () => { status.textContent = 'Saving…'; save(); };
    // A value of a site or context list: off → required (X) → excluded (!X) → off.
    const triList = (key, values, tip) => h('div.row.wrap', { style: { gap: '4px' } }, values.map((v) => {
      const state = () => (pr[key].includes(v) ? 'on' : pr[key].includes('!' + v) ? 'not' : '');
      const b = h('button.chip', { title: `${tip}: click for required, again for excluded (!${v}), again for not checked` });
      const paint = () => { const st = state(); b.textContent = st === 'not' ? '!' + v : v; b.classList.toggle('on', st === 'on'); b.style.textDecoration = st === 'not' ? 'line-through' : ''; b.style.color = st === 'not' ? 'var(--bad)' : ''; };
      b.addEventListener('click', () => {
        const st = state();
        pr[key] = pr[key].filter((x) => x !== v && x !== '!' + v);
        if (st === '') pr[key].push(v); else if (st === 'on') pr[key].push('!' + v);
        paint(); changed();
      });
      paint();
      return b;
    }));
    const n = (obj, k, o = {}) => {
      const i = h('input', { type: 'number', value: obj[k] == null ? '' : obj[k], placeholder: o.placeholder || '–', min: o.min, max: o.max, step: o.step || 'any', style: { width: o.width || '72px' }, title: o.title || '' });
      i.addEventListener('change', () => { obj[k] = i.value === '' ? (o.int ? 0 : null) : o.int ? Math.round(Number(i.value)) : Number(i.value); changed(); });
      return i;
    };
    const pairIn = (t, k, tip) => {
      const a = h('input', { type: 'number', value: t[k][0] ?? '', step: 'any', style: { width: '64px' }, title: tip });
      const b = h('input', { type: 'number', value: t[k][1] ?? '', step: 'any', style: { width: '64px' }, title: tip });
      const set = () => { t[k] = a.value === '' && b.value === '' ? [] : [Number(a.value) || 0, Number(b.value) || 0]; changed(); };
      a.addEventListener('change', set); b.addEventListener('change', set);
      return h('span.row', { style: { gap: '4px' } }, a, h('span.faint', '–'), b);
    };
    const sel = (obj, k, opts, tip) => { const s = h('select', { title: tip }, opts.map(([v, l]) => h('option', { value: v, selected: (obj[k] ?? '') === v }, l))); s.addEventListener('change', () => { obj[k] = s.value; changed(); }); return s; };
    const trigBox = h('div.col', { style: { gap: '6px' } });
    const paintTriggers = () => {
      clear(trigBox);
      pr.triggers.forEach((t, i) => {
        const ty = h('select', { title: 'When PPA checks the group' }, K.triggers.map((x) => h('option', { value: x, selected: x === t.type }, x)));
        ty.addEventListener('change', () => { t.type = ty.value; changed(); paintTriggers(); });
        const cum = t.type.startsWith('Cum') || t.type === 'Ejaculate';
        trigBox.append(h('div.gr-ppa-trigger',
          h('div.row.wrap', { style: { gap: '8px' } }, ty,
            t.type === 'Interval' ? [h('span.faint', 'every'), n(t, 'interval', { min: 0, step: 0.1, title: 'Seconds between checks' }), h('span.faint', 's')] : null,
            t.type === 'Speed' ? [h('span.faint', 'speed'), pairIn(t, 'speedRange', 'The speed range the trigger works in'), h('span.faint', 'gap'), pairIn(t, 'gap', 'Seconds between sounds at the low and at the high end of the range')] : null,
            t.type === 'Speed' ? [h('span.faint', 'site'), sel(t, 'site', [['', '(any)'], ...K.sites.map((x) => [x, x])], 'Only this penetration site')] : null,
            cum ? [h('span.faint', 'delay'), n(t, 'delay', { min: 0, max: 5, step: 0.1, title: 'Seconds after the event (5 at most)' }), h('span.faint', 's')] : null,
            h('span.faint', 'chance'), n(t, 'randomChance', { min: 0, max: 100, step: 1, placeholder: '100', title: "Chance in % (each check; Random: each second). Empty: PPA's default, 100 %" }), h('span.faint', '%'),
            h('span.faint', 'min delay'), n(t, 'minDelay', { min: 0, step: 0.1, title: 'Seconds at least between two sounds of this trigger (empty: none)' }), h('span.faint', 's'),
            t.type === 'Speed' ? [h('span.faint', 'role'), sel(t, 'role', [['', '(any)'], ...K.roles.map((x) => [x, x])], 'Only for this role')] : null,
            h('div.spacer'),
            h('button.icon-btn', { title: 'Remove this trigger', onclick: () => { pr.triggers.splice(i, 1); changed(); paintTriggers(); } }, '×')),
          t.extra && t.extra.length ? h('div.mono.faint', { title: "Kept as they were (this tool doesn't edit them)" }, t.extra.join(' · ')) : null));
      });
      if (!pr.triggers.length) trigBox.append(h('div.banner.bad', { style: { margin: 0 } }, 'No trigger: PPA never plays this group. Add one.'));
    };
    paintTriggers();
    const openKey = 'gr-ppa-open:' + id + ':' + e.id;
    const det = h('details.gr-ppa', { open: !!store.get(openKey, false) });
    det.addEventListener('toggle', () => store.set(openKey, det.open));
    det.append(
      h('summary', h('b', 'PPA settings'), ' ', status),
      h('div.col', { style: { gap: '8px', paddingTop: '6px' } },
        h('div.row.wrap', { style: { gap: '8px' } }, h('span.faint', 'Priority'), n(pr, 'priority', { step: 1, int: true, title: 'Higher wins when several groups could play (not exclusive: PPA can still play others)' }),
          h('span.faint', 'Name in the .toml'), (() => { const i = h('input', { type: 'text', value: pr.name || '', placeholder: e.folder, style: { width: '150px' } }); i.addEventListener('change', () => { pr.name = i.value.trim(); changed(); }); return i; })()),
        h('div.field-label', 'Penetrated sites'), triList('penetratedSites', K.sites, 'Penetrated site'),
        h('div.field-label', 'Penetrating sites'), triList('penetratingSites', K.sites, 'Penetrating site'),
        h('div.field-label', 'Contexts'), triList('contexts', K.contexts, 'Scene context'),
        h('div.row.wrap', { style: { gap: '8px' } },
          h('span.faint', 'Speed'), n(pr, 'speedMin', { title: 'Lowest speed (empty: no limit)' }), h('span.faint', '–'), n(pr, 'speedMax', { title: 'Highest speed (empty: no limit)' }),
          h('span.faint', 'Depth'), n(pr, 'depthMin'), h('span.faint', '–'), n(pr, 'depthMax'),
          h('span.faint', 'Girth'), n(pr, 'girthMin'), h('span.faint', '–'), n(pr, 'girthMax')),
        h('div.row.wrap', { style: { gap: '8px' } },
          h('span.faint', 'Role'), sel(pr, 'role', [['', '(not checked)'], ...K.roles.map((x) => [x, x])], "The actor's role in the scene"),
          h('span.faint', 'Has penis'), (() => { const s = h('select', [['', '(not checked)'], ['true', 'Yes'], ['false', 'No']].map(([v, l]) => h('option', { value: v, selected: String(pr.hasPenis ?? '') === v }, l))); s.addEventListener('change', () => { pr.hasPenis = s.value === '' ? null : s.value === 'true'; changed(); }); return s; })()),
        (pr.sex.length || pr.baseIds.length || pr.voiceTypes.length || pr.races.length) ? h('div.faint', { title: 'Who this group plays for, on top of Setup & export → Penetration Physics' },
          'Also for this group only: ', [pr.sex.length ? `Sex ${pr.sex.join(', ')}` : '', pr.baseIds.length ? `NPCs ${pr.baseIds.join(', ')}` : '', pr.voiceTypes.length ? `voice types ${pr.voiceTypes.join(', ')}` : '', pr.races.length ? `races ${pr.races.join(', ')}` : ''].filter(Boolean).join(' · ')) : null,
        pr.extraPredicates && pr.extraPredicates.length ? h('div.mono.faint', { title: "Kept as they were (this tool doesn't edit them)" }, 'Kept: ' + pr.extraPredicates.join(' · ')) : null,
        h('div.field-label', 'Triggers (when PPA plays the group)'), trigBox,
        h('div.row', { style: { gap: '6px' } },
          h('button.btn.sm', { title: 'Add a trigger', onclick: () => { pr.triggers.push({ type: 'Interval', interval: 2, speedRange: [], gap: [], site: '', role: '', randomChance: 50, minDelay: null, delay: null, extra: [] }); changed(); paintTriggers(); } }, '+ Trigger'),
          h('div.spacer'),
          resetBtn)));
    return det;
  }

  // Setup → Effects: the project's presets (the line toggle uses the default one).
  function renderEffects() {
    const list = fxList().map((x) => JSON.parse(JSON.stringify(x)));
    const builtIns = P().builtInEffects || [];
    const saveFx = debounce(() => saveProject({ effects: list }), 500);
    const num = (obj, k, o) => { const i = h('input', { type: 'number', value: obj[k], min: o.min, max: o.max, step: o.step || 1, style: { width: '68px' }, title: o.title || '' }); i.addEventListener('change', () => { obj[k] = Number(i.value); saveFx(); }); return h('span.gr-fx-num', h('span.faint', o.label), i); };
    const rows = list.map((fx) => {
      const isDefault = fx.id === P().defaultEffect;
      const builtIn = builtIns.find((b) => b.id === fx.id);
      const det = h('details.gr-fx-row',
        h('summary', h('b', fx.name), h('span.faint', ` · ${fx.group}`), isDefault ? h('span.badge.b-valid', { style: { marginLeft: '8px' } }, 'toggle') : null, h('span.faint.ellipsis', { style: { marginLeft: '10px' } }, fx.description)),
        h('div.col', { style: { gap: '8px', padding: '8px 0 4px 14px' } },
          h('div.row', { style: { gap: '8px' } },
            (() => { const n = h('input', { type: 'text', value: fx.name, style: { width: '220px' } }); n.addEventListener('change', () => { fx.name = n.value.trim() || fx.name; saveFx(); }); return n; })(),
            (() => { const t = h('input', { type: 'text', value: fx.description, placeholder: 'What it sounds like', style: { flex: '1' } }); t.addEventListener('change', () => { fx.description = t.value; saveFx(); }); return t; })()),
          fx.reverb ? h('div.row.wrap', { style: { gap: '10px' } },
            num(fx.reverb, 'roomSize', { label: 'Room', min: 0, max: 100 }), num(fx.reverb, 'reverberance', { label: 'Reverberance', min: 0, max: 100 }),
            num(fx.reverb, 'hfDamping', { label: 'Damping', min: 0, max: 100 }), num(fx.reverb, 'preDelayMs', { label: 'Delay ms', min: 0, max: 200 }),
            num(fx.reverb, 'toneLow', { label: 'Tone low', min: 0, max: 100 }), num(fx.reverb, 'toneHigh', { label: 'Tone high', min: 0, max: 100 }),
            num(fx.reverb, 'wetGainDb', { label: 'Wet dB', min: -20, max: 10, step: 0.5 }), num(fx.reverb, 'dryGainDb', { label: 'Dry dB', min: -20, max: 10, step: 0.5 }),
            num(fx.reverb, 'tailSeconds', { label: 'Tail s', min: 0, max: 5, step: 0.1, title: 'Silence added at the end first, so the reverb rings out (the line\'s own length when shorter)' })) : null,
          h('div.row', { style: { gap: '8px' } }, h('span.faint', 'ffmpeg filter'), (() => { const t = h('input.mono', { type: 'text', value: fx.filter, placeholder: '(none)', style: { flex: '1', fontSize: '12px' }, title: 'An ffmpeg -af chain applied before the reverb; {rate} is the file\'s sample rate' }); t.addEventListener('change', () => { fx.filter = t.value.trim(); saveFx(); }); return t; })(),
            num(fx, 'gainDb', { label: 'Gain dB', min: -20, max: 20, step: 0.5 })),
          h('div.row', { style: { gap: '6px' } },
            fx.reverb ? h('button.btn.sm.ghost', { title: 'Only the filter, no reverb', onclick: () => { fx.reverb = null; saveProject({ effects: list }); } }, 'No reverb')
              : h('button.btn.sm.ghost', { title: 'Add a reverb after the filter (starts as Inner thoughts)', onclick: () => { fx.reverb = JSON.parse(JSON.stringify((builtIns.find((b) => b.id === 'inner') || {}).reverb || {})); saveProject({ effects: list }); } }, 'Add a reverb'),
            isDefault ? h('span.faint', 'The line toggle and "all lines" use this one.') : h('button.btn.sm', { title: 'The line toggle and "all lines of this event" use this effect', disabled: !!fx.isEmpty, onclick: () => saveProject({ effects: list, defaultEffect: fx.id }) }, 'Use for the toggle'),
            h('button.btn.sm.ghost', { title: 'A copy to change without losing this one', onclick: () => { const c = JSON.parse(JSON.stringify(fx)); c.id = fx.id + '-' + Math.random().toString(36).slice(2, 6); c.name = fx.name + ' (copy)'; list.push(c); saveProject({ effects: list }); } }, 'Duplicate'),
            builtIn ? h('button.btn.sm.ghost', { title: 'Back to the built-in settings of this effect', onclick: () => { Object.assign(fx, JSON.parse(JSON.stringify(builtIn))); saveProject({ effects: list }); } }, 'Reset') : h('button.btn.sm.ghost.danger', { title: 'Delete this effect (lines that have it keep it until you take it off)', disabled: isDefault, onclick: () => { saveProject({ effects: list.filter((x) => x !== fx) }); } }, 'Delete'))));
      return det;
    });
    return h('div.section', h('div.section-head', h('h2', 'Effects'), helpButton('grunt-events'), h('div.spacer'),
      h('button.btn.sm.ghost', { title: 'Every built-in effect back as it came (your copies go)', onclick: async () => { if (await confirmBox('Reset the effects?', 'Every effect goes back to its built-in settings and your own copies are removed. Lines keep the effect they have.', 'Reset', true)) saveProject({ effects: builtIns, defaultEffect: 'inner' }); } }, 'Reset all')),
      h('div.section-body', h('div.faint', { style: { padding: '6px 0 8px' } }, 'Reverbs, filters and voice effects for lines: the switch on each line (and "all lines of this event") uses the one marked toggle; ⋯ → Effect… picks any. The reverb is Audacity\'s; the rest are ffmpeg filters.'), rows));
  }

  // ---------------------------------------------------------------- layout
  function renderAll() {
    renderHead();
    // Setup: every change draws the page again; it keeps its scroll position and the field you were in.
    if (tab === 'setup' && body.querySelector('.form-page')) { keepPlace([body], () => { clear(body); body.append(renderSetup()); }); return; }
    if (tab === 'setup') { clear(body); body.append(renderSetup()); return; }
    const draw = () => {
      clear(body);
      const banner = pathsBanner(d.paths, P().target, async () => { d = await rpc('grunts.get', { id }); byId = evById(); renderAll(); });
      const split = h('div.split' + (showInsp ? '' : '.no-insp'));
      split.append(left, insp);
      if (banner) body.append(banner);
      body.append(filters, split, statusbar);
      renderFilters();
      renderBlocks();
      renderInspector();
      renderStatus();
    };
    // The event panel keeps its scroll position and the field you were in (the whole tab is put back together).
    if (body.contains(insp)) keepPlace([insp, blocks], draw); else draw();
  }

  // While a bulk generation of this project runs, the page shows the new takes every few seconds (not while you type in a field).
  let liveTimer = null;
  document.addEventListener('job-progress', function onProgress(e) {
    if (!document.body.contains(view)) { document.removeEventListener('job-progress', onProgress); return; }
    const p = e.detail || {};
    if (p.kind !== 'grunts-bulk' || p.id !== id || liveTimer) return;
    liveTimer = setTimeout(async function tick() {
      const ae = document.activeElement;
      if (ae && view.contains(ae) && /^(INPUT|TEXTAREA|SELECT)$/.test(ae.tagName)) { liveTimer = setTimeout(tick, 2000); return; }
      liveTimer = null;
      if (document.getElementById('modal') && !document.getElementById('modal').classList.contains('hidden')) return;
      try { d = await rpc('grunts.get', { id }); byId = evById(); if (tab === 'events') renderAll(); } catch { /* keep */ }
    }, 3000);
  });
  document.addEventListener('job-done', async function onDone(e) {
    if (!document.body.contains(view)) { document.removeEventListener('job-done', onDone); audio.pause(); return; }
    const r = e.detail || {};
    if (r.kind === 'grunts-bulk' && r.id === id) {
      r.shown = true; // app.js leaves the message to this page
      clearTimeout(liveTimer); liveTimer = null;
      try { d = await rpc('grunts.get', { id }); byId = evById(); } catch { /* keep */ }
      renderAll();
      mem.failed = r.failed || 0;
      const skipped = r.skippedLines || [];
      if (!r.failed && !skipped.length && !r.stopped) { toast(r.message || 'Done.', !r.ok && !r.cancelled); return; }
      const ppaJob = r.target === 'ppa' || r.target === 'ostim';
      const v = await modal(r.stopped ? 'Bulk generation stopped' : r.cancelled ? 'Bulk generation cancelled' : 'Bulk generation finished', [
        h('div', r.message),
        r.failed ? [h('div.field-label', `Failed (${r.failed})`),
          h('div.box.mono', { style: { maxHeight: '220px', overflow: 'auto', whiteSpace: 'pre-wrap' } }, (r.failedLines || []).map((x) => `${x.label}\n    ${x.error}`).join('\n'))] : null,
        skipped.length ? h('details', h('summary.faint', `${skipped.length} left out without a request (their line changed while the job ran)`),
          h('div.box.mono', { style: { maxHeight: '160px', overflow: 'auto', whiteSpace: 'pre-wrap' } }, skipped.map((x) => `${x.label}: ${x.why}`).join('\n'))) : null,
        r.failed ? h('div.faint', ppaJob
          ? 'Retry the failed ones makes exactly these takes again (the groups keep the takes that were made); you see the count and the cost first.'
          : 'Retry the failed ones makes a new take for exactly these lines (also lines that were being redone); you see the count and the cost first.') : null,
      ], [{ label: 'Close', value: null }, r.failed ? { label: `Retry the failed ones (${r.failed})`, primary: true, value: 'retry' } : null].filter(Boolean));
      if (v === 'retry') bulkGenerateDialog('retry');
      return;
    }
    if ((r.kind === 'grunts-measure' || r.kind === 'grunts-whisper') && r.id === id) { try { d = await rpc('grunts.get', { id }); byId = evById(); } catch { /* keep */ } renderAll(); return; }
    if (r.kind !== 'grunts-export' || r.id !== id) return;
    try { d = await rpc('grunts.get', { id }); byId = evById(); } catch { /* keep */ }
    renderAll();
    if (r.ok) showReport(r.report);
    else toast(r.message || 'Export failed.', true);
  });

  renderAll();
  requestAnimationFrame(() => { blocks.scrollTop = store.get('gr-scroll:' + id, 0); });
  // Ctrl+K: every event of this project.
  setPaletteExtra(() => d.events.map((e) => ({ kind: 'Event', label: `${e.category} · ${e.label}`, sub: `${e.lines.length} line(s) · ${P().name}`, run: () => { tab = 'events'; store.set('gr-tab:' + id, 'events'); selId = e.id; catFilter = ''; search = ''; filter = 'all'; renderAll(); requestAnimationFrame(() => blocks.querySelector(`.gr-tile[data-id="${CSS.escape(e.id)}"]`)?.scrollIntoView({ block: 'center' })); } })));
  return view;
}
