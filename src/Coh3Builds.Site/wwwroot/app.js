// CoH3 Build Alarm: browse builds, play one with the voice alarm, customize and share.
// Everything visitors write is put on the page as text (textContent), never as HTML.
import { BuildAlarm, onePerUnit, resolveChoices, expandLoop, voicesFor, clock } from './alarm.js';

const FACTIONS = [['AfrikaKorps', 'DAK'], ['Wehrmacht', 'Wehrmacht'], ['Americans', 'Americans'], ['British', 'British']];
const FACTION_LABEL = Object.fromEntries(FACTIONS);
/** The game modes a build can be made for (BuildValidator.Modes); a build without one is for any mode. */
const MODES = ['1v1', '2v2', '3v3', '4v4'];
const CATEGORIES = [['infantry', 'Infantry'], ['team_weapons', 'Support weapons'], ['vehicles', 'Vehicles']];
const app = document.getElementById('app');
let catalog = null;
/** What /api/site says once per page load: { currentPatch: "3.0.4", balancePatch: "3.0.3" } (null when the server does not say). */
let site = { currentPatch: null, balancePatch: null };
let alarm = null;
let flash = null; // one-time message for the next page
// When the visitor last scrolled by hand: following the next step waits a while after that.
let lastManualScroll = -Infinity;
for (const type of ['wheel', 'touchmove']) addEventListener(type, () => { lastManualScroll = performance.now(); }, { passive: true });
addEventListener('keydown', e => { if (/^(Arrow(Up|Down)|Page(Up|Down)|Home|End| )$/.test(e.key)) lastManualScroll = performance.now(); });

// ---------- small helpers ----------

function h(tag, props = {}, ...children) {
  const el = document.createElement(tag);
  for (const [key, value] of Object.entries(props ?? {})) {
    if (value === null || value === undefined || value === false) continue;
    if (key.startsWith('on')) el.addEventListener(key.slice(2), value);
    else if (key === 'class') el.className = value;
    else if (key === 'value') el.value = value;
    else el.setAttribute(key, value === true ? '' : value);
  }
  for (const child of children.flat(Infinity)) {
    if (child === null || child === undefined || child === false) continue;
    el.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  return el;
}

/** Replaces the page: like app.replaceChildren, but skips null/false (which it would print as "null"). */
function render(...nodes) {
  app.replaceChildren(...nodes.flat(Infinity).filter(n => n !== null && n !== undefined && n !== false && n !== ''));
}

async function api(path, options = {}) {
  const response = await fetch(path, { ...options, headers: { 'Content-Type': 'application/json', ...(options.headers ?? {}) } });
  if (response.status === 204) return null;
  const body = response.headers.get('content-type')?.includes('json') ? await response.json() : null;
  if (!response.ok) {
    const error = new Error(body?.errors?.join(' ') ?? body?.detail ?? `Request failed (${response.status}).`);
    error.status = response.status;
    throw error;
  }
  return body;
}

const store = {
  get(key, fallback) { try { return JSON.parse(localStorage.getItem(key)) ?? fallback; } catch { return fallback; } },
  set(key, value) { localStorage.setItem(key, JSON.stringify(value)); },
};
// Builds published before accounts: the browser that published one keeps its edit token here (never shown). Logging in
// moves those builds to the account (claimLocalBuilds); new builds belong to an account and need no token.
const tokens = () => store.get('coh3-build-tokens', {});
// Only what the visitor chose is saved, never the defaults, so a new default reaches everyone who did
// not pick otherwise. Version 2: older saves kept the old default language (Portuguese) as if chosen,
// so their language is dropped once and the alarm starts in English.
const PREFS_KEY = 'coh3-build-prefs';
const PREFS_VERSION = 2;
const defaultPrefs = { language: 'en-US', voices: {}, volume: 100, lead: 10, author: '', mode: '', faction: '', battlegroup: '', vs: '', sort: 'top',
  patch: '', map: '', q: '', scope: 'all' };
function storedPrefs() {
  const saved = store.get(PREFS_KEY, {});
  if (saved.v === PREFS_VERSION) return saved;
  const { language, ...rest } = saved;
  return { ...rest, v: PREFS_VERSION };
}
const prefs = () => ({ ...defaultPrefs, ...storedPrefs() });

// ---------- voice and volume ----------
// One setting for the whole site (prefs: language, voices per language, volume 0–100): the alarm, the build page's
// "Test voice" and the header's voice check all use it.

const volumeOf = p => Math.max(0, Math.min(100, Number(p.volume ?? 100) || 0)) / 100;
const voiceSettings = () => { const p = prefs(); return { language: p.language, voiceName: p.voices?.[p.language] ?? '', volume: volumeOf(p) }; };

/** Says the sample line with the two beeps, at this language, voice and volume. */
function playSample({ language, voiceName, volume }) {
  new BuildAlarm({ steps: [], signals: catalog?.signals ?? {}, language, voiceName, volume, leadSeconds: 10 }).sample();
}

/** Fills a Voice select for a language, best voice first; returns the voice kept ('' = the best one). */
function fillVoiceSelect(select, hint, language, voiceName) {
  const voices = voicesFor(language);
  if (voiceName && !voices.some(v => v.name === voiceName)) voiceName = '';
  select.replaceChildren(
    h('option', { value: '', selected: !voiceName }, voices[0] ? `Best: ${voices[0].name}` : 'Browser default'),
    ...voices.map(v => h('option', { value: v.name, selected: v.name === voiceName }, v.name)));
  // Only neural voices (Edge's "Natural") and Google's (Chrome) sound natural; the Windows desktop ones are robotic.
  if (hint) hint.textContent = voices.some(v => /natural|online|neural|google/i.test(v.name)) ? ''
    : 'For a more natural voice, open this page in Microsoft Edge (its “Natural” voices) or Google Chrome.';
  return voiceName;
}

const languageOptions = language => [['en-US', 'English'], ['pt-BR', 'Português']]
  .map(([value, label]) => h('option', { value, selected: value === language }, label));

/** The open build page's hook: the header panel changed the language, voice or volume. */
let onVoicePrefs = null;
let voicePanel = null;

/** The header's "Test voice": language, voice and volume, and a Play button, to check the sound before a match. */
function renderVoicePanel() {
  const settings = voiceSettings();
  const changed = () => { onVoicePrefs?.(); };
  const voiceSelect = h('select', { 'aria-label': 'Voice', onchange: e => {
    savePrefs({ voices: { ...prefs().voices, [settings.language]: e.target.value } });
    changed();
  } });
  const hint = h('p', { class: 'muted small' });
  fillVoiceSelect(voiceSelect, hint, settings.language, settings.voiceName);
  const percent = h('span', { class: 'volume-value' }, `${Math.round(settings.volume * 100)}%`);
  voicePanel.replaceChildren(
    h('div', { class: 'voice-panel-head' }, h('strong', {}, 'Check the alarm’s sound'),
      h('button', { class: 'x', title: 'Close', 'aria-label': 'Close', onclick: closeVoicePanel }, '×')),
    h('label', { class: 'field' }, 'Language', h('select', { onchange: e => { savePrefs({ language: e.target.value }); changed(); renderVoicePanel(); } },
      languageOptions(settings.language))),
    h('label', { class: 'field' }, 'Voice', voiceSelect), hint,
    h('label', { class: 'field' }, h('span', {}, 'Volume ', percent),
      h('input', { type: 'range', min: 0, max: 100, step: 5, value: Math.round(settings.volume * 100), 'aria-label': 'Volume',
        oninput: e => { percent.textContent = `${e.target.value}%`; savePrefs({ volume: Number(e.target.value) }); changed(); } })),
    h('div', { class: 'row' }, h('button', { class: 'btn primary', onclick: () => playSample(voiceSettings()) }, '▶ Play'),
      h('span', { class: 'muted small' }, 'A sample warning and the two beeps.')));
}

const refillVoicePanel = () => { if (voicePanel) renderVoicePanel(); };

function openVoicePanel() {
  const button = document.getElementById('voice-test');
  voicePanel = h('div', { id: 'voice-panel', class: 'voice-panel', role: 'dialog', 'aria-label': 'Check the alarm’s sound' });
  renderVoicePanel();
  button.after(voicePanel);
  button.setAttribute('aria-expanded', 'true');
  speechSynthesis.addEventListener('voiceschanged', refillVoicePanel);
}

function closeVoicePanel() {
  if (!voicePanel) return;
  voicePanel.remove();
  voicePanel = null;
  document.getElementById('voice-test')?.setAttribute('aria-expanded', 'false');
  speechSynthesis.removeEventListener('voiceschanged', refillVoicePanel);
}

document.getElementById('voice-test')?.addEventListener('click', () => voicePanel ? closeVoicePanel() : openVoicePanel());
document.addEventListener('click', e => {
  if (voicePanel && !voicePanel.contains(e.target) && !e.target.closest?.('#voice-test')) closeVoicePanel();
});
document.addEventListener('keydown', e => { if (e.key === 'Escape') closeVoicePanel(); });

/** A random id for this browser, so a like counts once without an account. Only its hash is stored by the site. */
function visitorId() {
  let id = store.get('coh3-visitor', null);
  if (typeof id !== 'string' || !/^[A-Za-z0-9_-]{16,64}$/.test(id)) {
    id = [...crypto.getRandomValues(new Uint8Array(16))].map(b => b.toString(16).padStart(2, '0')).join('');
    store.set('coh3-visitor', id);
  }
  return id;
}

/** How many builds of a list get the "top" highlight (only those with at least one like). */
const TOP_HIGHLIGHT = 3;
/** Longest text step (BuildValidator.MaxNoteLength). */
const MAX_NOTE = 140;
const savePrefs = changes => store.set(PREFS_KEY, { ...storedPrefs(), ...changes, v: PREFS_VERSION });

// A build being written lives only in this page until Publish/Save. A copy is also kept here (one per new
// build, per copy and per edited build), so a reload, a closed tab or a new site version (after a deploy
// the visitor reloads to get it) never loses it. Removed after a successful save or when discarded.
const DRAFTS_KEY = 'coh3-build-drafts';
const DRAFT_DAYS = 30;
const MAX_DRAFTS = 10;
const draftKey = ({ id, from }) => id ? `edit:${id}` : from ? `copy:${from}` : 'new';
const draftFresh = d => d?.savedAt > Date.now() - DRAFT_DAYS * 864e5 && Array.isArray(d.draft?.steps);
function drafts() {
  const all = store.get(DRAFTS_KEY, {});
  return all && typeof all === 'object' && !Array.isArray(all) ? all : {};
}
function writeDrafts(all) {
  const kept = Object.entries(all).filter(([, d]) => draftFresh(d)).sort((a, b) => b[1].savedAt - a[1].savedAt).slice(0, MAX_DRAFTS);
  // Storage full or blocked (private mode): the warning when leaving the page still protects the draft.
  try { kept.length ? store.set(DRAFTS_KEY, Object.fromEntries(kept)) : localStorage.removeItem(DRAFTS_KEY); } catch { }
}
const loadDraft = key => draftFresh(drafts()[key]) ? drafts()[key] : null;
const saveDraft = (key, draft) => writeDrafts({ ...drafts(), [key]: { savedAt: Date.now(), draft } });
function removeDraft(key) {
  const all = drafts();
  if (!(key in all)) return;
  delete all[key];
  writeDrafts(all);
}
/** The editor on screen, if any: { isDirty(), persist() }. */
let activeEditor = null;
addEventListener('pagehide', () => activeEditor?.persist());
addEventListener('beforeunload', e => {
  // Closing or reloading the page while the alarm plays stops it: the browser asks first.
  if (alarm?.running) { e.preventDefault(); e.returnValue = ''; }
  if (!activeEditor) return;
  activeEditor.persist();
  if (activeEditor.isDirty()) { e.preventDefault(); e.returnValue = ''; }
});

// ---------- leaving a running alarm ----------
// A link inside the site (Builds, New build, the logo...) asks before stopping a running alarm, and so does the back
// button. Asked on the click, so a "no" leaves the page and the history as they were.
const LEAVE_ALARM = 'The alarm is running. Leave this page? The alarm will stop.';
let shownHash = location.hash;
let leaveConfirmed = false;
document.addEventListener('click', e => {
  const link = e.target.closest?.('a[href^="#"]');
  if (!link || !alarm?.running || link.getAttribute('href') === location.hash) return;
  if (confirm(LEAVE_ALARM)) leaveConfirmed = true;
  else { e.preventDefault(); e.stopPropagation(); }
}, true);

// On a phone the screen would lock and the voice stop: while the alarm runs it stays on (Screen Wake Lock, where the
// browser has it; the browser drops the lock when the page is hidden, so it is asked again when it comes back).
let wakeLock = null;
let wakeLockPending = false;
async function keepScreenOn(on) {
  try {
    if (on && !wakeLock && !wakeLockPending && 'wakeLock' in navigator && document.visibilityState === 'visible') {
      wakeLockPending = true;
      wakeLock = await navigator.wakeLock.request('screen');
      wakeLock.addEventListener('release', () => { wakeLock = null; });
    } else if (!on && wakeLock) {
      await wakeLock.release();
      wakeLock = null;
    }
  } catch {
    wakeLock = null; // refused (battery saver) or not supported: the alarm still plays
  } finally {
    wakeLockPending = false;
  }
}
document.addEventListener('visibilitychange', () => { if (alarm?.running) keepScreenOn(true); });

function parseClock(text) {
  const match = /^\s*(?:(\d{1,2}):)?(\d{1,2})\s*$/.exec(text ?? '');
  if (!match) return null;
  const seconds = Number(match[1] ?? 0) * 60 + Number(match[2]);
  return seconds <= 3600 ? seconds : null;
}

async function getCatalog() {
  if (catalog) return catalog;
  for (;;) {
    try {
      catalog = await api('/api/catalog');
      return catalog;
    } catch (error) {
      if (error.status !== 503) throw error;
      app.replaceChildren(h('p', { class: 'muted' }, 'Loading unit data… (the first run downloads the game data, this can take a minute)'));
      await new Promise(resolve => setTimeout(resolve, 3000));
    }
  }
}

const factionData = faction => catalog?.factions.find(f => f.faction === faction);
const unitOf = (faction, name) => factionData(faction)?.units.find(u => u.name.toLowerCase() === name?.toLowerCase());

function initials(name) {
  return name.split(/[\s-]+/).filter(w => /^[A-Za-z0-9]/.test(w)).slice(0, 2).map(w => w[0].toUpperCase()).join('');
}

/** Portrait (local game install only) or a colored badge by kind/category. */
function iconFor(thing, faction, small = false) {
  const size = small ? ' small' : '';
  // "if" in a neutral dark color: a choice is not a problem (the warning orange read as one), it depends on the opponent.
  if (thing.kind === 'choice') return h('span', { class: 'icon choice' + size, title: 'Choice: depends on what the opponent does' }, 'if');
  if (thing.kind === 'note') return h('span', { class: 'icon note' + size, title: 'Text step' }, '✎');
  const unit = thing.kind === 'building' || thing.kind === 'upgrade' ? null : unitOf(faction, thing.name);
  const badge = () => thing.kind === 'building' ? h('span', { class: 'icon building' + size, title: thing.name }, '⌂')
    : thing.kind === 'upgrade' ? h('span', { class: 'icon upgrade' + size, title: thing.name }, '▲')
    : h('span', { class: `icon ${unit?.category ?? ''}${size}`, title: thing.name }, initials(thing.name));
  const src = unit ? unit.icon : (thing.name && factionData(faction)?.icons?.[thing.name]);
  if (!src) return badge();
  // Buildings and upgrades get a small corner mark so they still read apart from units.
  const mark = thing.kind === 'building' ? 'building' : thing.kind === 'upgrade' ? 'upgrade' : '';
  const img = h('img', { src, alt: thing.name, loading: 'lazy' });
  const icon = h('span', { class: `icon pic ${mark}${size}`, title: thing.name }, img);
  img.addEventListener('error', () => icon.replaceWith(badge()), { once: true });
  return icon;
}

const sameName = (a, b) => (a ?? '').toLowerCase() === (b ?? '').toLowerCase();

/**
 * Whether the current catalog knows a step's unit, building or upgrade for this faction (and battlegroup, when it has one),
 * as BuildValidator checks it; a choice needs all its options known. Text steps always are. Without catalog data for the
 * faction nothing is flagged. A build saved before a patch renamed a unit has steps that are no longer known.
 */
function isKnown(thing, faction, battlegroup) {
  const data = factionData(faction);
  if (!data || thing.kind === 'note') return true;
  if (thing.kind === 'choice') return (thing.options ?? []).every(o => isKnown(o, faction, battlegroup));
  if (thing.kind === 'building') return data.buildings.some(b => sameName(b, thing.name));
  if (thing.kind === 'upgrade' && thing.squad) return !!unitOf(faction, thing.squad)?.upgrades.some(u => sameName(u, thing.name));
  if (thing.kind === 'upgrade') return data.upgrades.some(u => sameName(u.name, thing.name));
  const group = battlegroup ? data.battlegroups.find(b => sameName(b.name, battlegroup)) : null;
  return group ? group.units.some(u => sameName(u, thing.name)) : data.units.some(u => sameName(u.name, thing.name));
}

/** The indexes of a build's steps the catalog does not know (see isKnown). */
const unknownSteps = build => new Set(build.steps.map((s, i) => isKnown(s, build.faction, build.battlegroup) ? -1 : i).filter(i => i >= 0));

/** "⚠ 2 steps without an identified unit", or nothing when every step is known. */
function incompleteWarning(count) {
  if (count === 0) return null;
  return h('div', { class: 'incomplete', title: 'These steps name a unit, building or upgrade the current game data does not have for this faction or battlegroup (a patch may have renamed it).' },
    `⚠ ${count} step${count === 1 ? '' : 's'} without an identified unit`);
}

function signalText(id) { return (catalog?.signals?.[id] ?? [id])[0]; }

function thingLabel(thing) {
  if (thing.kind === 'note') return `“${thing.name}”`;
  if (thing.kind === 'building') return `Build ${thing.name}`;
  if (thing.kind === 'upgrade' && thing.squad) return `Equip ${thing.squad} with ${thing.name}`;
  if (thing.kind === 'upgrade') return `Research ${thing.name}`;
  return (thing.quantity ?? 1) > 1 ? `${thing.quantity}× ${thing.name}` : thing.name;
}

function stepLabel(step) {
  if (step.kind !== 'choice') return thingLabel(step);
  return 'Choose: ' + step.options.map(o =>
    `${o.vsFaction ? `vs ${FACTION_LABEL[o.vsFaction] ?? o.vsFaction}, ` : ''}${signalText(o.if)} → ${thingLabel(o)}`).join('; ');
}

const tag = (text, cls = '', title = null) => h('span', { class: 'tag' + (cls ? ' ' + cls : ''), title }, text);

const PATCH_PATTERN = /^\d+\.\d+(\.\d+)?$/;
const MAP_PATTERN = /^[a-z0-9_]{1,60}$/;
/** "ancona_railyard_2p" → "Ancona Railyard": underscores to spaces, the player count dropped, words capitalized. */
const mapName = slug => slug.replace(/_[2468]p$/, '').split('_').filter(Boolean).map(w => w[0].toUpperCase() + w.slice(1)).join(' ');
/** Compares two patches numerically ("3.0.10" > "3.0.9"; "3.0" = "3.0.0"): negative when a is older. */
function comparePatch(a, b) {
  const pa = a.split('.').map(Number), pb = b.split('.').map(Number);
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const d = (pa[i] ?? 0) - (pb[i] ?? 0);
    if (d !== 0) return d;
  }
  return 0;
}
// Outdated = made before the last patch that changed balance (a hotfix without balance changes flags nothing).
const isOutdated = build => { const ref = site.balancePatch ?? site.currentPatch; return !!(build.patch && ref && comparePatch(build.patch, ref) < 0); };

/** The patch a build was made for; an older one than the site's is flagged. */
function patchTag(build) {
  if (!build.patch) return null;
  return isOutdated(build)
    ? tag(`${build.patch} · possibly outdated`, 'outdated', 'Made for an older patch: a balance change may have changed this build.')
    : tag(build.patch, 'patch', `Made for patch ${build.patch}`);
}

/** Base builds: made by the site from public top-player replays (alarm-builds/). */
const officialBadge = build => build.isBase
  ? h('span', { class: 'badge-base', title: 'Made by coh3builds from public top-player replays and kept up to date with patches.' }, 'Official')
  : null;

const SOURCE_REPLAY = 'Imported from a replay';

/** Where a build comes from: its source when it has one, and "by <nickname>" (to the profile) for an account's build. */
function byline(build, linked = true) {
  const author = build.ownerUsername && linked ? h('a', { href: `#/u/${encodeURIComponent(build.ownerUsername)}` }, build.author) : build.author;
  if (!build.source) return ['by ', author];
  return [h('span', { class: 'source' }, build.source), build.ownerUsername ? [' · by ', author] : null];
}

/** "▶ used 12×": how many players started its alarm (once a day each); nothing at 0. */
const usesText = build => build.uses > 0
  ? h('span', { class: 'uses', title: 'How many times players started this build’s alarm (once a day each)' }, ` · ▶ used ${build.uses}×`)
  : null;

/** Small chips with what a build is for (mode, faction, battlegroup, opponent), so the title only names the strategy. */
function buildTags(build) {
  return h('div', { class: 'tags' },
    tag(build.mode ?? 'any mode', build.mode ? 'mode' : 'any', build.mode ? `Made for ${build.mode}` : 'For any mode'),
    tag(FACTION_LABEL[build.faction] ?? build.faction, 'faction'),
    tag(build.battlegroup ?? 'any battlegroup', build.battlegroup ? '' : 'any'),
    tag(build.vsFaction ? `vs ${FACTION_LABEL[build.vsFaction] ?? build.vsFaction}` : 'vs any', build.vsFaction ? '' : 'any'),
    patchTag(build),
    build.map ? tag(mapName(build.map), 'map', `Made for ${build.map}`) : null,
    build.loop ? tag(`↻ loop from ${clock(build.loop.from)}`, 'any', loopText(build.loop)) : null);
}

/** "From 20:00, the steps marked ↻ repeat every 3:00 until 60:00 or Stop." */
function loopText(loop) {
  return `From ${clock(loop.from)}, the steps marked ↻ repeat every ${clock(loop.every)} until 60:00 or Stop.`;
}

function factionSelect(value, onChange, { allowAny = false, anyLabel = 'Any' } = {}) {
  return h('select', { onchange: e => onChange(e.target.value) },
    allowAny ? h('option', { value: '' }, anyLabel) : null,
    FACTIONS.map(([id, label]) => h('option', { value: id, selected: id === value }, label)));
}

function battlegroupSelect(faction, value, onChange) {
  const groups = factionData(faction)?.battlegroups ?? [];
  return h('select', { onchange: e => onChange(e.target.value), disabled: !faction },
    h('option', { value: '' }, 'Any / none'),
    groups.map(b => h('option', { value: b.name, selected: b.name === value }, b.name)));
}

// A phone (touch screen, small) gets a word that its screen stays on; a computer, the advice to play the alarm on a phone.
const onPhone = () => matchMedia('(pointer: coarse)').matches && Math.min(screen.width, screen.height) < 768;

function phoneTip() {
  if (onPhone())
    return 'wakeLock' in navigator ? h('p', { class: 'muted small' }, 'Your screen stays on while the alarm runs.') : null;
  // The address to open on the phone, ready to select and copy (the clipboard is not always allowed).
  const address = h('input', { type: 'text', readonly: true, value: location.href, 'aria-label': 'Address of this build',
    onfocus: e => e.target.select() });
  const copy = h('button', { class: 'btn small', onclick: async () => {
    try {
      await navigator.clipboard.writeText(location.href);
      copy.textContent = 'Copied';
    } catch {
      address.focus();
    }
  } }, 'Copy link');
  return h('div', { class: 'phone-tip' },
    h('strong', {}, '📱 Best on your phone'),
    h('p', {}, 'Open this build on your phone and keep it next to you: the game keeps the whole screen, the phone reads the steps aloud, and its screen stays on while the alarm runs.'),
    h('div', { class: 'row' }, address, copy));
}

function showFlash() {
  if (!flash) return null;
  const node = flash;
  flash = null;
  return node;
}

// ---------- pages ----------

async function listPage() {
  await getCatalog();
  const p = prefs();
  const filters = {
    mode: MODES.includes(p.mode) ? p.mode : '', faction: p.faction, battlegroup: p.battlegroup, vs: p.vs,
    sort: ['new', 'used'].includes(p.sort) ? p.sort : 'top',
    patch: p.patch ?? '', map: p.map ?? '', q: p.q ?? '', scope: ['mine', 'saved'].includes(p.scope) ? p.scope : 'all',
  };
  const results = h('div', { class: 'grid' });
  const filterBar = h('div', { class: 'filters' });
  const count = h('span', { class: 'muted small' });
  let loaded = []; // the builds of the server's filters (or of the account), before patch, map and search
  let account = null; // /api/account/builds, once, for "My builds" and "Saved"

  // One input for the whole page, so typing never loses focus when the bar is drawn again.
  let searchTimer = 0;
  const search = h('input', { type: 'search', class: 'search', value: filters.q, placeholder: 'Search title, author, units, notes…',
    'aria-label': 'Search builds', oninput: e => {
      filters.q = e.target.value;
      clearTimeout(searchTimer);
      searchTimer = setTimeout(show, 150);
    } });

  async function load() {
    savePrefs(filters);
    const scope = me ? filters.scope : 'all';
    if (scope !== 'all') {
      account ??= await api('/api/account/builds');
      loaded = scope === 'mine' ? account.builds : account.saved;
    } else {
      // Mode, faction, battlegroup and opponent on the server; patch, map and search here, over the loaded list.
      const server = { mode: filters.mode, faction: filters.faction, battlegroup: filters.battlegroup, vs: filters.vs, sort: filters.sort };
      const query = new URLSearchParams(Object.entries(server).filter(([, v]) => v)).toString();
      loaded = await api('/api/builds' + (query ? '?' + query : ''));
    }
    renderFilters();
    show();
  }

  function show() {
    savePrefs(filters);
    const builds = sortBuilds(loaded.filter(b => matchesFilters(b, filters)), filters.sort);
    // The most liked of this list stand out, whichever order it is shown in.
    const top = new Set([...builds].filter(b => b.likes > 0).sort((a, b) => b.likes - a.likes).slice(0, TOP_HIGHLIGHT).map(b => b.id));
    count.textContent = loaded.length ? `${builds.length} of ${loaded.length}` : '';
    const empty = me && filters.scope === 'saved' && loaded.length === 0 ? ['Press ☆ Save on a build to keep it here.']
      : me && filters.scope === 'mine' && loaded.length === 0 ? ['You have not published a build yet. ', h('a', { href: '#/new' }, 'Create one'), '.']
      : ['No builds for these filters yet. ', h('a', { href: '#/new' }, 'Create one'), '.'];
    results.replaceChildren(...(builds.length === 0 ? [h('p', { class: 'muted' }, empty)] : builds.map(b => card(b, top.has(b.id)))));
  }

  const chips = (options, current, pick) => h('div', { class: 'chips' }, options.map(([id, label]) =>
    h('button', { class: 'chip' + (current === id ? ' on' : ''), onclick: () => pick(id) }, label)));
  const change = (key, reload = true) => value => {
    filters[key] = value;
    if (key === 'faction') filters.battlegroup = '';
    if (reload) load(); else { renderFilters(); show(); }
  };

  function renderFilters() {
    // Patches and maps of the loaded builds (newest patch first); a chosen one stays listed even when none has it now.
    const patches = [...new Set([...loaded.map(b => b.patch), filters.patch].filter(Boolean))].sort((a, b) => comparePatch(b, a));
    const maps = [...new Set([...loaded.map(b => b.map), filters.map].filter(Boolean))].sort((a, b) => mapName(a).localeCompare(mapName(b)));
    filterBar.replaceChildren(
      // The mode first and biggest: a 1v1 build rarely works in a 4v4. A build for any mode shows under every mode.
      h('div', { class: 'filter-main' },
        h('label', { class: 'field mode-filter' }, 'Mode', chips([['', 'Any'], ...MODES.map(m => [m, m])], filters.mode, change('mode'))),
        h('label', { class: 'field search-field' }, h('span', {}, 'Search ', count), search),
        me ? h('label', { class: 'field' }, 'Show', chips([['all', 'All builds'], ['mine', 'My builds'], ['saved', 'Saved']], filters.scope, change('scope'))) : null),
      h('div', { class: 'filter-rest' },
        h('label', { class: 'field' }, 'Your faction', chips([['', 'All'], ...FACTIONS], filters.faction ?? '', change('faction'))),
        h('label', { class: 'field' }, 'Battlegroup', battlegroupSelect(filters.faction, filters.battlegroup, change('battlegroup'))),
        h('label', { class: 'field' }, 'Opponent', factionSelect(filters.vs, change('vs'), { allowAny: true })),
        h('label', { class: 'field' }, 'Patch', h('select', { onchange: e => change('patch', false)(e.target.value) },
          h('option', { value: '' }, 'Any'),
          patches.map(v => h('option', { value: v, selected: v === filters.patch }, v === site.currentPatch ? `${v} (current)` : v)))),
        // Only when some build names a map: a list with "Any" alone says nothing.
        maps.length ? h('label', { class: 'field' }, 'Map', h('select', { onchange: e => change('map', false)(e.target.value) },
          h('option', { value: '' }, 'Any'),
          maps.map(v => h('option', { value: v, selected: v === filters.map }, mapName(v))))) : null,
        h('label', { class: 'field' }, 'Order', chips([['top', 'Most liked'], ['used', 'Most used'], ['new', 'Newest']], filters.sort, change('sort')))));
  }

  renderFilters();
  render(showFlash(), h('h1', {}, 'Build orders'),
    h('p', { class: 'muted' }, 'Pick a build and press Start when the match begins: the page reads each step aloud a few seconds early.'),
    filterBar, results);
  await load();
}

/** Every filter of the list, as the server applies the first four: a build without a mode, opponent, patch or map matches any. */
function matchesFilters(build, f) {
  if (f.mode && build.mode && build.mode !== f.mode) return false;
  if (f.faction && build.faction !== f.faction) return false;
  if (f.battlegroup && build.battlegroup !== f.battlegroup) return false;
  if (f.vs && build.vsFaction && build.vsFaction !== f.vs) return false;
  if (f.patch && build.patch && build.patch !== f.patch) return false;
  if (f.map && build.map && build.map !== f.map) return false;
  const words = (f.q ?? '').toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) return true;
  const things = build.steps.flatMap(s => [s, ...(s.options ?? [])]).flatMap(t => [t.kind === 'choice' ? '' : t.name, t.squad, t.namePt]);
  const text = [build.title, build.author, build.ownerUsername, build.source, build.notes, build.battlegroup, build.map && mapName(build.map), ...things]
    .filter(Boolean).join(' ').toLowerCase();
  return words.every(w => text.includes(w));
}

/** The server's orders, for lists sorted here ("My builds", "Saved"): most liked, most used or newest. */
function sortBuilds(builds, sort) {
  const newer = (a, b) => Date.parse(b.updatedAt) - Date.parse(a.updatedAt);
  const liked = (a, b) => (b.likes ?? 0) - (a.likes ?? 0) || Number(b.isBase) - Number(a.isBase) || newer(a, b);
  return [...builds].sort(sort === 'new' ? newer : sort === 'used' ? (a, b) => (b.uses ?? 0) - (a.uses ?? 0) || liked(a, b) : liked);
}

function card(build, isTop = false) {
  // The title's link covers the whole card (.card-link::after), so the author's link inside it still works.
  return h('div', { class: 'card' + (isTop ? ' most-liked' : '') },
    h('div', { class: 'card-head' },
      h('div', { class: 'title' }, h('a', { class: 'card-link', href: `#/b/${build.id}` }, build.title), officialBadge(build)),
      isTop ? h('span', { class: 'badge-top' }, '★ Top') : null,
      h('span', { class: 'likes' + (build.likes > 0 ? ' some' : ''), title: `${build.likes} like${build.likes === 1 ? '' : 's'}` }, `♥ ${build.likes}`)),
    buildTags(build),
    h('div', { class: 'meta' }, byline(build), usesText(build)),
    incompleteWarning(unknownSteps(build).size),
    h('div', { class: 'strip' }, build.steps.slice(0, 12).map(s => {
      const icon = iconFor(s, build.faction, true);
      if (!isKnown(s, build.faction, build.battlegroup)) icon.classList.add('unknown');
      return icon;
    })));
}

async function buildPage(id) {
  await getCatalog();
  const build = await api(`/api/builds/${encodeURIComponent(id)}`);
  const p = prefs();
  const token = tokens()[id];
  // voiceName '' = the best voice of the language (voicesFor); a picked one is remembered per language.
  const settings = { language: p.language, voiceName: p.voices?.[p.language] ?? '', volume: volumeOf(p), lead: Number(p.lead) || 10,
    opponent: build.vsFaction ?? '', follow: p.follow ?? true };

  const clockEl = h('div', { class: 'clock' }, '0:00');
  const nextEl = h('div', { class: 'next-line muted' }, 'Press Start when the match begins.');
  const delayEl = h('div', { class: 'delay' });
  const stepsEl = h('ol', { class: 'steps' });
  // The first Start of this page load tells the site the build was used (it counts once a day per visitor).
  let useSent = false;
  const usesEl = h('span');
  const showUses = () => usesEl.replaceChildren(...[usesText(build)].filter(Boolean));
  showUses();
  const startBtn = h('button', { class: 'btn primary big', onclick: () => {
    if (!alarm.running && !useSent) {
      useSent = true;
      api(`/api/builds/${build.id}/use`, { method: 'POST', headers: { 'X-Visitor': visitorId() } })
        .then(result => { if (result) { build.uses = result.uses; showUses(); } })
        .catch(() => {});
    }
    if (alarm.running) alarm.stop(); else alarm.start();
    keepScreenOn(alarm.running);
  } }, 'Start');
  let rows = [];
  let followed = null; // the row the page last scrolled to

  const inLoop = step => !!build.loop && step.at >= build.loop.from;
  // Steps the current catalog does not know, by their index in the build (step.src after expandLoop).
  const unknown = unknownSteps(build);
  const keyOf = step => `${step.src}:${step.part}`;

  function alarmSteps() {
    return onePerUnit(expandLoop(resolveChoices(build.steps, settings.opponent || null), build.loop),
      name => unitOf(build.faction, name)?.buildSeconds ?? null);
  }

  function setupAlarm() {
    alarm?.stop();
    const steps = alarmSteps();
    alarm = new BuildAlarm({ steps, signals: catalog.signals, language: settings.language, voiceName: settings.voiceName, volume: settings.volume,
      leadSeconds: settings.lead, onChange: update });
    followed = null;
    // One row per unit of the first time through; the loop's later rounds light up the same rows.
    rows = steps.filter(step => step.round === 0).map(step => ({
      step,
      el: h('li', { class: 'step' + (inLoop(step) ? ' in-loop' : '') + (unknown.has(step.src) ? ' unknown' : '') },
        h('span', { class: 'time' }, clock(step.at)), iconFor(step, build.faction), h('span', {}, stepLabel(step)),
        unknown.has(step.src) ? h('span', { class: 'unknown-mark', title: 'Not in the current game data for this faction or battlegroup' }, '⚠') : null,
        inLoop(step) ? h('span', { class: 'loop-mark', title: 'Repeats in the loop' }, '↻') : null),
    }));
    stepsEl.replaceChildren(...rows.map(r => r.el));
    update();
  }

  function update() {
    const elapsed = alarm.elapsed();
    clockEl.textContent = clock(elapsed);
    startBtn.textContent = alarm.running ? 'Stop' : 'Start';
    const next = alarm.running ? alarm.nextIndex() : -1;
    const nextStep = next >= 0 ? alarm.steps[next] : null;
    // The round being played: the next step's, or the last one once everything is due.
    const round = nextStep?.round ?? Math.max(0, ...alarm.steps.filter(s => s.at <= elapsed).map(s => s.round));
    const byRound = new Map(alarm.steps.map(s => [`${s.round}|${keyOf(s)}`, s]));
    rows.forEach(({ step, el }) => {
      const current = (inLoop(step) && byRound.get(`${round}|${keyOf(step)}`)) || step;
      el.classList.toggle('done', alarm.running && current.at <= elapsed);
      el.classList.toggle('next', !!nextStep && current === nextStep);
    });
    followNext();
    if (nextStep) {
      nextEl.textContent = `Next at ${clock(nextStep.at)}${nextStep.round > 0 ? ` (loop, round ${nextStep.round + 1})` : ''}: ${stepLabel(nextStep)}`;
    } else if (alarm.running) nextEl.textContent = 'Last step done.';
    const stats = alarm.delayStats();
    delayEl.textContent = stats ? `Timer delay over ${stats.count} warnings: avg ${Math.round(stats.avg)} ms, max ${Math.round(stats.max)} ms` : '';
  }

  // Keeps the next step in the middle of the screen while the alarm plays, unless the visitor scrolled in the last 8 s.
  function followNext() {
    const row = rows.find(r => r.el.classList.contains('next'))?.el ?? null;
    if (!row || row === followed || !settings.follow || !alarm.running) return;
    if (performance.now() - lastManualScroll < 8000) return; // tried again on the next tick
    followed = row;
    // A hidden page (game in fullscreen, alarm in a background window) doesn't animate a smooth scroll: jump instead.
    const smooth = !document.hidden && !matchMedia('(prefers-reduced-motion: reduce)').matches;
    row.scrollIntoView({ block: 'center', behavior: smooth ? 'smooth' : 'auto' });
  }

  const shiftBtn = seconds => h('button', { class: 'btn', title: seconds > 0 ? 'The game is ahead' : 'The game is behind', onclick: () => alarm.shift(seconds) },
    seconds > 0 ? `+${seconds} s` : `−${-seconds} s`);

  // The voices load asynchronously, so the list is filled again when they arrive.
  const voiceSelect = h('select', { 'aria-label': 'Voice', onchange: e => {
    settings.voiceName = e.target.value;
    savePrefs({ voices: { ...prefs().voices, [settings.language]: settings.voiceName } });
    refillVoicePanel();
    setupAlarm();
  } });
  const voiceHint = h('p', { class: 'muted small' });
  const fillVoices = () => { settings.voiceName = fillVoiceSelect(voiceSelect, voiceHint, settings.language, settings.voiceName); };
  fillVoices();
  speechSynthesis.addEventListener('voiceschanged', fillVoices);
  const languageSelect = h('select', { onchange: e => {
    settings.language = e.target.value;
    settings.voiceName = prefs().voices?.[settings.language] ?? '';
    savePrefs({ language: e.target.value });
    fillVoices();
    refillVoicePanel();
    setupAlarm();
  } }, languageOptions(settings.language));
  // The header's voice check changed the setting: the running alarm keeps going with the new voice or volume.
  onVoicePrefs = () => {
    Object.assign(settings, voiceSettings());
    languageSelect.value = settings.language;
    fillVoices();
    if (alarm) Object.assign(alarm, { language: settings.language, voiceName: settings.voiceName, volume: settings.volume });
  };

  const player = h('aside', { class: 'player' },
    clockEl, nextEl,
    h('div', { class: 'row', style: null }, startBtn, h('span', { class: 'spacer' }), shiftBtn(-5), shiftBtn(5)),
    h('label', { class: 'field' }, 'Opponent (settles faction-only choices)',
      factionSelect(settings.opponent, v => { settings.opponent = v; setupAlarm(); }, { allowAny: true, anyLabel: 'Unknown' })),
    h('div', { class: 'row' },
      h('label', { class: 'field' }, 'Language', languageSelect),
      h('label', { class: 'field' }, 'Warn ahead', h('select', { onchange: e => { settings.lead = Number(e.target.value); savePrefs({ lead: settings.lead }); setupAlarm(); } },
        [5, 10, 15].map(s => h('option', { value: s, selected: s === settings.lead }, `${s} s`)))),
      h('button', { class: 'btn', title: 'A sample warning and the two beeps (volume: 🔊 in the header)', onclick: () => playSample(settings) }, 'Test voice')),
    h('label', { class: 'field' }, 'Voice', voiceSelect), voiceHint,
    h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: settings.follow, onchange: e => {
      settings.follow = e.target.checked;
      savePrefs({ follow: settings.follow });
      followed = null;
      update();
    } }), 'Scroll to the next step'),
    delayEl,
    onPhone() ? phoneTip() : null);

  const likeState = { liked: false, likes: build.likes ?? 0, busy: false };
  const likeBtn = h('button', { class: 'btn like', onclick: async () => {
    if (likeState.busy) return;
    likeState.busy = true;
    try {
      Object.assign(likeState, await api(`/api/builds/${build.id}/like`,
        { method: likeState.liked ? 'DELETE' : 'PUT', headers: { 'X-Visitor': visitorId() } }));
    } catch (error) {
      alert(error.message);
    } finally {
      likeState.busy = false;
      showLike();
    }
  } });
  function showLike() {
    likeBtn.textContent = `${likeState.liked ? '♥ Liked' : '♡ Like'} · ${likeState.likes}`;
    likeBtn.classList.toggle('on', likeState.liked);
    likeBtn.title = likeState.liked ? 'Click to take your like back' : 'Like this build: the most liked are shown first';
  }
  showLike();
  api(`/api/builds/${build.id}/like`, { headers: { 'X-Visitor': visitorId() } })
    .then(state => { Object.assign(likeState, state); showLike(); })
    .catch(() => {});

  // Saved builds go to the profile; without an account the button leads to the login.
  const saveState = { saved: false, busy: false };
  const saveBtn = h('button', { class: 'btn save', onclick: async () => {
    if (!me) { location.hash = `#/login?next=${encodeURIComponent(location.hash)}`; return; }
    if (saveState.busy) return;
    saveState.busy = true;
    try {
      Object.assign(saveState, await api(`/api/builds/${build.id}/save`, { method: saveState.saved ? 'DELETE' : 'PUT' }));
    } catch (error) {
      alert(error.message);
    } finally {
      saveState.busy = false;
      showSave();
    }
  } });
  function showSave() {
    saveBtn.textContent = saveState.saved ? '★ Saved' : '☆ Save';
    saveBtn.classList.toggle('on', saveState.saved);
    saveBtn.title = me ? (saveState.saved ? 'In your profile. Click to remove it.' : 'Keep this build in your profile') : 'Log in to keep builds in your profile';
  }
  showSave();
  if (me) api(`/api/builds/${build.id}/save`).then(state => { Object.assign(saveState, state); showSave(); }).catch(() => {});

  // The author changes it: an account's build from that account, an older one from the browser holding its token.
  const canEdit = isMine(build) || (!build.ownerUsername && !!token);
  const actions = h('div', { class: 'row' },
    likeBtn,
    saveBtn,
    h('a', { class: 'btn', href: `#/new?from=${build.id}` }, 'Customize'),
    canEdit ? h('a', { class: 'btn', href: `#/edit/${build.id}` }, 'Edit') : null,
    canEdit ? h('button', { class: 'btn danger', onclick: async () => {
      if (!confirm('Delete this build for everyone? This cannot be undone.')) return;
      await api(`/api/builds/${build.id}`, { method: 'DELETE', headers: token && !build.ownerUsername ? { 'X-Edit-Token': token } : {} });
      location.hash = '#/';
    } }, 'Delete') : null,
    h('span', { class: 'spacer' }),
    build.isBase ? null : h('button', { class: 'btn', onclick: async e => {
      if (!confirm('Report this build as spam or offensive? After a few reports it is hidden.')) return;
      await api(`/api/builds/${build.id}/report`, { method: 'POST' });
      e.target.textContent = 'Reported';
      e.target.disabled = true;
    } }, 'Report'));

  render(showFlash(),
    h('h1', {}, build.title, officialBadge(build)),
    buildTags(build),
    h('div', { class: 'meta' }, byline(build), usesEl),
    build.notes ? h('p', {}, build.notes) : null,
    actions,
    onPhone() ? null : phoneTip(),
    h('div', { class: 'build-layout' }, h('div', {}, h('h2', {}, 'Steps (one line per unit)'), incompleteWarning(unknownSteps(build).size), stepsEl,
      build.loop ? h('p', { class: 'loop-note' }, '↻ ', loopText(build.loop)) : null), player));
  setupAlarm();
}

async function editorPage({ id, from }) {
  await getCatalog();
  const p = prefs();
  // Publishing (a new build or a copy) needs an account; the draft waits in this browser meanwhile.
  if (!id && !me) {
    flash = h('div', { class: 'notice' }, 'Log in or create an account to publish builds.');
    location.hash = `#/login?next=${encodeURIComponent(location.hash)}`;
    return;
  }
  const token = id ? tokens()[id] : null;
  const source = id || from ? await api(`/api/builds/${encodeURIComponent(id ?? from)}`) : null;
  // An owned build changes only for its account; one from before accounts, only in the browser holding its token.
  if (id && !(isMine(source) || (!source.ownerUsername && token))) {
    render(h('p', { class: 'error' }, 'Only the author of this build can change it. ', h('a', { href: `#/new?from=${id}` }, 'Customize a copy instead'), '.'));
    return;
  }
  const byAccount = !id || !!source.ownerUsername;
  const draft = source
    ? { title: id ? source.title : `${source.title} (custom)`.slice(0, 80), author: id ? source.author : p.author, mode: source.mode ?? '', faction: source.faction,
        battlegroup: source.battlegroup ?? '', vsFaction: source.vsFaction ?? '', patch: source.patch ?? '', source: source.source ?? '', map: source.map ?? '', notes: source.notes ?? '', steps: structuredClone(source.steps),
        loop: source.loop ? { ...source.loop } : null }
    : { title: '', author: p.author, mode: MODES.includes(p.mode) ? p.mode : '', faction: p.faction || 'British', battlegroup: p.battlegroup || '', vsFaction: '', patch: site.currentPatch ?? '', source: '', map: '', notes: '', steps: [], loop: null };

  // Unsaved work from before (reload, closed tab, new site version) comes back; only changes are kept.
  const key = draftKey({ id, from });
  const baseline = JSON.stringify(draft);
  const restored = loadDraft(key);
  if (restored) Object.assign(draft, restored.draft);
  const isDirty = () => JSON.stringify(draft) !== baseline;
  // Once saved or discarded, nothing writes the draft back (the Publish/Cancel click itself also
  // reaches the editor's listeners below and would schedule one).
  let forgotten = false;
  const persist = () => { if (!forgotten) isDirty() ? saveDraft(key, draft) : removeDraft(key); };
  let persistTimer = 0;
  const schedulePersist = () => { clearTimeout(persistTimer); persistTimer = setTimeout(persist, 300); };
  activeEditor = { isDirty, persist: () => { clearTimeout(persistTimer); persist(); } };
  const forget = () => { forgotten = true; clearTimeout(persistTimer); removeDraft(key); activeEditor = null; };

  const stepsEl = h('div', { class: 'steps' });
  const loopEl = h('div', { class: 'loop-box' });
  const paletteEl = h('div', { class: 'palette' });
  const errorsEl = h('div');
  const bgHolder = h('span');
  let tab = 'units';

  const availableUnits = () => {
    const data = factionData(draft.faction);
    const group = data?.battlegroups.find(b => b.name === draft.battlegroup);
    const allowed = group ? new Set(group.units) : null;
    return (data?.units ?? []).filter(u => !allowed || allowed.has(u.name));
  };

  function isValid(thing) {
    const data = factionData(draft.faction);
    if (!data) return true;
    if (thing.kind === 'unit') return availableUnits().some(u => u.name === thing.name);
    if (thing.kind === 'building') return data.buildings.includes(thing.name);
    if (thing.kind === 'upgrade' && thing.squad) return !!unitOf(draft.faction, thing.squad)?.upgrades.includes(thing.name);
    if (thing.kind === 'upgrade') return data.upgrades.some(u => u.name === thing.name);
    if (thing.kind === 'note') return !!thing.name?.trim() && thing.name.length <= MAX_NOTE;
    return (thing.options?.length ?? 0) > 0 && thing.options.every(o => !!o.if && isValid(o));
  }

  // ---- choice options: vs faction + condition + what to do ----
  const signalIds = () => Object.keys(catalog?.signals ?? {});

  /** Every thing an option can be, as <select> options; the value is JSON [kind, name, squad]. */
  function thingOptions(option) {
    const data = factionData(draft.faction);
    const value = (kind, name, squad = null) => JSON.stringify([kind, name, squad]);
    const current = value(option.kind, option.kind === 'note' ? '' : option.name, option.squad ?? null);
    let found = false;
    const opt = (v, label) => { found ||= v === current; return h('option', { value: v, selected: v === current }, label); };
    const squads = [...new Set([...draft.steps.filter(s => s.kind === 'unit').map(s => s.name), option.squad].filter(Boolean))]
      .map(name => unitOf(draft.faction, name)).filter(u => u?.upgrades.length);
    const list = [
      opt(value('note', ''), '✎ Write a text…'),
      h('optgroup', { label: 'Units' }, availableUnits().map(u => opt(value('unit', u.name), u.name))),
      h('optgroup', { label: 'Buildings' }, (data?.buildings ?? []).map(b => opt(value('building', b), `Build ${b}`))),
      h('optgroup', { label: 'Global upgrades' }, (data?.upgrades ?? []).map(u => opt(value('upgrade', u.name), `Research ${u.name}`))),
      squads.map(unit => h('optgroup', { label: `Upgrades for ${unit.name}` },
        unit.upgrades.map(name => opt(value('upgrade', name, unit.name), `${name} on ${unit.name}`)))),
    ];
    // Something this faction/battlegroup does not have (after changing them): shown, not silently swapped.
    return found ? list : [h('option', { value: current, selected: true }, `⚠ ${thingLabel(option)} (not available)`), ...list];
  }

  /** A text step's words, plus the optional Portuguese version the Portuguese voice says instead. */
  function noteInputs(thing) {
    return h('div', { class: 'note-inputs' },
      h('input', { type: 'text', class: 'note-text', maxlength: MAX_NOTE, value: thing.name, placeholder: 'What the alarm says', 'aria-label': 'Text',
        oninput: e => { thing.name = e.target.value; }, onchange: () => renderSteps() }),
      h('input', { type: 'text', class: 'note-text pt', maxlength: MAX_NOTE, value: thing.namePt ?? '', lang: 'pt-BR',
        placeholder: 'Em português (optional, for the Portuguese voice)', 'aria-label': 'Text in Portuguese',
        oninput: e => { thing.namePt = e.target.value.trim() ? e.target.value : null; } }));
  }

  function optionRow(step, option) {
    const remove = () => { step.options.splice(step.options.indexOf(option), 1); renderSteps(); };
    return h('div', { class: 'option-row' + (option.if && isValid(option) ? '' : ' invalid') },
      factionSelect(option.vsFaction ?? '', v => { option.vsFaction = v || null; renderSteps(); }, { allowAny: true, anyLabel: 'vs any' }),
      h('select', { 'aria-label': 'Condition', onchange: e => { option.if = e.target.value; renderSteps(); } },
        signalIds().map(id => h('option', { value: id, selected: id === option.if }, signalText(id)))),
      h('select', { 'aria-label': 'What to do', onchange: e => {
        const [kind, name, squad] = JSON.parse(e.target.value);
        const keepText = kind === 'note' && option.kind === 'note';
        Object.assign(option, { kind, name: keepText ? option.name : name, squad: squad ?? null, quantity: option.quantity || 1 });
        renderSteps();
      } }, thingOptions(option)),
      option.kind === 'note'
        ? noteInputs(option)
        : option.kind === 'unit'
          ? h('input', { class: 'qty', type: 'number', min: 1, max: 10, value: option.quantity ?? 1, 'aria-label': 'Quantity',
              onchange: e => { option.quantity = Math.max(1, Math.min(10, Number(e.target.value) || 1)); renderSteps(); } })
          : h('span'),
      step.options.length > 1 ? h('button', { class: 'x', title: 'Remove option', onclick: remove }, '×') : h('span'));
  }

  function choiceBox(step) {
    return h('div', { class: 'choice-box' },
      step.options.map(option => optionRow(step, option)),
      step.options.length < 6
        ? h('button', { class: 'btn small', onclick: () => {
            step.options.push({ vsFaction: null, if: 'otherwise', kind: 'unit', name: availableUnits()[0]?.name ?? '', quantity: 1, squad: null });
            renderSteps();
          } }, '+ Option')
        : null);
  }

  function newChoice() {
    const first = availableUnits()[0]?.name ?? '';
    const signal = signalIds().find(id => id !== 'otherwise') ?? 'otherwise';
    add({ kind: 'choice', name: 'Choice', options: [
      { vsFaction: null, if: signal, kind: 'unit', name: first, quantity: 1, squad: null },
      { vsFaction: null, if: 'otherwise', kind: 'unit', name: first, quantity: 1, squad: null },
    ] });
  }

  function nextTime() {
    const last = draft.steps[draft.steps.length - 1];
    if (!last) return 0;
    const unit = last.kind === 'unit' ? unitOf(draft.faction, last.name) : null;
    return Math.min(3600, last.at + (unit ? Math.round(unit.buildSeconds ?? 30) * (last.quantity || 1) : 15));
  }

  function add(thing) {
    draft.steps.push({ at: nextTime(), quantity: 1, ...thing });
    renderSteps();
    renderPalette();
  }

  // ---- late-game loop: the steps from "from" on repeat every "every" seconds (BuildValidator.CheckLoop) ----
  const LOOP_DEFAULT_FROM = 20 * 60;
  const LOOP_DEFAULT_EVERY = 3 * 60;
  const looped = step => !!draft.loop && step.at >= draft.loop.from;

  function loopProblem() {
    const loop = draft.loop;
    if (!loop) return null;
    if (loop.every < 30 || loop.every > 900) return 'The loop repeats every 0:30 to 15:00.';
    const body = draft.steps.filter(s => s.at >= loop.from);
    if (body.length === 0) return `Add steps at or after ${clock(loop.from)}: those are the ones that repeat.`;
    const last = body[body.length - 1].at;
    if (last - loop.from >= loop.every) return `The repeated steps (${clock(loop.from)} to ${clock(last)}) must fit in one round of ${clock(loop.every)}.`;
    return null;
  }

  function renderLoop() {
    const loop = draft.loop;
    const clockInput = (key, label) => h('input', { class: 'time', type: 'text', value: clock(loop[key]), 'aria-label': label, onchange: e => {
      const seconds = parseClock(e.target.value);
      if (seconds === null) { e.target.value = clock(loop[key]); return; }
      loop[key] = seconds;
      renderSteps();
    } });
    const problem = loopProblem();
    // replaceChildren turns null into the text "null" (unlike h()), so drop the parts hidden while the loop is off.
    loopEl.replaceChildren(...[
      h('label', { class: 'check' },
        h('input', { type: 'checkbox', checked: !!loop, onchange: e => {
          draft.loop = e.target.checked ? { from: LOOP_DEFAULT_FROM, every: LOOP_DEFAULT_EVERY } : null;
          renderSteps();
        } }),
        ' Late-game loop: repeat the last steps until the match ends'),
      loop ? h('div', { class: 'row' }, 'From', clockInput('from', 'Loop from'), 'every', clockInput('every', 'Loop every'),
        h('span', { class: 'muted' }, `(${draft.steps.filter(looped).length} steps marked ↻)`)) : null,
      loop ? h('p', { class: problem ? 'error' : 'muted' }, problem
        ?? 'Example, from 20:00 every 3:00: a tank at 20:00, “spend munitions on upgrades” at 20:30, “check CP for a call-in” at 21:30. The alarm says them again each round.') : null,
    ].filter(Boolean));
  }

  function renderSteps() {
    draft.steps.sort((a, b) => a.at - b.at);
    renderLoop();
    stepsEl.replaceChildren(...(draft.steps.length === 0
      ? [h('p', { class: 'muted' }, 'Click units, buildings and upgrades on the right to add steps. Each time is when to order the first one.')]
      : draft.steps.map(step => h('div', { class: 'edit-step' + (isValid(step) ? '' : ' invalid') + (looped(step) ? ' in-loop' : ''),
          title: isValid(step) ? (looped(step) ? 'Repeats in the late-game loop' : '') : 'Not available for this faction/battlegroup' },
        h('input', { class: 'time', type: 'text', value: clock(step.at), 'aria-label': 'Time', onchange: e => {
          const seconds = parseClock(e.target.value);
          if (seconds === null) { e.target.value = clock(step.at); return; }
          step.at = seconds;
          renderSteps();
        } }),
        iconFor(step, draft.faction, true),
        step.kind === 'note'
          ? noteInputs(step)
          : h('span', {}, stepLabel(step)),
        step.kind === 'unit'
          ? h('input', { class: 'qty', type: 'number', min: 1, max: 10, value: step.quantity ?? 1, 'aria-label': 'Quantity',
              onchange: e => { step.quantity = Math.max(1, Math.min(10, Number(e.target.value) || 1)); e.target.value = step.quantity; } })
          : h('span'),
        h('button', { class: 'x', title: 'Remove', onclick: () => { draft.steps.splice(draft.steps.indexOf(step), 1); renderSteps(); renderPalette(); } }, '×'),
        step.kind === 'choice' ? choiceBox(step) : null))));
  }

  function tile(thing, icon, name, cost) {
    return h('button', { class: 'tile', onclick: () => add(thing) }, icon, h('span', {}, h('div', { class: 'name' }, name), cost ? h('div', { class: 'cost' }, cost) : null));
  }

  const costText = c => [c.manpower && `${c.manpower} MP`, c.fuel && `${c.fuel} F`, c.munitions && `${c.munitions} M`].filter(Boolean).join(' · ');

  function renderPalette() {
    const data = factionData(draft.faction);
    const tabs = h('div', { class: 'tabs' }, [['units', 'Units'], ['buildings', 'Buildings'], ['upgrades', 'Upgrades'], ['more', 'Text & choices']].map(([key, label]) =>
      h('button', { class: 'chip' + (tab === key ? ' on' : ''), onclick: () => { tab = key; renderPalette(); } }, label)));
    let body;
    if (!data) body = h('p', { class: 'muted' }, 'No catalog for this faction.');
    else if (tab === 'units') {
      const units = availableUnits();
      body = CATEGORIES.map(([category, label]) => {
        const list = units.filter(u => u.category === category);
        return list.length === 0 ? null : [h('h2', {}, label), h('div', { class: 'tiles' },
          list.map(u => tile({ kind: 'unit', name: u.name }, iconFor({ kind: 'unit', name: u.name }, draft.faction, true), u.name,
            [costText(u), u.buildSeconds ? `${Math.round(u.buildSeconds)} s` : ''].filter(Boolean).join(' · '))))];
      });
    } else if (tab === 'more') {
      const text = h('input', { type: 'text', class: 'note-text', maxlength: MAX_NOTE, placeholder: 'e.g. Scout the left flank with the engineers' });
      const addText = () => {
        if (!text.value.trim()) { text.focus(); return; }
        add({ kind: 'note', name: text.value.trim() });
      };
      text.addEventListener('keydown', e => { if (e.key === 'Enter') addText(); });
      body = [
        h('h2', {}, 'Text step'),
        h('p', { class: 'muted' }, 'Anything you want to hear at a moment of the match. The alarm reads it as you write it; once added, you can also give it a Portuguese version for the Portuguese voice.'),
        h('div', { class: 'row' }, text, h('button', { class: 'btn', onclick: addText }, 'Add text')),
        h('h2', {}, 'Choice'),
        h('p', { class: 'muted' }, 'A step that depends on the opponent. Each option has an opponent faction (or any), a condition and what to do: a unit, building, upgrade or your own text. ',
          'The alarm says all the options ("If you see light vehicles, …. Otherwise, …"). When the player sets the opponent on the build page, options for other factions drop out.'),
        h('button', { class: 'btn', onclick: newChoice }, 'Add a choice'),
      ];
    } else if (tab === 'buildings') {
      body = h('div', { class: 'tiles' }, data.buildings.map(b => tile({ kind: 'building', name: b }, iconFor({ kind: 'building', name: b }, draft.faction, true), b)));
    } else {
      // Squad upgrades only for the squads already in the build: the full list would be hundreds.
      const squads = [...new Set(draft.steps.filter(s => s.kind === 'unit').map(s => s.name))]
        .map(name => unitOf(draft.faction, name)).filter(u => u?.upgrades.length);
      body = [h('h2', {}, 'Global upgrades'), h('div', { class: 'tiles' }, data.upgrades.map(u =>
          tile({ kind: 'upgrade', name: u.name }, iconFor({ kind: 'upgrade', name: u.name }, draft.faction, true), u.name,
            [costText(u), u.researchSeconds ? `${Math.round(u.researchSeconds)} s` : ''].filter(Boolean).join(' · ')))),
        h('h2', {}, 'Squad upgrades'),
        squads.length === 0 ? h('p', { class: 'muted' }, 'Add a unit first: its upgrades show up here.') : squads.map(unit => [
          h('div', { class: 'meta' }, unit.name),
          h('div', { class: 'tiles' }, unit.upgrades.map(name => tile({ kind: 'upgrade', name, squad: unit.name }, iconFor({ kind: 'upgrade', name }, draft.faction, true), name)))])];
    }
    paletteEl.replaceChildren(tabs, ...[body].flat(Infinity).filter(Boolean));
  }

  function renderBattlegroup() {
    bgHolder.replaceChildren(battlegroupSelect(draft.faction, draft.battlegroup, v => { draft.battlegroup = v; renderSteps(); renderPalette(); }));
  }

  async function save() {
    errorsEl.replaceChildren();
    // A build of an account shows the account's nickname (the server sets it); only a build from before accounts keeps a typed name.
    const author = byAccount ? me?.nickname ?? '' : draft.author;
    const patch = (draft.patch ?? '').trim();
    if (patch && !PATCH_PATTERN.test(patch)) { errorsEl.replaceChildren(h('p', { class: 'error' }, 'The patch is written like 3.0.4 (or left empty).')); return; }
    const map = (draft.map ?? '').trim().toLowerCase();
    if (map && !MAP_PATTERN.test(map)) { errorsEl.replaceChildren(h('p', { class: 'error' }, 'The map is the game’s scenario name, like ancona_railyard_2p (letters, digits and _).')); return; }
    const body = JSON.stringify({ ...draft, author, mode: draft.mode || null, patch: patch || null, map: map || null, source: (draft.source ?? '').trim() || null, battlegroup: draft.battlegroup || null, vsFaction: draft.vsFaction || null, notes: draft.notes || null });
    try {
      if (id) {
        await api(`/api/builds/${id}`, { method: 'PUT', body, headers: token ? { 'X-Edit-Token': token } : {} });
        forget();
        flash = h('div', { class: 'notice' }, 'Saved.');
        location.hash = `#/b/${id}`;
      } else {
        const result = await api('/api/builds', { method: 'POST', body });
        forget();
        flash = h('div', { class: 'notice' }, h('strong', {}, 'Published. '),
          'It is in your profile: edit or delete it from any device you log in on.');
        location.hash = `#/b/${result.build.id}`;
      }
    } catch (error) {
      errorsEl.replaceChildren(h('p', { class: 'error' }, error.message));
    }
  }

  const textField = (label, key, attrs = {}) => h('label', { class: 'field' + (attrs.wide ? ' wide' : '') }, label,
    h(attrs.multiline ? 'textarea' : 'input', { type: 'text', value: draft[key], maxlength: attrs.max, rows: attrs.multiline ? 3 : null, oninput: e => { draft[key] = e.target.value; } }));

  // Where the build comes from: the author's own (shown as "by <nickname>"), a replay, a player, or anything else.
  // Kept in draft.source as the text the cards show ("From <player>" for a player).
  const sourceKindOf = text => !text ? 'own' : text === SOURCE_REPLAY ? 'replay' : /^From /.test(text) ? 'player' : 'other';
  let sourceKind = sourceKindOf(draft.source);
  const sourceText = h('input', { type: 'text', 'aria-label': 'Source' });
  function showSourceText() {
    const free = sourceKind === 'player' || sourceKind === 'other';
    sourceText.hidden = !free;
    sourceText.maxLength = sourceKind === 'player' ? 75 : 80;
    sourceText.placeholder = sourceKind === 'player' ? 'player name, e.g. a top Wehrmacht player' : 'where it comes from';
    sourceText.value = sourceKind === 'player' ? (draft.source ?? '').replace(/^From /, '') : sourceKind === 'other' ? draft.source ?? '' : '';
  }
  function setSource() {
    const text = sourceText.value.trim();
    draft.source = sourceKind === 'replay' ? SOURCE_REPLAY : sourceKind === 'player' ? (text ? `From ${text}` : '') : sourceKind === 'other' ? text : '';
  }
  sourceText.addEventListener('input', setSource);
  const sourceSelect = h('select', { 'aria-label': 'Source kind', onchange: e => { sourceKind = e.target.value; showSourceText(); setSource(); } },
    [['own', `My own build (shown as “by ${me?.nickname ?? 'you'}”)`], ['replay', SOURCE_REPLAY], ['player', 'From a player…'], ['other', 'Other…']]
      .map(([value, label]) => h('option', { value, selected: value === sourceKind }, label)));
  showSourceText();

  // The maps builds already use, as suggestions (the game's scenario names).
  const mapList = h('datalist', { id: 'map-list' });
  api('/api/builds').then(all => mapList.replaceChildren(...[...new Set(all.map(b => b.map).filter(Boolean))].sort()
    .map(m => h('option', { value: m }, mapName(m))))).catch(() => {});

  renderBattlegroup();
  // A build that just came from a replay says so (once); otherwise a restored draft offers to discard it.
  const imported = !id && !from ? importNotice : null;
  importNotice = null;
  render(showFlash(),
    h('h1', {}, id ? 'Edit build' : source ? 'Customize build' : 'New build'),
    imported,
    restored && !imported ? h('div', { class: 'notice' },
      `Your unsaved changes from ${new Date(restored.savedAt).toLocaleString()} are back. `,
      h('button', { class: 'btn small', onclick: () => { forget(); route(); } }, 'Discard them')) : null,
    !id && !from && !imported ? h('p', { class: 'muted' }, 'Played it already? ', h('a', { href: '#/import' }, 'Import the build from a replay (.rec)'), '.') : null,
    // Any edit (typing, a select, a click on a tile or a button) is kept a moment later.
    h('div', { class: 'editor', oninput: schedulePersist, onchange: schedulePersist, onclick: schedulePersist },
      h('div', {},
        h('div', { class: 'form-grid' },
          textField('Title (the strategy; mode, faction and battlegroup show as tags)', 'title', { max: 80, wide: true }),
          byAccount
            ? h('label', { class: 'field' }, 'Published as', h('span', { class: 'as' }, me?.nickname ?? ''))
            : textField('Your name', 'author', { max: 32 }),
          h('label', { class: 'field' }, 'Mode', h('select', { onchange: e => { draft.mode = e.target.value; } },
            [['', 'Any'], ...MODES.map(m => [m, m])].map(([value, label]) => h('option', { value, selected: (draft.mode ?? '') === value }, label)))),
          h('label', { class: 'field' }, 'Opponent', factionSelect(draft.vsFaction, v => { draft.vsFaction = v; }, { allowAny: true, anyLabel: 'Any' })),
          h('label', { class: 'field' }, 'Faction', factionSelect(draft.faction, v => { draft.faction = v; draft.battlegroup = ''; renderBattlegroup(); renderSteps(); renderPalette(); })),
          h('label', { class: 'field' }, 'Battlegroup', bgHolder),
          h('label', { class: 'field' }, 'Source', sourceSelect, sourceText),
          h('label', { class: 'field' }, 'Map (optional)',
            h('input', { type: 'text', value: draft.map ?? '', maxlength: 60, list: 'map-list', placeholder: 'any map, or e.g. ancona_railyard_2p',
              spellcheck: 'false', autocomplete: 'off', oninput: e => { draft.map = e.target.value; } }),
            mapList),
          h('label', { class: 'field' }, 'Game patch',
            h('input', { type: 'text', value: draft.patch ?? '', maxlength: 12, placeholder: site.currentPatch ?? '3.0.4', inputmode: 'decimal',
              oninput: e => { draft.patch = e.target.value; } }),
            h('span', { class: 'hint' }, site.currentPatch ? `The patch you made it for. Current: ${site.currentPatch}.` : 'The patch you made it for.')),
          textField('Notes (optional)', 'notes', { max: 1000, wide: true, multiline: true })),
        h('h2', {}, 'Steps'), stepsEl, loopEl, errorsEl,
        h('div', { class: 'row' }, h('button', { class: 'btn primary big', onclick: save }, id ? 'Save' : 'Publish'),
          h('a', { class: 'btn', href: id || from ? `#/b/${id ?? from}` : '#/', onclick: e => {
            if (isDirty() && !confirm('Discard your changes to this build?')) { e.preventDefault(); return; }
            forget();
          } }, 'Cancel'))),
      paletteEl));
  renderSteps();
  renderPalette();
}

// ---------- accounts ----------
// The login is an HttpOnly cookie the page never sees; `me` is only what /api/account/me says about it.

let me = null;

async function loadMe() {
  try { me = (await api('/api/account/me')).account; } catch { me = null; }
  renderNav();
}

function renderNav() {
  const nav = document.getElementById('account-nav');
  if (!nav) return;
  nav.replaceChildren(...(me
    ? [h('a', { href: '#/me', class: 'me-link', title: 'Your profile' }, '👤 ', me.nickname)]
    : [h('a', { href: '#/login' }, 'Log in'), h('a', { href: '#/signup' }, 'Sign up')]));
}

const isMine = build => !!(me && build?.ownerUsername && build.ownerUsername.toLowerCase() === me.username.toLowerCase());


/** The builds this browser published before accounts (it keeps their edit tokens) move to the account. */
async function claimLocalBuilds() {
  const builds = Object.entries(tokens()).map(([id, token]) => ({ id, token }));
  if (builds.length === 0) return 0;
  try { return (await api('/api/account/claim', { method: 'POST', body: JSON.stringify({ builds }) })).claimed; } catch { return 0; }
}

/** "1373102" or a pasted coh3stats link (coh3stats.com/players/1373102/frodoeric) → 1373102; '' → null. */
function profileIdFrom(text) {
  const value = (text ?? '').trim();
  if (!value) return null;
  const match = /players\/(\d+)/.exec(value) ?? /^(\d+)$/.exec(value);
  return match ? Number(match[1]) : NaN;
}

const field = (label, input, hint) => h('label', { class: 'field' }, label, input, hint ? h('span', { class: 'hint' }, hint) : null);
const EMAIL_HINT = 'Used only to confirm your account and reset your password. Never shown.';
const PROFILE_HINT = 'Optional. Paste your coh3stats.com player link (coh3stats.com/players/1373102/frodoeric) or just the number.';

function nextPage(params) {
  const next = params.get('next');
  return next && next.startsWith('#/') && !next.startsWith('#/login') && !next.startsWith('#/signup') ? next : '#/me';
}

async function afterLogin(account, params, extra = '') {
  me = account;
  renderNav();
  const claimed = await claimLocalBuilds();
  flash = h('div', { class: 'notice' }, `Welcome, ${me.nickname}!`,
    claimed > 0 ? ` ${claimed} build${claimed === 1 ? '' : 's'} you published from this browser ${claimed === 1 ? 'is' : 'are'} now in your profile.` : '',
    extra ? ` ${extra}` : '');
  location.hash = nextPage(params);
}

/** What to say after an email was given: a confirmation link went to it, or could not (it can be resent from the profile). */
const sentText = (email, sent) => sent
  ? `We sent a link to ${email} to confirm it.`
  : 'The confirmation email could not be sent right now: you can send it again from your profile.';

function loginPage(params) {
  if (me) { location.hash = nextPage(params); return; }
  const username = h('input', { type: 'text', autocomplete: 'username', maxlength: 24, required: true });
  const password = h('input', { type: 'password', autocomplete: 'current-password', maxlength: 128, required: true });
  const status = h('p', { class: 'error', role: 'status' });
  const submit = h('button', { class: 'btn primary', type: 'submit' }, 'Log in');
  const form = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    submit.disabled = true;
    status.textContent = '';
    try {
      const result = await api('/api/account/login', { method: 'POST', body: JSON.stringify({ username: username.value.trim(), password: password.value }) });
      await afterLogin(result.account, params);
    } catch (error) {
      status.textContent = error.message;
      submit.disabled = false;
    }
  } },
    field('Username', username), field('Password', password), status,
    h('div', { class: 'row' }, submit, h('span', { class: 'muted' }, 'No account yet? ',
      h('a', { href: `#/signup${params.get('next') ? `?next=${encodeURIComponent(params.get('next'))}` : ''}` }, 'Sign up'))),
    h('p', { class: 'small' }, h('a', { href: '#/forgot' }, 'Forgot password?')));
  render(showFlash(), h('h1', {}, 'Log in'), form);
  username.focus();
}

function signupPage(params) {
  if (me) { location.hash = nextPage(params); return; }
  const username = h('input', { type: 'text', autocomplete: 'username', maxlength: 24, required: true, placeholder: 'letters, digits, _ . -' });
  const email = h('input', { type: 'email', autocomplete: 'email', maxlength: 254, required: true });
  const password = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true, placeholder: 'at least 8 characters' });
  const repeat = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true });
  const nickname = h('input', { type: 'text', maxlength: 32, required: true, placeholder: 'your name in the game' });
  const profile = h('input', { type: 'text', inputmode: 'url', maxlength: 200, placeholder: 'coh3stats.com/players/1373102/frodoeric' });
  // A pasted coh3stats link also gives the nickname, when it is still empty.
  profile.addEventListener('change', () => {
    const name = /players\/\d+\/([^/?#]+)/.exec(profile.value)?.[1];
    if (name && !nickname.value.trim()) nickname.value = decodeURIComponent(name);
  });
  const status = h('p', { class: 'error', role: 'status' });
  const submit = h('button', { class: 'btn primary', type: 'submit' }, 'Create account');
  const form = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    status.textContent = '';
    if (password.value !== repeat.value) { status.textContent = 'The passwords are not the same.'; return; }
    const profileId = profileIdFrom(profile.value);
    if (Number.isNaN(profileId)) { status.textContent = 'The profile is the number in your coh3stats.com link.'; return; }
    submit.disabled = true;
    try {
      const result = await api('/api/account/register', { method: 'POST', body: JSON.stringify({
        username: username.value.trim(), email: email.value.trim(), password: password.value, nickname: nickname.value.trim(), profileId }) });
      await afterLogin(result.account, params, sentText(result.account.email, result.emailSent));
    } catch (error) {
      status.textContent = error.message;
      submit.disabled = false;
    }
  } },
    field('Username (to log in)', username),
    field('Email', email, EMAIL_HINT),
    field('Password', password),
    field('Password again', repeat),
    field('CoH3 nickname', nickname, 'Shown on your builds. You can change it later.'),
    field('coh3stats profile', profile, PROFILE_HINT),
    status,
    h('div', { class: 'row' }, submit, h('span', { class: 'muted' }, 'Have an account? ',
      h('a', { href: `#/login${params.get('next') ? `?next=${encodeURIComponent(params.get('next'))}` : ''}` }, 'Log in'))),
    h('p', { class: 'muted small' }, 'We keep only your username, email, a salted hash of your password, your nickname and profile number. ',
      'Nothing checks that the CoH3 account is yours: please use your own.'));
  render(showFlash(), h('h1', {}, 'Create an account'),
    h('p', { class: 'muted' }, 'With an account you publish builds, edit them from any device and keep the builds you like in your profile.'),
    form);
  username.focus();
}

function profileHeader(account) {
  return h('div', { class: 'profile-head' },
    h('h1', {}, account.nickname),
    h('div', { class: 'meta' }, `@${account.username}`,
      account.coh3StatsUrl ? [' · ', h('a', { href: account.coh3StatsUrl, rel: 'noopener', target: '_blank' }, `coh3stats profile #${account.profileId}`)] : null));
}

const buildGrid = (builds, empty) => builds.length === 0
  ? h('p', { class: 'muted' }, empty)
  : h('div', { class: 'grid' }, builds.map(b => card(b)));

async function mePage() {
  if (!me) { location.hash = '#/login?next=%23%2Fme'; return; }
  await getCatalog();
  const { builds, saved } = await api('/api/account/builds');

  const nickname = h('input', { type: 'text', maxlength: 32, value: me.nickname, required: true });
  const profile = h('input', { type: 'text', maxlength: 200, value: me.profileId ?? '', placeholder: 'coh3stats.com/players/1373102/frodoeric' });
  const profileStatus = h('p', { role: 'status' });
  const profileForm = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    const profileId = profileIdFrom(profile.value);
    if (Number.isNaN(profileId)) { profileStatus.className = 'error'; profileStatus.textContent = 'The profile is the number in your coh3stats.com link.'; return; }
    try {
      me = (await api('/api/account/me', { method: 'PUT', body: JSON.stringify({ nickname: nickname.value.trim(), profileId }) })).account;
      renderNav();
      flash = h('div', { class: 'notice' }, 'Profile saved.');
      route();
    } catch (error) {
      profileStatus.className = 'error';
      profileStatus.textContent = error.message;
    }
  } }, field('CoH3 nickname', nickname, 'Shown on all your builds.'), field('coh3stats profile', profile, PROFILE_HINT), profileStatus,
    h('div', { class: 'row' }, h('button', { class: 'btn primary', type: 'submit' }, 'Save profile')));

  const current = h('input', { type: 'password', autocomplete: 'current-password', maxlength: 128, required: true });
  const fresh = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true });
  const passwordStatus = h('p', { role: 'status' });
  const passwordForm = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    try {
      await api('/api/account/password', { method: 'PUT', body: JSON.stringify({ current: current.value, new: fresh.value }) });
      current.value = fresh.value = '';
      passwordStatus.className = 'muted';
      passwordStatus.textContent = 'Password changed.';
    } catch (error) {
      passwordStatus.className = 'error';
      passwordStatus.textContent = error.message;
    }
  } }, field('Current password', current), field('New password', fresh), passwordStatus,
    h('div', { class: 'row' }, h('button', { class: 'btn', type: 'submit' }, 'Change password')));

  // The email (private: only shown here): confirmed or not (with "Resend email"), and the form to add or change it.
  const emailInput = h('input', { type: 'email', autocomplete: 'email', maxlength: 254, required: true });
  const emailPassword = h('input', { type: 'password', autocomplete: 'current-password', maxlength: 128, required: true });
  const emailStatus = h('p', { role: 'status' });
  const resend = h('button', { class: 'btn small', type: 'button', onclick: async () => {
    resend.disabled = true;
    try {
      await api('/api/account/resend-verification', { method: 'POST' });
      emailStatus.className = 'muted';
      emailStatus.textContent = `We sent a new link to ${me.email}. It works for 48 hours.`;
    } catch (error) {
      emailStatus.className = 'error';
      emailStatus.textContent = error.message;
      resend.disabled = false;
    }
  } }, 'Resend email');
  const emailState = me.email
    ? h('div', { class: 'email-state' }, h('span', {}, me.email), me.emailVerified
      ? h('span', { class: 'ok', title: 'You can reset your password with it.' }, '✓ confirmed')
      : [h('span', { class: 'pending' }, 'not confirmed'), resend])
    : h('p', { class: 'muted' }, 'No email yet.');
  const emailForm = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    try {
      const before = me.email;
      const result = await api('/api/account/email', { method: 'PUT', body: JSON.stringify({ email: emailInput.value.trim(), password: emailPassword.value }) });
      me = result.account;
      flash = h('div', { class: 'notice' }, me.email === before ? 'This already is your email.' : `Email saved. ${sentText(me.email, result.emailSent)}`);
      route();
    } catch (error) {
      emailStatus.className = 'error';
      emailStatus.textContent = error.message;
    }
  } }, emailState, field(me.email ? 'New email' : 'Email', emailInput, EMAIL_HINT), field('Current password', emailPassword), emailStatus,
    h('div', { class: 'row' }, h('button', { class: 'btn', type: 'submit' }, me.email ? 'Change email' : 'Add email')));
  const noEmail = me.email ? null : h('div', { class: 'notice' }, 'Add an email so you can recover your password. ',
    h('button', { class: 'btn small', type: 'button', onclick: () => { emailInput.scrollIntoView({ block: 'center' }); emailInput.focus(); } }, 'Add email'));

  const logout = h('button', { class: 'btn', onclick: async () => {
    await api('/api/account/logout', { method: 'POST' }).catch(() => {});
    me = null;
    renderNav();
    location.hash = '#/';
  } }, 'Log out');

  render(showFlash(), noEmail, profileHeader(me),
    h('div', { class: 'row' }, h('a', { class: 'btn primary', href: '#/new' }, 'New build'),
      h('a', { class: 'btn', href: '#/import' }, 'Import from a replay'),
      h('a', { class: 'btn', href: `#/u/${encodeURIComponent(me.username)}` }, 'Public profile'), h('span', { class: 'spacer' }), logout),
    h('h2', {}, `Your builds (${builds.length})`), buildGrid(builds, 'You have not published a build yet.'),
    h('h2', {}, `Saved builds (${saved.length})`), buildGrid(saved, 'Press ☆ Save on a build to keep it here.'),
    h('div', { class: 'settings' },
      h('section', {}, h('h2', {}, 'Profile'), profileForm),
      h('section', {}, h('h2', {}, 'Email'), emailForm),
      h('section', {}, h('h2', {}, 'Password'), passwordForm)));
}

/** "Forgot password?": the answer is always the same, so it never tells whether the email has an account. */
function forgotPage() {
  const email = h('input', { type: 'email', autocomplete: 'email', maxlength: 254, required: true });
  const status = h('p', { role: 'status' });
  const submit = h('button', { class: 'btn primary', type: 'submit' }, 'Send me a link');
  const form = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    submit.disabled = true;
    status.className = 'muted';
    status.textContent = 'Sending…';
    try {
      const result = await api('/api/account/forgot', { method: 'POST', body: JSON.stringify({ email: email.value.trim() }) });
      render(h('h1', {}, 'Check your email'), h('p', {}, result.message),
        h('p', { class: 'muted' }, 'The link works for 1 hour. Nothing arrived? Look in the spam folder. Accounts without a confirmed email cannot be recovered by email: use the contact form.'),
        h('div', { class: 'row' }, h('a', { class: 'btn', href: '#/login' }, 'Back to log in'), h('a', { class: 'btn', href: '#/contact' }, 'Contact')));
    } catch (error) {
      status.className = 'error';
      status.textContent = error.message;
      submit.disabled = false;
    }
  } }, field('Email', email, 'The email of your account. A link to choose a new password goes there if it is confirmed.'), status,
    h('div', { class: 'row' }, submit, h('a', { href: '#/login' }, 'Back to log in')));
  render(h('h1', {}, 'Forgot password'), form);
  email.focus();
}

/** The link from the reset email: a new password, twice. Every session of the account ends; then the player logs in. */
function resetPage(params) {
  const token = takeToken(params, 'reset');
  if (!token) {
    render(h('h1', {}, 'Reset password'), h('p', { class: 'error' }, 'This link has no token. Open the link from the email again, or ask for a new one.'),
      h('a', { class: 'btn', href: '#/forgot' }, 'Ask for a new link'));
    return;
  }
  const password = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true, placeholder: 'at least 8 characters' });
  const repeat = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true });
  const status = h('p', { class: 'error', role: 'status' });
  const submit = h('button', { class: 'btn primary', type: 'submit' }, 'Set new password');
  const form = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    status.textContent = '';
    if (password.value !== repeat.value) { status.textContent = 'The passwords are not the same.'; return; }
    submit.disabled = true;
    try {
      await api('/api/account/reset', { method: 'POST', body: JSON.stringify({ token, password: password.value }) });
      // Logged out everywhere, this browser too.
      me = null;
      renderNav();
      render(h('h1', {}, 'Password changed'),
        h('p', {}, 'Your new password is set and you were logged out on every device. Log in with the new password.'),
        h('a', { class: 'btn primary', href: '#/login' }, 'Log in'));
    } catch (error) {
      status.textContent = error.message;
      submit.disabled = false;
    }
  } }, field('New password', password), field('New password again', repeat), status, h('div', { class: 'row' }, submit));
  render(h('h1', {}, 'Choose a new password'), form);
  password.focus();
}

/** The token of a link from an email (#/verify?token=…), taken out of the address bar so it stays out of the history. */
function takeToken(params, page) {
  const token = params.get('token') ?? '';
  if (token) history.replaceState(null, '', `#/${page}`);
  return token;
}

/** The link from the confirmation email: it confirms the email (no login needed: it may be opened on another device). */
async function verifyPage(params) {
  const token = takeToken(params, 'verify');
  render(h('h1', {}, 'Confirming your email…'));
  try {
    if (!token) throw new Error('This link has no token. Open the link from the email again.');
    await api('/api/account/verify', { method: 'POST', body: JSON.stringify({ token }) });
    if (me) await loadMe();
    render(h('h1', {}, 'Email confirmed'),
      h('p', {}, 'Thanks! You can now reset your password with this email if you ever forget it.'),
      h('div', { class: 'row' }, me ? h('a', { class: 'btn primary', href: '#/me' }, 'Your profile') : h('a', { class: 'btn primary', href: '#/login' }, 'Log in'),
        h('a', { class: 'btn', href: '#/' }, 'Back to the builds')));
  } catch (error) {
    render(h('h1', {}, 'The email was not confirmed'), h('p', { class: 'error' }, error.message),
      h('div', { class: 'row' }, h('a', { class: 'btn', href: me ? '#/me' : '#/login' }, me ? 'Your profile' : 'Log in')));
  }
}

async function userPage(username) {
  await getCatalog();
  const { account, builds } = await api(`/api/users/${encodeURIComponent(username)}`);
  render(profileHeader(account),
    h('h2', {}, `Builds (${builds.length})`), buildGrid(builds, `${account.nickname} has not published a build yet.`));
}

// ---------- import a build from a replay ----------
// The player uploads a .rec; the server reads every player's build order (nothing is kept) and the page opens the chosen
// one in the editor, where it is checked, edited and published like any other build.

let importNotice = null; // what the editor says about a build that just came from a replay

const KIND_LABEL = { unit: 'Unit', building: 'Build', upgrade: 'Research', battlegroup: 'Battlegroup', unlock: 'Unlock', ability: 'Ability' };

async function importPage() {
  if (!me) { location.hash = '#/login?next=%23%2Fimport'; return; }
  await getCatalog();
  const results = h('div', { class: 'import-results' });
  const status = h('p', { role: 'status' });
  const input = h('input', { type: 'file', accept: '.rec', onchange: () => read(input.files[0]) });

  async function read(file) {
    results.replaceChildren();
    if (!file) return;
    if (!file.name.toLowerCase().endsWith('.rec')) { status.className = 'error'; status.textContent = 'Pick a .rec file (a Company of Heroes 3 replay).'; return; }
    status.className = 'muted';
    status.textContent = `Reading ${file.name}…`;
    try {
      const replay = await api('/api/import/replay', { method: 'POST', body: file, headers: { 'Content-Type': 'application/octet-stream' } });
      status.textContent = `${replay.map} · ${replay.mode} · ${clock(replay.durationSeconds)}: pick a player to open their build in the editor.`;
      results.replaceChildren(...replay.players.map(player => playerCard(replay, player)));
    } catch (error) {
      status.className = 'error';
      status.textContent = error.message;
    }
  }

  function playerCard(replay, player) {
    const faction = FACTION_LABEL[player.faction] ?? player.faction;
    const opponents = replay.players.filter(p => p.team !== player.team);
    const use = () => {
      const draft = {
        title: `${player.name} · ${faction}${player.battlegroup ? ` ${player.battlegroup}` : ''} on ${replay.map}`.slice(0, 80),
        author: me.nickname, faction: player.faction, battlegroup: player.battlegroup ?? '',
        // The replay's mode when it is a regular one (an uneven "2v1" leaves it for any mode).
        mode: MODES.includes(replay.mode) ? replay.mode : '',
        // The replay does not say its patch; a replay being imported is almost always from the current one.
        patch: site.currentPatch ?? '',
        source: SOURCE_REPLAY,
        map: MAP_PATTERN.test(replay.map ?? '') ? replay.map : '',
        // A 1v1: the build is against that faction.
        vsFaction: opponents.length === 1 ? opponents[0].faction : '',
        notes: `Imported from a replay on ${replay.map} (${replay.mode}, ${clock(replay.durationSeconds)}).`,
        steps: player.steps, loop: null,
      };
      saveDraft('new', draft);
      importNotice = h('div', { class: 'notice' }, h('strong', {}, `${player.name}'s build is in the editor. `),
        'Times are when each first unit was ordered. Check the steps (anything this faction or battlegroup does not have is marked), then publish.',
        player.truncated ? ` The match had more steps than a build holds (${player.steps.length} kept).` : '');
      location.hash = '#/new';
    };
    return h('div', { class: 'import-player' },
      h('div', { class: 'card-head' },
        h('div', { class: 'title' }, player.name),
        h('span', { class: 'meta' }, `Team ${player.team} · ${faction}${player.battlegroup ? ` · ${player.battlegroup}` : ''}`)),
      h('div', { class: 'strip' }, player.steps.slice(0, 16).map(s => iconFor(s, player.faction, true))),
      h('div', { class: 'row' },
        h('button', { class: 'btn primary', onclick: use, disabled: player.steps.length === 0 }, 'Use this build'),
        h('span', { class: 'muted' }, `${player.steps.length} steps · ${player.timeline.length} orders in the match`)),
      h('details', {},
        h('summary', {}, 'Full build order'),
        h('ol', { class: 'timeline' }, player.timeline.map(e => h('li', { class: `ev ${e.kind}` },
          h('span', { class: 'time' }, clock(e.at)), h('span', { class: 'kind' }, KIND_LABEL[e.kind] ?? e.kind), h('span', {}, e.name))))));
  }

  render(h('h1', {}, 'Import a build from a replay'),
    h('p', { class: 'muted' }, 'Pick a replay (.rec) and the page reads every player’s build order: what they ordered and when. Open one in the editor, adjust it and publish it to your profile.'),
    h('p', { class: 'muted small' }, 'Your own replays are in Documents\\My Games\\Company of Heroes 3\\playback. The file is read and deleted right away; nothing from it is kept.'),
    h('label', { class: 'field file' }, 'Replay file', input), status, results);
}

// ---------- contact ----------

const CONTACT_KINDS = [['suggestion', 'Suggestion or build idea'], ['problem', 'Something is wrong'], ['other', 'Something else']];
let contactAnswer = null; // whether the message just sent left a contact (null: page opened directly)

function contactSentPage() {
  render(h('h1', {}, 'Thanks!'),
    h('p', {}, 'Your message was sent. ',
      contactAnswer === true ? 'I will answer at the contact you left.'
        : contactAnswer === false ? 'You left no contact, so I cannot answer, but I will read it.' : ''),
    h('a', { class: 'btn', href: '#/' }, 'Back to the builds'));
  contactAnswer = null;
}

function contactPage() {
  const kind = h('select', {}, CONTACT_KINDS.map(([value, label]) => h('option', { value }, label)));
  const message = h('textarea', { rows: 7, maxlength: 2000, required: true, placeholder: 'What would you like to tell me?' });
  const contact = h('input', { type: 'text', maxlength: 120, placeholder: 'Email, Discord or Steam name (optional)' });
  // Hidden from people (and from screen readers); bots fill every field and are ignored.
  const website = h('input', { type: 'text', name: 'website', tabindex: '-1', autocomplete: 'off', 'aria-hidden': 'true' });
  const count = h('span', { class: 'muted' }, '0 / 2000');
  const status = h('p', { class: 'muted', role: 'status' });
  const send = h('button', { class: 'btn primary', type: 'submit' }, 'Send');
  message.addEventListener('input', () => { count.textContent = `${message.value.length} / 2000`; });

  const form = h('form', {
    class: 'contact', onsubmit: async e => {
      e.preventDefault();
      if (message.value.trim().length < 10) {
        status.className = 'error';
        status.textContent = 'Write at least 10 characters.';
        return;
      }
      send.disabled = true;
      status.className = 'muted';
      status.textContent = 'Sending…';
      try {
        await api('/api/contact', {
          method: 'POST',
          body: JSON.stringify({ kind: kind.value, message: message.value, contact: contact.value, website: website.value }),
        });
        // Its own address, so the footer's Contact link (#/contact) opens a fresh form again.
        contactAnswer = contact.value.trim() !== '';
        location.hash = '#/contact/sent';
      } catch (error) {
        send.disabled = false;
        status.className = 'error';
        status.textContent = error.status === 429 ? 'Too many messages from this network. Try again in an hour.' : error.message;
      }
    },
  },
    h('label', { class: 'field' }, 'About', kind),
    h('label', { class: 'field' }, 'Message', message, count),
    h('label', { class: 'field' }, 'How to answer you', contact),
    h('label', { class: 'trap', 'aria-hidden': 'true' }, 'Website', website),
    h('p', { class: 'muted small' }, 'Only the site owner reads messages. What you write and the contact you leave are kept only to read and answer it; leave the contact empty to stay anonymous. Your address is not stored.'),
    h('div', { class: 'actions' }, send, h('a', { class: 'btn', href: '#/' }, 'Cancel')),
    status);

  render(h('h1', {}, 'Contact'),
    h('p', { class: 'muted' }, 'Ideas for builds, something broken, or anything about the site.'),
    form);
  message.focus();
}

// ---------- routing ----------

async function route() {
  // Leaving the editor by a link keeps its draft (Cancel and Save already dropped it).
  activeEditor?.persist();
  activeEditor = null;
  onVoicePrefs = null;
  alarm?.stop();
  alarm = null;
  const [path, query] = location.hash.replace(/^#/, '').split('?');
  const params = new URLSearchParams(query ?? '');
  const parts = (path || '/').split('/').filter(Boolean);
  try {
    if (parts[0] === 'b' && parts[1]) await buildPage(parts[1]);
    else if (parts[0] === 'contact') parts[1] === 'sent' ? contactSentPage() : contactPage();
    else if (parts[0] === 'login') loginPage(params);
    else if (parts[0] === 'signup') signupPage(params);
    else if (parts[0] === 'me') await mePage();
    else if (parts[0] === 'verify') await verifyPage(params);
    else if (parts[0] === 'forgot') forgotPage();
    else if (parts[0] === 'reset') resetPage(params);
    else if (parts[0] === 'import') await importPage();
    else if (parts[0] === 'u' && parts[1]) await userPage(decodeURIComponent(parts[1]));
    else if (parts[0] === 'new') await editorPage({ from: params.get('from') });
    else if (parts[0] === 'edit' && parts[1]) {
      // Old edit links carried a token: it is no longer accepted here, only dropped from the address bar.
      if (params.has('token')) history.replaceState(null, '', `#/edit/${parts[1]}`);
      await editorPage({ id: parts[1] });
    } else await listPage();
  } catch (error) {
    app.replaceChildren(h('p', { class: 'error' }, error.status === 404 ? 'This page does not exist (or was deleted).' : error.message),
      h('a', { href: '#/' }, 'Back to the builds'));
  }
  window.scrollTo(0, 0);
}

window.addEventListener('hashchange', () => {
  // The back/forward buttons (links already asked on the click): "no" puts the build page's address back.
  if (alarm?.running && !leaveConfirmed && !confirm(LEAVE_ALARM)) {
    history.pushState(null, '', shownHash || '#/');
    return;
  }
  leaveConfirmed = false;
  shownHash = location.hash;
  keepScreenOn(false);
  route();
});
// Voices load asynchronously in some browsers; asking early warms the list up.
speechSynthesis.getVoices();
/** The site's settings, once (the current patch); without them builds simply show no "outdated" flag. */
async function loadSite() {
  try { site = { ...site, ...(await api('/api/site')) }; } catch { }
}
// Who is logged in first: the editor and the build page depend on it.
Promise.all([loadMe(), loadSite()]).finally(route);
