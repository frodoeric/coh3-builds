// CoH3 Build Alarm: browse builds, play one with the voice alarm, customize and share.
// Everything visitors write is put on the page as text (textContent), never as HTML.
import { BuildAlarm, onePerUnit, resolveChoices, expandLoop, voicesFor, clock } from './alarm.js';
import { t, tn, initLanguage, chooseLanguage, translatePage, voiceOf, LANGUAGES, language as uiLanguage } from './i18n.js';

// The page's language first: every text below is drawn in it (i18n.js).
await initLanguage();

const FACTIONS = [['AfrikaKorps', 'DAK'], ['Wehrmacht', 'Wehrmacht'], ['Americans', t('Americans')], ['British', t('British')]];
const FACTION_LABEL = Object.fromEntries(FACTIONS);
/** The game modes a build can be made for (BuildValidator.Modes); a build without one is for any mode. */
const MODES = ['1v1', '2v2', '3v3', '4v4'];
const CATEGORIES = [['infantry', t('Infantry')], ['team_weapons', t('Support weapons')], ['vehicles', t('Vehicles')]];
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
    // The server's fixed messages are in the translations too; one with a value in it ("Step at 1:30: ...") stays English.
    const error = new Error(body?.errors?.map(e => t(e)).join(' ') ?? (body?.detail ? t(body.detail) : t('Request failed ({status}).', { status: response.status })));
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
// so their language is dropped once. A visitor who never picked a voice language hears the site's language.
const PREFS_KEY = 'coh3-build-prefs';
const PREFS_VERSION = 2;
const defaultPrefs = { language: voiceOf(uiLanguage), voices: {}, volume: 100, lead: 10, author: '', mode: '', faction: '', battlegroup: '', vs: '', sort: 'top',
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
    h('option', { value: '', selected: !voiceName }, voices[0] ? t('Best: {name}', { name: voices[0].name }) : t('Browser default')),
    ...voices.map(v => h('option', { value: v.name, selected: v.name === voiceName }, v.name)));
  // Only neural voices (Edge's "Natural") and Google's (Chrome) sound natural; the Windows desktop ones are robotic.
  // A language without any voice in this browser (common for Korean or Japanese on a desktop) would say nothing.
  if (hint) hint.textContent = voices.length === 0
    ? t('This browser has no voice for this language. Add one in your system’s speech settings, or open this page in Microsoft Edge or Google Chrome.')
    : voices.some(v => /natural|online|neural|google/i.test(v.name)) ? ''
    : t('For a more natural voice, open this page in Microsoft Edge (its “Natural” voices) or Google Chrome.');
  return voiceName;
}

// Each language in its own name; the value is the voice language (a saved "en-US" or "pt-BR" still matches).
const languageOptions = language => LANGUAGES
  .map(l => h('option', { value: l.voice, selected: l.voice === language, lang: l.html }, l.name));

/** The open build page's hook: the header panel changed the language, voice or volume. */
let onVoicePrefs = null;
let voicePanel = null;

/** The header's "Test voice": language, voice and volume, and a Play button, to check the sound before a match. */
function renderVoicePanel() {
  const settings = voiceSettings();
  const changed = () => { onVoicePrefs?.(); };
  const voiceSelect = h('select', { 'aria-label': t('Voice'), onchange: e => {
    savePrefs({ voices: { ...prefs().voices, [settings.language]: e.target.value } });
    changed();
  } });
  const hint = h('p', { class: 'muted small' });
  fillVoiceSelect(voiceSelect, hint, settings.language, settings.voiceName);
  const percent = h('span', { class: 'volume-value' }, `${Math.round(settings.volume * 100)}%`);
  voicePanel.replaceChildren(
    h('div', { class: 'voice-panel-head' }, h('strong', {}, t('Check the alarm’s sound')),
      h('button', { class: 'x', title: t('Close'), 'aria-label': t('Close'), onclick: closeVoicePanel }, '×')),
    h('label', { class: 'field' }, t('Voice language'), h('select', { onchange: e => { savePrefs({ language: e.target.value }); changed(); renderVoicePanel(); } },
      languageOptions(settings.language))),
    h('label', { class: 'field' }, t('Voice'), voiceSelect), hint,
    h('label', { class: 'field' }, h('span', {}, t('Volume'), ' ', percent),
      h('input', { type: 'range', min: 0, max: 100, step: 5, value: Math.round(settings.volume * 100), 'aria-label': t('Volume'),
        oninput: e => { percent.textContent = `${e.target.value}%`; savePrefs({ volume: Number(e.target.value) }); changed(); } })),
    h('div', { class: 'row' }, h('button', { class: 'btn primary', onclick: () => playSample(voiceSettings()) }, t('▶ Play')),
      h('span', { class: 'muted small' }, t('A sample warning and the two beeps.'))));
}

const refillVoicePanel = () => { if (voicePanel) renderVoicePanel(); };

function openVoicePanel() {
  const button = document.getElementById('voice-test');
  voicePanel = h('div', { id: 'voice-panel', class: 'voice-panel', role: 'dialog', 'aria-label': t('Check the alarm’s sound') });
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
const LEAVE_ALARM = t('The alarm is running. Leave this page? The alarm will stop.');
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

// ---------- floating window ----------
// A small always-on-top window with the clock and the next step, over the game (like Chrome's Live Caption): the
// Document Picture-in-Picture API, Chromium on a computer only. It opens only on a click, the site cannot place it, and it
// shows over a borderless or windowed game but not over exclusive fullscreen. A closed one needs another click to come
// back, so it stays open and lights up each step the voice says instead of popping up. The build page describes it with
// a checkbox, on by default (prefs.float; owner's request, 08/12/2026): pressing Start opens it (Start is the click).
const canFloat = () => 'documentPictureInPicture' in window && !onPhone();
let floating = null; // the open window: { win, update(), said(text) }

/** Opens the window (call it on a click) with the page's style sheets; onClose runs when it closes, however it closes. */
async function openFloatingWindow(onClose) {
  const win = await window.documentPictureInPicture.requestWindow({ width: 320, height: 140 });
  const doc = win.document;
  // The CSP allows only the site's own style sheets (no <style>), so the page's are linked again, as MDN does for linked ones.
  for (const sheet of document.styleSheets) {
    if (!sheet.href) continue;
    const link = doc.createElement('link');
    link.rel = 'stylesheet';
    link.href = sheet.href;
    doc.head.append(link);
  }
  doc.documentElement.lang = document.documentElement.lang;
  doc.title = t('Floating window');
  doc.body.className = 'pip';
  win.addEventListener('pagehide', onClose, { once: true });
  return win;
}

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
      app.replaceChildren(h('p', { class: 'muted' }, t('Loading unit data… (the first run downloads the game data, this can take a minute)')));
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
  if (thing.kind === 'choice') return h('span', { class: 'icon choice' + size, title: t('Choice: depends on what the opponent does') }, 'if');
  if (thing.kind === 'note') return h('span', { class: 'icon note' + size, title: t('Text step') }, '✎');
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
  return h('div', { class: 'incomplete', title: t('These steps name a unit, building or upgrade the current game data does not have for this faction or battlegroup (a patch may have renamed it).') },
    '⚠ ' + tn(count, '{n} step without an identified unit', '{n} steps without an identified unit'));
}

function signalText(id) { return t((catalog?.signals?.[id] ?? [id])[0]); }

function thingLabel(thing) {
  if (thing.kind === 'note') return `“${thing.name}”`;
  if (thing.kind === 'building') return t('Build {name}', { name: thing.name });
  if (thing.kind === 'upgrade' && thing.squad) return t('Equip {squad} with {name}', { squad: thing.squad, name: thing.name });
  if (thing.kind === 'upgrade') return t('Research {name}', { name: thing.name });
  return (thing.quantity ?? 1) > 1 ? `${thing.quantity}× ${thing.name}` : thing.name;
}

function stepLabel(step) {
  if (step.kind !== 'choice') return thingLabel(step);
  return t('Choose:') + ' ' + step.options.map(o =>
    `${o.vsFaction ? `${t('vs {faction}', { faction: FACTION_LABEL[o.vsFaction] ?? o.vsFaction })}, ` : ''}${signalText(o.if)} → ${thingLabel(o)}`).join('; ');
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
    ? tag(`${build.patch} · ${t('possibly outdated')}`, 'outdated', t('Made for an older patch: a balance change may have changed this build.'))
    : tag(build.patch, 'patch', t('Made for patch {patch}', { patch: build.patch }));
}

/** Base builds: made by the site from public top-player replays (alarm-builds/). */
const officialBadge = build => build.isBase
  ? h('span', { class: 'badge-base', title: t('Made by coh3builds from public top-player replays and kept up to date with patches.') }, t('Official'))
  : null;

// Stored in the build as written here (English); shown translated (sourceLabel).
const SOURCE_REPLAY = 'Imported from a replay';
const sourceLabel = source => source === SOURCE_REPLAY ? t(SOURCE_REPLAY)
  : /^From /.test(source) ? t('From {name}', { name: source.slice(5) }) : source;

/** Where a build comes from: its source when it has one, and "by <nickname>" (to the profile) for an account's build. */
function byline(build, linked = true) {
  const author = build.ownerUsername && linked ? h('a', { href: `#/u/${encodeURIComponent(build.ownerUsername)}` }, build.author) : build.author;
  if (!build.source) return [t('by'), ' ', author];
  return [h('span', { class: 'source' }, sourceLabel(build.source)), build.ownerUsername ? [' · ', t('by'), ' ', author] : null];
}

/** "▶ used 12×": how many players started its alarm (once a day each); nothing at 0. */
const usesText = build => build.uses > 0
  ? h('span', { class: 'uses', title: t('How many times players started this build’s alarm (once a day each)') }, ` · ▶ ${t('used {n}×', { n: build.uses })}`)
  : null;

/** "👁 34 views": how many visitors opened its page (once a day each); nothing at 0. */
const viewsText = build => build.views > 0
  ? h('span', { class: 'uses', title: t('How many times players opened this build (once a day each)') },
      ` · 👁 ${tn(build.views, '{n} view', '{n} views')}`)
  : null;

/** "💬 3": how many comments everyone sees under it; nothing at 0. */
const commentsText = build => build.comments > 0
  ? h('span', { class: 'uses', title: tn(build.comments, '{n} comment', '{n} comments') }, ` · 💬 ${build.comments}`)
  : null;

/** Small chips with what a build is for (mode, faction, battlegroup, opponent), so the title only names the strategy. */
function buildTags(build) {
  return h('div', { class: 'tags' },
    tag(build.mode ?? t('any mode'), build.mode ? 'mode' : 'any', build.mode ? t('Made for {what}', { what: build.mode }) : t('For any mode')),
    tag(FACTION_LABEL[build.faction] ?? build.faction, 'faction'),
    tag(build.battlegroup ?? t('any battlegroup'), build.battlegroup ? '' : 'any'),
    tag(build.vsFaction ? t('vs {faction}', { faction: FACTION_LABEL[build.vsFaction] ?? build.vsFaction }) : t('vs any'), build.vsFaction ? '' : 'any'),
    patchTag(build),
    build.map ? tag(mapName(build.map), 'map', t('Made for {what}', { what: build.map })) : null,
    build.loop ? tag(`↻ ${t('loop from {time}', { time: clock(build.loop.from) })}`, 'any', loopText(build.loop)) : null);
}

/** "From 20:00, the steps marked ↻ repeat every 3:00 until 60:00 or Stop." */
function loopText(loop) {
  return t('From {from}, the steps marked ↻ repeat every {every} until 60:00 or Stop.', { from: clock(loop.from), every: clock(loop.every) });
}

function factionSelect(value, onChange, { allowAny = false, anyLabel = t('Any') } = {}) {
  return h('select', { onchange: e => onChange(e.target.value) },
    allowAny ? h('option', { value: '' }, anyLabel) : null,
    FACTIONS.map(([id, label]) => h('option', { value: id, selected: id === value }, label)));
}

function battlegroupSelect(faction, value, onChange) {
  const groups = factionData(faction)?.battlegroups ?? [];
  return h('select', { onchange: e => onChange(e.target.value), disabled: !faction },
    h('option', { value: '' }, t('Any / none')),
    groups.map(b => h('option', { value: b.name, selected: b.name === value }, b.name)));
}

// A phone (touch screen, small) gets a word that its screen stays on.
const onPhone = () => matchMedia('(pointer: coarse)').matches && Math.min(screen.width, screen.height) < 768;

function phoneTip() {
  return onPhone() && 'wakeLock' in navigator ? h('p', { class: 'muted small' }, t('Your screen stays on while the alarm runs.')) : null;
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
  const search = h('input', { type: 'search', class: 'search', value: filters.q, placeholder: t('Search title, author, units, notes…'),
    'aria-label': t('Search builds'), oninput: e => {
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
    count.textContent = loaded.length ? t('{shown} of {total}', { shown: builds.length, total: loaded.length }) : '';
    const empty = me && filters.scope === 'saved' && loaded.length === 0 ? [t('Press ☆ Save on a build to keep it here.')]
      : me && filters.scope === 'mine' && loaded.length === 0 ? [t('You have not published a build yet.'), ' ', h('a', { href: '#/new' }, t('Create one'))]
      : [t('No builds for these filters yet.'), ' ', h('a', { href: '#/new' }, t('Create one'))];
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
        h('label', { class: 'field mode-filter' }, t('Mode'), chips([['', t('Any')], ...MODES.map(m => [m, m])], filters.mode, change('mode'))),
        h('label', { class: 'field search-field' }, h('span', {}, t('Search'), ' ', count), search),
        me ? h('label', { class: 'field' }, t('Show'), chips([['all', t('All builds')], ['mine', t('My builds')], ['saved', t('Saved')]], filters.scope, change('scope'))) : null),
      h('div', { class: 'filter-rest' },
        h('label', { class: 'field' }, t('Your faction'), chips([['', t('All')], ...FACTIONS], filters.faction ?? '', change('faction'))),
        h('label', { class: 'field' }, t('Battlegroup'), battlegroupSelect(filters.faction, filters.battlegroup, change('battlegroup'))),
        h('label', { class: 'field' }, t('Opponent'), factionSelect(filters.vs, change('vs'), { allowAny: true })),
        h('label', { class: 'field' }, t('Patch'), h('select', { onchange: e => change('patch', false)(e.target.value) },
          h('option', { value: '' }, t('Any')),
          patches.map(v => h('option', { value: v, selected: v === filters.patch }, v === site.currentPatch ? t('{patch} (current)', { patch: v }) : v)))),
        // Only when some build names a map: a list with "Any" alone says nothing.
        maps.length ? h('label', { class: 'field' }, t('Map'), h('select', { onchange: e => change('map', false)(e.target.value) },
          h('option', { value: '' }, t('Any')),
          maps.map(v => h('option', { value: v, selected: v === filters.map }, mapName(v))))) : null,
        h('label', { class: 'field' }, t('Order'), chips([['top', t('Most liked')], ['used', t('Most used')], ['new', t('Newest')]], filters.sort, change('sort')))));
  }

  renderFilters();
  render(showFlash(), h('h1', {}, t('Build orders')),
    h('p', { class: 'muted' }, t('Pick a build and press Start when the match begins: the page reads each step aloud a few seconds early.')),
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
      isTop ? h('span', { class: 'badge-top' }, t('★ Top')) : null,
      h('span', { class: 'likes' + (build.likes > 0 ? ' some' : ''), title: tn(build.likes, '{n} like', '{n} likes') }, `♥ ${build.likes}`)),
    buildTags(build),
    h('div', { class: 'meta' }, byline(build), usesText(build), viewsText(build), commentsText(build)),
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
    opponent: build.vsFaction ?? '', follow: p.follow ?? true, float: p.float ?? true, loop: p.loop ?? true };

  const clockEl = h('div', { class: 'clock' }, '0:00');
  const nextEl = h('div', { class: 'next-line muted' }, t('Press Start when the match begins.'));
  const delayEl = h('div', { class: 'delay' });
  const stepsEl = h('ol', { class: 'steps' });
  const loopNote = build.loop ? h('p', { class: 'loop-note' }, '↻ ', loopText(build.loop)) : null;
  // The first Start of this page load tells the site the build was used (it counts once a day per visitor).
  let useSent = false;
  const usesEl = h('span');
  const showUses = () => usesEl.replaceChildren(...[usesText(build), viewsText(build)].filter(Boolean));
  showUses();
  // Opening the page is a view (counted once a day per visitor); the count shown includes this one.
  api(`/api/builds/${build.id}/view`, { method: 'POST', headers: { 'X-Visitor': visitorId() } })
    .then(result => { if (result) { build.views = result.views; showUses(); } })
    .catch(() => {});
  const startBtn = h('button', { class: 'btn primary big', onclick: () => {
    // Start is the click the floating window needs: with the box ticked it opens here, before anything else.
    if (!alarm.running && settings.float && canFloat() && !floating) openFloat();
    if (!alarm.running && !useSent) {
      useSent = true;
      api(`/api/builds/${build.id}/use`, { method: 'POST', headers: { 'X-Visitor': visitorId() } })
        .then(result => { if (result) { build.uses = result.uses; showUses(); } })
        .catch(() => {});
    }
    if (alarm.running) alarm.stop(); else alarm.start();
    keepScreenOn(alarm.running);
  } }, t('Start'));
  let rows = [];
  let followed = null; // the row the page last scrolled to

  const inLoop = step => !!build.loop && step.at >= build.loop.from;
  // Steps the current catalog does not know, by their index in the build (step.src after expandLoop).
  const unknown = unknownSteps(build);
  const keyOf = step => `${step.src}:${step.part}`;

  // The loop's later rounds play only with "Repeat the loop" ticked (settings.loop, on by default; owner's request,
  // 12/12/2026). Off, the steps marked ↻ play once, like the rest of the build.
  function alarmSteps() {
    return onePerUnit(expandLoop(resolveChoices(build.steps, settings.opponent || null), settings.loop ? build.loop : null),
      name => unitOf(build.faction, name)?.buildSeconds ?? null);
  }

  function setupAlarm() {
    alarm?.stop();
    const steps = alarmSteps();
    alarm = new BuildAlarm({ steps, signals: catalog.signals, language: settings.language, voiceName: settings.voiceName, volume: settings.volume,
      leadSeconds: settings.lead, onChange: update, onSay: (_, text) => floating?.said(text) });
    showRows(steps);
  }

  // The loop turned on or off: a running alarm keeps its clock and goes on with the new steps.
  function setLoop(on) {
    settings.loop = on;
    savePrefs({ loop: on });
    if (!alarm?.running) { setupAlarm(); return; }
    alarm.setSteps(alarmSteps());
    showRows(alarm.steps);
  }

  function showRows(steps) {
    followed = null;
    stepsEl.classList.toggle('loop-off', !!build.loop && !settings.loop);
    loopNote?.replaceChildren('↻ ', settings.loop ? loopText(build.loop) : t('Loop off: the steps marked ↻ play once.'));
    // One row per unit of the first time through; the loop's later rounds light up the same rows.
    rows = steps.filter(step => step.round === 0).map(step => ({
      step,
      // While the alarm plays, a click (or Enter) on a step moves the timer to it: the player says where the match is.
      el: h('li', { class: 'step' + (inLoop(step) ? ' in-loop' : '') + (unknown.has(step.src) ? ' unknown' : ''),
          onclick: () => jumpTo(step),
          onkeydown: e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); jumpTo(step); } } },
        h('span', { class: 'time' }, clock(step.at)), iconFor(step, build.faction), h('span', {}, stepLabel(step)),
        unknown.has(step.src) ? h('span', { class: 'unknown-mark', title: t('Not in the current game data for this faction or battlegroup') }, '⚠') : null,
        inLoop(step) ? h('span', { class: 'loop-mark', title: t('Repeats in the loop') }, '↻') : null),
    }));
    stepsEl.replaceChildren(...rows.map(r => r.el));
    update();
  }

  // The round being played: the next step's, or the last one once everything is due.
  function roundNow() {
    const next = alarm.running ? alarm.nextIndex() : -1;
    return next >= 0 ? alarm.steps[next].round : Math.max(0, ...alarm.steps.filter(s => s.at <= alarm.elapsed()).map(s => s.round));
  }

  /** A row's step in the round being played: a loop step's later rounds share its row. */
  function instanceOf(step, round = roundNow()) {
    return (inLoop(step) && alarm.steps.find(s => s.round === round && keyOf(s) === keyOf(step))) || step;
  }

  function jumpTo(step) {
    if (!alarm?.running) return;
    alarm.jumpTo(instanceOf(step).at);
    followed = null;
  }

  function update() {
    const elapsed = alarm.elapsed();
    clockEl.textContent = clock(elapsed);
    startBtn.textContent = alarm.running ? t('Stop') : t('Start');
    const next = alarm.running ? alarm.nextIndex() : -1;
    const nextStep = next >= 0 ? alarm.steps[next] : null;
    const round = roundNow();
    stepsEl.classList.toggle('live', alarm.running);
    rows.forEach(({ step, el }) => {
      const current = instanceOf(step, round);
      el.classList.toggle('done', alarm.running && current.at <= elapsed);
      el.classList.toggle('next', !!nextStep && current === nextStep);
      // Clickable only while the alarm plays.
      if (alarm.running !== el.hasAttribute('tabindex')) {
        if (alarm.running) { el.tabIndex = 0; el.title = t('Move the timer to this step'); }
        else { el.removeAttribute('tabindex'); el.removeAttribute('title'); }
      }
    });
    followNext();
    if (nextStep) {
      nextEl.textContent = `${t('Next at {time}', { time: clock(nextStep.at) })}${nextStep.round > 0 ? ` (${t('loop, round {n}', { n: nextStep.round + 1 })})` : ''}: ${stepLabel(nextStep)}`;
    } else nextEl.textContent = alarm.running ? t('Last step done.') : t('Press Start when the match begins.');
    floating?.update();
    const stats = alarm.delayStats();
    delayEl.textContent = stats ? t('Timer delay over {count} warnings: avg {avg} ms, max {max} ms', { count: stats.count, avg: Math.round(stats.avg), max: Math.round(stats.max) }) : '';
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

  // The floating window (canFloat): the clock, the next step with a countdown to when to order it, and the one after.
  // Each warning the voice says lights it up for a few seconds with the words said, to be caught at a glance even muted.
  function floatingView(win) {
    const doc = win.document;
    const clockBox = h('div', { class: 'pip-clock' });
    // Start only: the window floats over the game, where a stray click on a Stop would throw the match's timer away.
    const toggle = h('button', { class: 'btn small primary', onclick: () => { if (!alarm.running) startBtn.click(); } }, t('Start'));
    const iconBox = h('span', { class: 'pip-icon' });
    const nameEl = h('div', { class: 'pip-name' });
    const countEl = h('div', { class: 'pip-count' });
    const thenEl = h('div', { class: 'pip-then' });
    const saidEl = h('div', { class: 'pip-said', 'aria-live': 'polite' });
    doc.body.append(h('div', { class: 'pip-top' }, clockBox, toggle),
      h('div', { class: 'pip-next' }, iconBox, nameEl, countEl), thenEl, saidEl);
    let shownStep;
    let saidTimer = 0;
    return {
      win,
      update() {
        const elapsed = alarm.elapsed();
        clockBox.textContent = clock(elapsed);
        toggle.hidden = alarm.running;
        // Stopped, it shows how the build begins.
        const index = alarm.running ? alarm.nextIndex() : 0;
        const step = alarm.steps[index] ?? null;
        if (step !== shownStep) {
          shownStep = step;
          const icon = step ? iconFor(step, build.faction, true) : null;
          // Its address made absolute: the floating window is a blank page of its own.
          const img = icon?.querySelector('img');
          if (img) img.src = img.src;
          iconBox.replaceChildren(...(icon ? [icon] : []));
          nameEl.textContent = step ? stepLabel(step) : alarm.running ? t('Last step done.') : '';
          nameEl.title = nameEl.textContent;
        }
        const left = step ? step.at - elapsed : 0;
        countEl.textContent = !step ? '' : alarm.running ? clock(Math.ceil(left)) : clock(step.at);
        countEl.classList.toggle('soon', !!step && alarm.running && left <= alarm.leadSeconds);
        const after = step && alarm.running ? alarm.steps[index + 1] : null;
        thenEl.textContent = !alarm.running ? t('Press Start when the match begins.')
          : after ? t('Then {time}: {step}', { time: clock(after.at), step: stepLabel(after) }) : '';
      },
      said(text) {
        saidEl.textContent = text;
        doc.body.classList.remove('said');
        void doc.body.offsetWidth; // starts the flash again for a warning right after another
        doc.body.classList.add('said');
        win.clearTimeout(saidTimer);
        saidTimer = win.setTimeout(() => doc.body.classList.remove('said'), 5000);
      },
    };
  }

  async function openFloat() {
    try {
      const win = await openFloatingWindow(() => { if (floating?.win === win) floating = null; showFloatBtn(); });
      floating = floatingView(win);
      floating.update();
    } catch {
      floating = null; // refused (no click, or the browser said no): the page goes on as before
    }
    showFloatBtn();
  }
  const floatBtn = canFloat() ? h('button', { class: 'btn', onclick: () => { if (floating) floating.win.close(); else openFloat(); } }) : null;
  function showFloatBtn() {
    if (!floatBtn) return;
    floatBtn.textContent = floating ? t('⧉ Close floating window') : t('⧉ Floating window');
    floatBtn.setAttribute('aria-pressed', String(!!floating));
    floatBtn.title = t('A small window that stays on top of the game with the clock and the next step');
  }
  showFloatBtn();

  const shiftBtn = seconds => h('button', { class: 'btn', title: seconds > 0 ? t('The game is ahead') : t('The game is behind'), onclick: () => alarm.shift(seconds) },
    seconds > 0 ? `+${seconds} s` : `−${-seconds} s`);

  // The voices load asynchronously, so the list is filled again when they arrive.
  const voiceSelect = h('select', { 'aria-label': t('Voice'), onchange: e => {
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
    floatBtn ? h('div', { class: 'float-row' }, floatBtn) : null,
    h('label', { class: 'field' }, t('Opponent (settles faction-only choices)'),
      factionSelect(settings.opponent, v => { settings.opponent = v; setupAlarm(); }, { allowAny: true, anyLabel: t('Unknown') })),
    h('div', { class: 'row' },
      h('label', { class: 'field' }, t('Voice language'), languageSelect),
      h('label', { class: 'field' }, t('Warn ahead'), h('select', { onchange: e => { settings.lead = Number(e.target.value); savePrefs({ lead: settings.lead }); setupAlarm(); } },
        [5, 10, 15].map(s => h('option', { value: s, selected: s === settings.lead }, `${s} s`)))),
      h('button', { class: 'btn', title: t('A sample warning and the two beeps (volume: 🔊 in the header)'), onclick: () => playSample(settings) }, t('Test voice'))),
    h('label', { class: 'field' }, t('Voice'), voiceSelect), voiceHint,
    h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: settings.follow, onchange: e => {
      settings.follow = e.target.checked;
      savePrefs({ follow: settings.follow });
      followed = null;
      update();
    } }), t('Scroll to the next step')),
    build.loop ? h('label', { class: 'check', title: loopText(build.loop) },
      h('input', { type: 'checkbox', checked: settings.loop, onchange: e => setLoop(e.target.checked) }), t('↻ Repeat the loop')) : null,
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
    likeBtn.textContent = `${likeState.liked ? t('♥ Liked') : t('♡ Like')} · ${likeState.likes}`;
    likeBtn.classList.toggle('on', likeState.liked);
    likeBtn.title = likeState.liked ? t('Click to take your like back') : t('Like this build: the most liked are shown first');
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
    saveBtn.textContent = saveState.saved ? t('★ Saved') : t('☆ Save');
    saveBtn.classList.toggle('on', saveState.saved);
    saveBtn.title = me ? (saveState.saved ? t('In your profile. Click to remove it.') : t('Keep this build in your profile')) : t('Log in to keep builds in your profile');
  }
  showSave();
  if (me) api(`/api/builds/${build.id}/save`).then(state => { Object.assign(saveState, state); showSave(); }).catch(() => {});

  // The author changes it: an account's build from that account, an older one from the browser holding its token.
  const canEdit = isMine(build) || (!build.ownerUsername && !!token);
  const actions = h('div', { class: 'row' },
    likeBtn,
    saveBtn,
    h('a', { class: 'btn', href: `#/new?from=${build.id}` }, t('Customize')),
    canEdit ? h('a', { class: 'btn', href: `#/edit/${build.id}` }, t('Edit')) : null,
    canEdit ? h('button', { class: 'btn danger', onclick: async () => {
      if (!confirm(t('Delete this build for everyone? This cannot be undone.'))) return;
      await api(`/api/builds/${build.id}`, { method: 'DELETE', headers: token && !build.ownerUsername ? { 'X-Edit-Token': token } : {} });
      location.hash = '#/builds';
    } }, t('Delete')) : null,
    h('span', { class: 'spacer' }),
    build.isBase ? null : h('button', { class: 'btn', onclick: async e => {
      if (!confirm(t('Report this build as spam or offensive? After a few reports it is hidden.'))) return;
      await api(`/api/builds/${build.id}/report`, { method: 'POST' });
      e.target.textContent = t('Reported');
      e.target.disabled = true;
    } }, t('Report')));

  render(showFlash(),
    h('h1', {}, build.title, officialBadge(build)),
    buildTags(build),
    h('div', { class: 'meta' }, byline(build), usesEl),
    build.notes ? h('p', {}, build.notes) : null,
    actions,
    canFloat() ? h('div', { class: 'float-tip' },
      h('strong', {}, t('⧉ Floating window')),
      h('p', {}, t('A small window that stays on top of the game with the match clock, the next step and a countdown. It flashes each time the voice calls a step. To see it over the game, play in borderless or windowed fullscreen (not exclusive fullscreen).')),
      h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: settings.float, onchange: e => {
        settings.float = e.target.checked;
        savePrefs({ float: settings.float });
      } }), t('Open it when I press Start'))) : null,
    h('div', { class: 'build-layout' }, h('div', {}, h('h2', {}, t('Steps (one line per unit)')),
      h('p', { class: 'muted small' }, t('While the alarm runs, click the step you are on to move the timer there.')),
      incompleteWarning(unknownSteps(build).size), stepsEl,
      loopNote), player),
    commentsSection(build));
  setupAlarm();
}

// ---------- comments under a build ----------
// Anyone reads them; an account writes (the server checks everything again). The text goes in as text, never as HTML, and
// keeps its line breaks (white-space: pre-wrap). The author edits or deletes theirs; the build's author and a moderator
// delete any; a moderator also sees the ones hidden by reports and can restore them.
const MAX_COMMENT = 1000;

function commentsSection(build) {
  const list = h('ol', { class: 'comments' });
  const countEl = h('span', { class: 'muted' });
  const moreBtn = h('button', { class: 'btn', hidden: true, onclick: () => load(true) }, t('Show older comments'));
  const status = h('p', { class: 'muted small' }, t('Loading…'));
  let shown = []; // the comments on the page, newest first
  let total = 0;

  const showCount = () => { countEl.textContent = total > 0 ? ` (${total})` : ''; };
  const dateText = iso => new Date(iso).toLocaleString(document.documentElement.lang, { dateStyle: 'medium', timeStyle: 'short' });

  async function load(older = false) {
    moreBtn.disabled = true;
    try {
      const last = older ? shown[shown.length - 1]?.id : null;
      const result = await api(`/api/builds/${build.id}/comments${last ? `?before=${encodeURIComponent(last)}` : ''}`);
      const known = new Set(shown.map(c => c.id));
      shown = older ? [...shown, ...result.comments.filter(c => !known.has(c.id))] : result.comments;
      total = result.total;
      moreBtn.hidden = !result.more;
      status.textContent = shown.length ? '' : t('No comments yet. Be the first.');
      list.replaceChildren(...shown.map(row));
      showCount();
    } catch (error) {
      status.textContent = error.message;
    } finally {
      moreBtn.disabled = false;
    }
  }

  // A textarea with a "123 / 1000" counter, for a new comment and for an edit.
  function editor(text, onSave, onCancel, saveLabel) {
    const box = h('textarea', { rows: 3, maxlength: MAX_COMMENT, 'aria-label': t('Your comment'), placeholder: t('Write a comment…') });
    box.value = text;
    const counter = h('span', { class: 'muted small' });
    const error = h('p', { class: 'error small', hidden: true });
    const save = h('button', { class: 'btn primary', type: 'submit' }, saveLabel);
    const showCounter = () => { counter.textContent = `${box.value.length} / ${MAX_COMMENT}`; save.disabled = box.value.trim() === ''; };
    box.addEventListener('input', showCounter);
    showCounter();
    const form = h('form', { class: 'comment-form', onsubmit: async e => {
      e.preventDefault();
      save.disabled = true;
      error.hidden = true;
      try {
        await onSave(box.value);
      } catch (err) {
        error.textContent = err.message;
        error.hidden = false;
        if (err.status === 401) location.hash = `#/login?next=${encodeURIComponent(location.hash)}`;
      } finally {
        showCounter();
      }
    } }, box, error,
      h('div', { class: 'row' }, save, onCancel ? h('button', { class: 'btn', type: 'button', onclick: onCancel }, t('Cancel')) : null,
        h('span', { class: 'spacer' }), counter));
    return { form, box };
  }

  function replace(comment) {
    shown = shown.map(c => c.id === comment.id ? comment : c);
    list.replaceChildren(...shown.map(row));
  }

  function row(c) {
    const text = h('p', { class: 'comment-text' }, c.text);
    const body = h('div', { class: 'comment-body' }, text);
    const act = (label, onclick, cls = '') => h('button', { class: 'link-btn' + (cls ? ' ' + cls : ''), type: 'button', onclick }, label);
    const actions = h('div', { class: 'comment-actions' },
      c.mine ? act(t('Edit'), () => {
        const { form, box } = editor(c.text, async value => {
          replace((await api(`/api/comments/${c.id}`, { method: 'PUT', body: JSON.stringify({ text: value }) })).comment);
        }, () => body.replaceChildren(text), t('Save'));
        body.replaceChildren(form);
        box.focus();
      }) : null,
      c.canDelete ? act(t('Delete'), async () => {
        if (!confirm(c.mine ? t('Delete your comment? This cannot be undone.') : t('Delete this comment for everyone? This cannot be undone.'))) return;
        try {
          await api(`/api/comments/${c.id}`, { method: 'DELETE' });
          shown = shown.filter(x => x.id !== c.id);
          if (!c.hidden) total = Math.max(0, total - 1);
          list.replaceChildren(...shown.map(row));
          status.textContent = shown.length ? '' : t('No comments yet. Be the first.');
          showCount();
        } catch (error) { alert(error.message); }
      }, 'danger') : null,
      me && !c.mine && !c.hidden ? act(t('Report'), async e => {
        if (!confirm(t('Report this comment as spam or offensive? After a few reports it is hidden.'))) return;
        try {
          await api(`/api/comments/${c.id}/report`, { method: 'POST' });
          e.target.textContent = t('Reported');
          e.target.disabled = true;
        } catch (error) { alert(error.message); }
      }) : null,
      c.hidden ? act(t('Restore'), async () => {
        try {
          await api(`/api/comments/${c.id}/restore`, { method: 'POST' });
          replace({ ...c, hidden: undefined, reports: undefined });
          total += 1;
          showCount();
        } catch (error) { alert(error.message); }
      }) : null);
    return h('li', { class: 'comment' + (c.hidden ? ' hidden-comment' : '') },
      h('div', { class: 'comment-head' },
        h('a', { href: `#/u/${encodeURIComponent(c.username)}`, class: 'comment-author' }, c.author),
        h('span', { class: 'muted small', title: c.editedAt ? t('Edited {date}', { date: dateText(c.editedAt) }) : null },
          ' · ', dateText(c.createdAt), c.editedAt ? ` · ${t('edited')}` : ''),
        c.hidden ? h('span', { class: 'tag hidden-tag', title: t('Only moderators see it') },
          t('Hidden by reports ({n})', { n: c.reports ?? 0 })) : null),
      body, actions);
  }

  let compose = null;
  if (me) {
    compose = editor('', async value => {
      const { comment } = await api(`/api/builds/${build.id}/comments`, { method: 'POST', body: JSON.stringify({ text: value }) });
      shown = [comment, ...shown];
      total += 1;
      list.replaceChildren(...shown.map(row));
      status.textContent = '';
      showCount();
      compose.box.value = '';
      compose.box.dispatchEvent(new Event('input'));
    }, null, t('Post comment'));
  }

  load();
  return h('section', { class: 'comments-section', id: 'comments' },
    h('h2', {}, t('Comments'), countEl),
    compose ? compose.form
      : h('p', { class: 'muted' }, h('a', { href: `#/login?next=${encodeURIComponent(location.hash)}` }, t('Log in to comment')), '.'),
    status, list, moreBtn);
}

async function editorPage({ id, from }) {
  await getCatalog();
  const p = prefs();
  // Publishing (a new build or a copy) needs an account; the draft waits in this browser meanwhile.
  if (!id && !me) {
    flash = h('div', { class: 'notice' }, t('Log in or create an account to publish builds.'));
    location.hash = `#/login?next=${encodeURIComponent(location.hash)}`;
    return;
  }
  const token = id ? tokens()[id] : null;
  const source = id || from ? await api(`/api/builds/${encodeURIComponent(id ?? from)}`) : null;
  // An owned build changes only for its account; one from before accounts, only in the browser holding its token.
  if (id && !(isMine(source) || (!source.ownerUsername && token))) {
    render(h('p', { class: 'error' }, t('Only the author of this build can change it.'), ' ', h('a', { href: `#/new?from=${id}` }, t('Customize a copy instead')), '.'));
    return;
  }
  const byAccount = !id || !!source.ownerUsername;
  const draft = source
    ? { title: id ? source.title : t('{title} (custom)', { title: source.title }).slice(0, 80), author: id ? source.author : p.author, mode: source.mode ?? '', faction: source.faction,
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
      opt(value('note', ''), t('✎ Write a text…')),
      h('optgroup', { label: t('Units') }, availableUnits().map(u => opt(value('unit', u.name), u.name))),
      h('optgroup', { label: t('Buildings') }, (data?.buildings ?? []).map(b => opt(value('building', b), t('Build {name}', { name: b })))),
      h('optgroup', { label: t('Global upgrades') }, (data?.upgrades ?? []).map(u => opt(value('upgrade', u.name), t('Research {name}', { name: u.name })))),
      squads.map(unit => h('optgroup', { label: t('Upgrades for {unit}', { unit: unit.name }) },
        unit.upgrades.map(name => opt(value('upgrade', name, unit.name), t('{upgrade} on {unit}', { upgrade: name, unit: unit.name }))))),
    ];
    // Something this faction/battlegroup does not have (after changing them): shown, not silently swapped.
    return found ? list : [h('option', { value: current, selected: true }, `⚠ ${t('{thing} (not available)', { thing: thingLabel(option) })}`), ...list];
  }

  /** A text step's words, plus the optional Portuguese version the Portuguese voice says instead. */
  function noteInputs(thing) {
    return h('div', { class: 'note-inputs' },
      h('input', { type: 'text', class: 'note-text', maxlength: MAX_NOTE, value: thing.name, placeholder: t('What the alarm says'), 'aria-label': t('Text'),
        oninput: e => { thing.name = e.target.value; }, onchange: () => renderSteps() }),
      h('input', { type: 'text', class: 'note-text pt', maxlength: MAX_NOTE, value: thing.namePt ?? '', lang: 'pt-BR',
        placeholder: t('Em português (optional, for the Portuguese voice)'), 'aria-label': t('Text in Portuguese'),
        oninput: e => { thing.namePt = e.target.value.trim() ? e.target.value : null; } }));
  }

  function optionRow(step, option) {
    const remove = () => { step.options.splice(step.options.indexOf(option), 1); renderSteps(); };
    return h('div', { class: 'option-row' + (option.if && isValid(option) ? '' : ' invalid') },
      factionSelect(option.vsFaction ?? '', v => { option.vsFaction = v || null; renderSteps(); }, { allowAny: true, anyLabel: t('vs any') }),
      h('select', { 'aria-label': t('Condition'), onchange: e => { option.if = e.target.value; renderSteps(); } },
        signalIds().map(id => h('option', { value: id, selected: id === option.if }, signalText(id)))),
      h('select', { 'aria-label': t('What to do'), onchange: e => {
        const [kind, name, squad] = JSON.parse(e.target.value);
        const keepText = kind === 'note' && option.kind === 'note';
        Object.assign(option, { kind, name: keepText ? option.name : name, squad: squad ?? null, quantity: option.quantity || 1 });
        renderSteps();
      } }, thingOptions(option)),
      option.kind === 'note'
        ? noteInputs(option)
        : option.kind === 'unit'
          ? h('input', { class: 'qty', type: 'number', min: 1, max: 10, value: option.quantity ?? 1, 'aria-label': t('Quantity'),
              onchange: e => { option.quantity = Math.max(1, Math.min(10, Number(e.target.value) || 1)); renderSteps(); } })
          : h('span'),
      step.options.length > 1 ? h('button', { class: 'x', title: t('Remove option'), onclick: remove }, '×') : h('span'));
  }

  function choiceBox(step) {
    return h('div', { class: 'choice-box' },
      step.options.map(option => optionRow(step, option)),
      step.options.length < 6
        ? h('button', { class: 'btn small', onclick: () => {
            step.options.push({ vsFaction: null, if: 'otherwise', kind: 'unit', name: availableUnits()[0]?.name ?? '', quantity: 1, squad: null });
            renderSteps();
          } }, t('+ Option'))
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
    if (loop.every < 30 || loop.every > 900) return t('The loop repeats every 0:30 to 15:00.');
    const body = draft.steps.filter(s => s.at >= loop.from);
    if (body.length === 0) return t('Add steps at or after {time}: those are the ones that repeat.', { time: clock(loop.from) });
    const last = body[body.length - 1].at;
    if (last - loop.from >= loop.every) return t('The repeated steps ({from} to {to}) must fit in one round of {every}.', { from: clock(loop.from), to: clock(last), every: clock(loop.every) });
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
        ' ', t('Late-game loop: repeat the last steps until the match ends')),
      loop ? h('div', { class: 'row' }, t('From'), clockInput('from', t('Loop from')), t('every'), clockInput('every', t('Loop every')),
        h('span', { class: 'muted' }, `(${tn(draft.steps.filter(looped).length, '{n} step marked ↻', '{n} steps marked ↻')})`)) : null,
      loop ? h('p', { class: problem ? 'error' : 'muted' }, problem
        ?? t('Example, from 20:00 every 3:00: a tank at 20:00, “spend munitions on upgrades” at 20:30, “check CP for a call-in” at 21:30. The alarm says them again each round.')) : null,
    ].filter(Boolean));
  }

  function renderSteps() {
    draft.steps.sort((a, b) => a.at - b.at);
    renderLoop();
    stepsEl.replaceChildren(...(draft.steps.length === 0
      ? [h('p', { class: 'muted' }, t('Click units, buildings and upgrades on the right to add steps. Each time is when to order the first one.'))]
      : draft.steps.map(step => h('div', { class: 'edit-step' + (isValid(step) ? '' : ' invalid') + (looped(step) ? ' in-loop' : ''),
          title: isValid(step) ? (looped(step) ? t('Repeats in the late-game loop') : '') : t('Not available for this faction/battlegroup') },
        h('input', { class: 'time', type: 'text', value: clock(step.at), 'aria-label': t('Time'), onchange: e => {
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
          ? h('input', { class: 'qty', type: 'number', min: 1, max: 10, value: step.quantity ?? 1, 'aria-label': t('Quantity'),
              onchange: e => { step.quantity = Math.max(1, Math.min(10, Number(e.target.value) || 1)); e.target.value = step.quantity; } })
          : h('span'),
        h('button', { class: 'x', title: t('Remove'), onclick: () => { draft.steps.splice(draft.steps.indexOf(step), 1); renderSteps(); renderPalette(); } }, '×'),
        step.kind === 'choice' ? choiceBox(step) : null))));
  }

  function tile(thing, icon, name, cost) {
    return h('button', { class: 'tile', onclick: () => add(thing) }, icon, h('span', {}, h('div', { class: 'name' }, name), cost ? h('div', { class: 'cost' }, cost) : null));
  }

  const costText = c => [c.manpower && `${c.manpower} MP`, c.fuel && `${c.fuel} F`, c.munitions && `${c.munitions} M`].filter(Boolean).join(' · ');

  function renderPalette() {
    const data = factionData(draft.faction);
    const tabs = h('div', { class: 'tabs' }, [['units', t('Units')], ['buildings', t('Buildings')], ['upgrades', t('Upgrades')], ['more', t('Text & choices')]].map(([key, label]) =>
      h('button', { class: 'chip' + (tab === key ? ' on' : ''), onclick: () => { tab = key; renderPalette(); } }, label)));
    let body;
    if (!data) body = h('p', { class: 'muted' }, t('No catalog for this faction.'));
    else if (tab === 'units') {
      const units = availableUnits();
      body = CATEGORIES.map(([category, label]) => {
        const list = units.filter(u => u.category === category);
        return list.length === 0 ? null : [h('h2', {}, label), h('div', { class: 'tiles' },
          list.map(u => tile({ kind: 'unit', name: u.name }, iconFor({ kind: 'unit', name: u.name }, draft.faction, true), u.name,
            [costText(u), u.buildSeconds ? `${Math.round(u.buildSeconds)} s` : ''].filter(Boolean).join(' · '))))];
      });
    } else if (tab === 'more') {
      const text = h('input', { type: 'text', class: 'note-text', maxlength: MAX_NOTE, placeholder: t('e.g. Scout the left flank with the engineers') });
      const addText = () => {
        if (!text.value.trim()) { text.focus(); return; }
        add({ kind: 'note', name: text.value.trim() });
      };
      text.addEventListener('keydown', e => { if (e.key === 'Enter') addText(); });
      body = [
        h('h2', {}, t('Text step')),
        h('p', { class: 'muted' }, t('Anything you want to hear at a moment of the match. The alarm reads it as you write it; once added, you can also give it a Portuguese version for the Portuguese voice.')),
        h('div', { class: 'row' }, text, h('button', { class: 'btn', onclick: addText }, t('Add text'))),
        h('h2', {}, t('Choice')),
        h('p', { class: 'muted' }, t('A step that depends on the opponent. Each option has an opponent faction (or any), a condition and what to do: a unit, building, upgrade or your own text.'), ' ',
          t('The alarm says all the options ("If you see light vehicles, …. Otherwise, …"). When the player sets the opponent on the build page, options for other factions drop out.')),
        h('button', { class: 'btn', onclick: newChoice }, t('Add a choice')),
      ];
    } else if (tab === 'buildings') {
      body = h('div', { class: 'tiles' }, data.buildings.map(b => tile({ kind: 'building', name: b }, iconFor({ kind: 'building', name: b }, draft.faction, true), b)));
    } else {
      // Squad upgrades only for the squads already in the build: the full list would be hundreds.
      const squads = [...new Set(draft.steps.filter(s => s.kind === 'unit').map(s => s.name))]
        .map(name => unitOf(draft.faction, name)).filter(u => u?.upgrades.length);
      body = [h('h2', {}, t('Global upgrades')), h('div', { class: 'tiles' }, data.upgrades.map(u =>
          tile({ kind: 'upgrade', name: u.name }, iconFor({ kind: 'upgrade', name: u.name }, draft.faction, true), u.name,
            [costText(u), u.researchSeconds ? `${Math.round(u.researchSeconds)} s` : ''].filter(Boolean).join(' · ')))),
        h('h2', {}, t('Squad upgrades')),
        squads.length === 0 ? h('p', { class: 'muted' }, t('Add a unit first: its upgrades show up here.')) : squads.map(unit => [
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
    if (patch && !PATCH_PATTERN.test(patch)) { errorsEl.replaceChildren(h('p', { class: 'error' }, t('The patch is written like 3.0.4 (or left empty).'))); return; }
    const map = (draft.map ?? '').trim().toLowerCase();
    if (map && !MAP_PATTERN.test(map)) { errorsEl.replaceChildren(h('p', { class: 'error' }, t('The map is the game’s scenario name, like ancona_railyard_2p (letters, digits and _).'))); return; }
    const body = JSON.stringify({ ...draft, author, mode: draft.mode || null, patch: patch || null, map: map || null, source: (draft.source ?? '').trim() || null, battlegroup: draft.battlegroup || null, vsFaction: draft.vsFaction || null, notes: draft.notes || null });
    try {
      if (id) {
        await api(`/api/builds/${id}`, { method: 'PUT', body, headers: token ? { 'X-Edit-Token': token } : {} });
        forget();
        flash = h('div', { class: 'notice' }, t('Saved.'));
        location.hash = `#/b/${id}`;
      } else {
        const result = await api('/api/builds', { method: 'POST', body });
        forget();
        flash = h('div', { class: 'notice' }, h('strong', {}, t('Published.'), ' '),
          t('It is in your profile: edit or delete it from any device you log in on.'));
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
  const sourceText = h('input', { type: 'text', 'aria-label': t('Source') });
  function showSourceText() {
    const free = sourceKind === 'player' || sourceKind === 'other';
    sourceText.hidden = !free;
    sourceText.maxLength = sourceKind === 'player' ? 75 : 80;
    sourceText.placeholder = sourceKind === 'player' ? t('player name, e.g. a top Wehrmacht player') : t('where it comes from');
    sourceText.value = sourceKind === 'player' ? (draft.source ?? '').replace(/^From /, '') : sourceKind === 'other' ? draft.source ?? '' : '';
  }
  function setSource() {
    const text = sourceText.value.trim();
    draft.source = sourceKind === 'replay' ? SOURCE_REPLAY : sourceKind === 'player' ? (text ? `From ${text}` : '') : sourceKind === 'other' ? text : '';
  }
  sourceText.addEventListener('input', setSource);
  const sourceSelect = h('select', { 'aria-label': t('Source kind'), onchange: e => { sourceKind = e.target.value; showSourceText(); setSource(); } },
    [['own', t('My own build (shown as “by {name}”)', { name: me?.nickname ?? t('you') })], ['replay', t(SOURCE_REPLAY)], ['player', t('From a player…')], ['other', t('Other…')]]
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
    h('h1', {}, id ? t('Edit build') : source ? t('Customize build') : t('New build')),
    imported,
    restored && !imported ? h('div', { class: 'notice' },
      t('Your unsaved changes from {date} are back.', { date: new Date(restored.savedAt).toLocaleString(document.documentElement.lang) }), ' ',
      h('button', { class: 'btn small', onclick: () => { forget(); route(); } }, t('Discard them'))) : null,
    !id && !from && !imported ? h('p', { class: 'muted' }, t('Played it already?'), ' ', h('a', { href: '#/import' }, t('Import the build from a replay (.rec)')), '.') : null,
    // Any edit (typing, a select, a click on a tile or a button) is kept a moment later.
    h('div', { class: 'editor', oninput: schedulePersist, onchange: schedulePersist, onclick: schedulePersist },
      h('div', {},
        h('div', { class: 'form-grid' },
          textField(t('Title (the strategy; mode, faction and battlegroup show as tags)'), 'title', { max: 80, wide: true }),
          byAccount
            ? h('label', { class: 'field' }, t('Published as'), h('span', { class: 'as' }, me?.nickname ?? ''))
            : textField(t('Your name'), 'author', { max: 32 }),
          h('label', { class: 'field' }, t('Mode'), h('select', { onchange: e => { draft.mode = e.target.value; } },
            [['', t('Any')], ...MODES.map(m => [m, m])].map(([value, label]) => h('option', { value, selected: (draft.mode ?? '') === value }, label)))),
          h('label', { class: 'field' }, t('Opponent'), factionSelect(draft.vsFaction, v => { draft.vsFaction = v; }, { allowAny: true, anyLabel: t('Any') })),
          h('label', { class: 'field' }, t('Faction'), factionSelect(draft.faction, v => { draft.faction = v; draft.battlegroup = ''; renderBattlegroup(); renderSteps(); renderPalette(); })),
          h('label', { class: 'field' }, t('Battlegroup'), bgHolder),
          h('label', { class: 'field' }, t('Source'), sourceSelect, sourceText),
          h('label', { class: 'field' }, t('Map (optional)'),
            h('input', { type: 'text', value: draft.map ?? '', maxlength: 60, list: 'map-list', placeholder: t('any map, or e.g. ancona_railyard_2p'),
              spellcheck: 'false', autocomplete: 'off', oninput: e => { draft.map = e.target.value; } }),
            mapList),
          h('label', { class: 'field' }, t('Game patch'),
            h('input', { type: 'text', value: draft.patch ?? '', maxlength: 12, placeholder: site.currentPatch ?? '3.0.4', inputmode: 'decimal',
              oninput: e => { draft.patch = e.target.value; } }),
            h('span', { class: 'hint' }, site.currentPatch ? t('The patch you made it for. Current: {patch}.', { patch: site.currentPatch }) : t('The patch you made it for.'))),
          textField(t('Notes (optional)'), 'notes', { max: 1000, wide: true, multiline: true })),
        h('h2', {}, t('Steps')), stepsEl, loopEl, errorsEl,
        h('div', { class: 'row' }, h('button', { class: 'btn primary big', onclick: save }, id ? t('Save') : t('Publish')),
          h('a', { class: 'btn', href: id || from ? `#/b/${id ?? from}` : '#/builds', onclick: e => {
            if (isDirty() && !confirm(t('Discard your changes to this build?'))) { e.preventDefault(); return; }
            forget();
          } }, t('Cancel')))),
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
  // Visitors see the Pick and Ban link too (its page asks them to log in); hidden only for an account the server refuses.
  const tournament = document.getElementById('nav-tournament');
  if (tournament) tournament.hidden = !!me && !me.tournament;
  const nav = document.getElementById('account-nav');
  if (!nav) return;
  nav.replaceChildren(...(me
    ? [me.stats && h('a', { href: '#/stats' }, t('Statistics')), h('a', { href: '#/me', class: 'me-link', title: t('Your profile'), 'aria-label': `${t('Your profile')}: ${me.nickname}` },
      h('span', { class: 'name' }, me.nickname))]
    : [h('a', { href: '#/login' }, t('Log in')), h('a', { href: '#/signup' }, t('Sign up'))]).filter(Boolean));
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
const EMAIL_HINT = t('Used only to confirm your account and reset your password. Never shown.');
const PROFILE_HINT = t('Optional. Paste your coh3stats.com player link (coh3stats.com/players/1373102/frodoeric) or just the number.');

function nextPage(params) {
  const next = params.get('next');
  return next && next.startsWith('#/') && !next.startsWith('#/login') && !next.startsWith('#/signup') ? next : '#/me';
}

async function afterLogin(account, params, extra = '') {
  me = account;
  renderNav();
  const claimed = await claimLocalBuilds();
  flash = h('div', { class: 'notice' }, t('Welcome, {name}!', { name: me.nickname }),
    claimed > 0 ? ' ' + tn(claimed, '{n} build you published from this browser is now in your profile.', '{n} builds you published from this browser are now in your profile.') : '',
    extra ? ` ${extra}` : '');
  location.hash = nextPage(params);
}

/** What to say after an email was given: a confirmation link went to it, or could not (it can be resent from the profile). */
const sentText = (email, sent) => sent
  ? t('We sent a link to {email} to confirm it.', { email })
  : t('The confirmation email could not be sent right now: you can send it again from your profile.');

function loginPage(params) {
  if (me) { location.hash = nextPage(params); return; }
  const username = h('input', { type: 'text', autocomplete: 'username', maxlength: 24, required: true });
  const password = h('input', { type: 'password', autocomplete: 'current-password', maxlength: 128, required: true });
  const status = h('p', { class: 'error', role: 'status' });
  const submit = h('button', { class: 'btn primary', type: 'submit' }, t('Log in'));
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
    field(t('Username'), username), field(t('Password'), password), status,
    h('div', { class: 'row' }, submit, h('span', { class: 'muted' }, t('No account yet?'), ' ',
      h('a', { href: `#/signup${params.get('next') ? `?next=${encodeURIComponent(params.get('next'))}` : ''}` }, t('Sign up')))),
    h('p', { class: 'small' }, h('a', { href: '#/forgot' }, t('Forgot password?'))));
  render(showFlash(), h('h1', {}, t('Log in')), form);
  username.focus();
}

function signupPage(params) {
  if (me) { location.hash = nextPage(params); return; }
  const username = h('input', { type: 'text', autocomplete: 'username', maxlength: 24, required: true, placeholder: t('letters, digits, _ . -') });
  const email = h('input', { type: 'email', autocomplete: 'email', maxlength: 254, required: true });
  const password = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true, placeholder: t('at least 8 characters') });
  const repeat = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true });
  const nickname = h('input', { type: 'text', maxlength: 32, required: true, placeholder: t('your name in the game') });
  const profile = h('input', { type: 'text', inputmode: 'url', maxlength: 200, placeholder: 'coh3stats.com/players/1373102/frodoeric' });
  // A pasted coh3stats link also gives the nickname, when it is still empty.
  profile.addEventListener('change', () => {
    const name = /players\/\d+\/([^/?#]+)/.exec(profile.value)?.[1];
    if (name && !nickname.value.trim()) nickname.value = decodeURIComponent(name);
  });
  const status = h('p', { class: 'error', role: 'status' });
  const submit = h('button', { class: 'btn primary', type: 'submit' }, t('Create account'));
  const form = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    status.textContent = '';
    if (password.value !== repeat.value) { status.textContent = t('The passwords are not the same.'); return; }
    const profileId = profileIdFrom(profile.value);
    if (Number.isNaN(profileId)) { status.textContent = t('The profile is the number in your coh3stats.com link.'); return; }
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
    field(t('Username (to log in)'), username),
    field(t('Email'), email, EMAIL_HINT),
    field(t('Password'), password),
    field(t('Password again'), repeat),
    field(t('CoH3 nickname'), nickname, t('Shown on your builds. You can change it later.')),
    field(t('coh3stats profile'), profile, PROFILE_HINT),
    status,
    h('div', { class: 'row' }, submit, h('span', { class: 'muted' }, t('Have an account?'), ' ',
      h('a', { href: `#/login${params.get('next') ? `?next=${encodeURIComponent(params.get('next'))}` : ''}` }, t('Log in')))),
    h('p', { class: 'muted small' }, t('We keep only your username, email, a salted hash of your password, your nickname and profile number.'), ' ',
      t('Nothing checks that the CoH3 account is yours: please use your own.')));
  render(showFlash(), h('h1', {}, t('Create an account')),
    h('p', { class: 'muted' }, t('With an account you publish builds, edit them from any device and keep the builds you like in your profile.')),
    form);
  username.focus();
}

function profileHeader(account) {
  return h('div', { class: 'profile-head' },
    h('h1', {}, account.nickname),
    h('div', { class: 'meta' }, `@${account.username}`,
      account.coh3StatsUrl ? [' · ', h('a', { href: account.coh3StatsUrl, rel: 'noopener', target: '_blank' }, t('coh3stats profile #{id}', { id: account.profileId }))] : null));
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
    if (Number.isNaN(profileId)) { profileStatus.className = 'error'; profileStatus.textContent = t('The profile is the number in your coh3stats.com link.'); return; }
    try {
      me = (await api('/api/account/me', { method: 'PUT', body: JSON.stringify({ nickname: nickname.value.trim(), profileId }) })).account;
      renderNav();
      flash = h('div', { class: 'notice' }, t('Profile saved.'));
      route();
    } catch (error) {
      profileStatus.className = 'error';
      profileStatus.textContent = error.message;
    }
  } }, field(t('CoH3 nickname'), nickname, t('Shown on all your builds.')), field(t('coh3stats profile'), profile, PROFILE_HINT), profileStatus,
    h('div', { class: 'row' }, h('button', { class: 'btn primary', type: 'submit' }, t('Save profile'))));

  const current = h('input', { type: 'password', autocomplete: 'current-password', maxlength: 128, required: true });
  const fresh = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true });
  const passwordStatus = h('p', { role: 'status' });
  const passwordForm = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    try {
      await api('/api/account/password', { method: 'PUT', body: JSON.stringify({ current: current.value, new: fresh.value }) });
      current.value = fresh.value = '';
      passwordStatus.className = 'muted';
      passwordStatus.textContent = t('Password changed.');
    } catch (error) {
      passwordStatus.className = 'error';
      passwordStatus.textContent = error.message;
    }
  } }, field(t('Current password'), current), field(t('New password'), fresh), passwordStatus,
    h('div', { class: 'row' }, h('button', { class: 'btn', type: 'submit' }, t('Change password'))));

  // The email (private: only shown here): confirmed or not (with "Resend email"), and the form to add or change it.
  const emailInput = h('input', { type: 'email', autocomplete: 'email', maxlength: 254, required: true });
  const emailPassword = h('input', { type: 'password', autocomplete: 'current-password', maxlength: 128, required: true });
  const emailStatus = h('p', { role: 'status' });
  const resend = h('button', { class: 'btn small', type: 'button', onclick: async () => {
    resend.disabled = true;
    try {
      await api('/api/account/resend-verification', { method: 'POST' });
      emailStatus.className = 'muted';
      emailStatus.textContent = t('We sent a new link to {email}. It works for 48 hours.', { email: me.email });
    } catch (error) {
      emailStatus.className = 'error';
      emailStatus.textContent = error.message;
      resend.disabled = false;
    }
  } }, t('Resend email'));
  const emailState = me.email
    ? h('div', { class: 'email-state' }, h('span', {}, me.email), me.emailVerified
      ? h('span', { class: 'ok', title: t('You can reset your password with it.') }, t('✓ confirmed'))
      : [h('span', { class: 'pending' }, t('not confirmed')), resend])
    : h('p', { class: 'muted' }, t('No email yet.'));
  const emailForm = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    try {
      const before = me.email;
      const result = await api('/api/account/email', { method: 'PUT', body: JSON.stringify({ email: emailInput.value.trim(), password: emailPassword.value }) });
      me = result.account;
      flash = h('div', { class: 'notice' }, me.email === before ? t('This already is your email.') : `${t('Email saved.')} ${sentText(me.email, result.emailSent)}`);
      route();
    } catch (error) {
      emailStatus.className = 'error';
      emailStatus.textContent = error.message;
    }
  } }, emailState, field(me.email ? t('New email') : t('Email'), emailInput, EMAIL_HINT), field(t('Current password'), emailPassword), emailStatus,
    h('div', { class: 'row' }, h('button', { class: 'btn', type: 'submit' }, me.email ? t('Change email') : t('Add email'))));
  const noEmail = me.email ? null : h('div', { class: 'notice' }, t('Add an email so you can recover your password.'), ' ',
    h('button', { class: 'btn small', type: 'button', onclick: () => { emailInput.scrollIntoView({ block: 'center' }); emailInput.focus(); } }, t('Add email')));

  const logout = h('button', { class: 'btn', onclick: async () => {
    await api('/api/account/logout', { method: 'POST' }).catch(() => {});
    me = null;
    renderNav();
    location.hash = '#/builds';
  } }, t('Log out'));

  render(showFlash(), noEmail, profileHeader(me),
    h('div', { class: 'row' }, h('a', { class: 'btn primary', href: '#/new' }, t('New build')),
      h('a', { class: 'btn', href: '#/import' }, t('Import from a replay')),
      h('a', { class: 'btn', href: `#/u/${encodeURIComponent(me.username)}` }, t('Public profile')), h('span', { class: 'spacer' }), logout),
    h('h2', {}, t('Your builds ({n})', { n: builds.length })), buildGrid(builds, t('You have not published a build yet.')),
    h('h2', {}, t('Saved builds ({n})', { n: saved.length })), buildGrid(saved, t('Press ☆ Save on a build to keep it here.')),
    h('div', { class: 'settings' },
      h('section', {}, h('h2', {}, t('Profile')), profileForm),
      h('section', {}, h('h2', {}, t('Email')), emailForm),
      h('section', {}, h('h2', {}, t('Password')), passwordForm)));
}

/** "Forgot password?": the answer is always the same, so it never tells whether the email has an account. */
function forgotPage() {
  const email = h('input', { type: 'email', autocomplete: 'email', maxlength: 254, required: true });
  const status = h('p', { role: 'status' });
  const submit = h('button', { class: 'btn primary', type: 'submit' }, t('Send me a link'));
  const form = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    submit.disabled = true;
    status.className = 'muted';
    status.textContent = t('Sending…');
    try {
      const result = await api('/api/account/forgot', { method: 'POST', body: JSON.stringify({ email: email.value.trim() }) });
      render(h('h1', {}, t('Check your email')), h('p', {}, t(result.message)),
        h('p', { class: 'muted' }, t('The link works for 1 hour. Nothing arrived? Look in the spam folder. Accounts without a confirmed email cannot be recovered by email: use the contact form.')),
        h('div', { class: 'row' }, h('a', { class: 'btn', href: '#/login' }, t('Back to log in')), h('a', { class: 'btn', href: '#/contact' }, t('Contact'))));
    } catch (error) {
      status.className = 'error';
      status.textContent = error.message;
      submit.disabled = false;
    }
  } }, field(t('Email'), email, t('The email of your account. A link to choose a new password goes there if it is confirmed.')), status,
    h('div', { class: 'row' }, submit, h('a', { href: '#/login' }, t('Back to log in'))));
  render(h('h1', {}, t('Forgot password')), form);
  email.focus();
}

/** The link from the reset email: a new password, twice. Every session of the account ends; then the player logs in. */
function resetPage(params) {
  const token = takeToken(params, 'reset');
  if (!token) {
    render(h('h1', {}, t('Reset password')), h('p', { class: 'error' }, t('This link has no token. Open the link from the email again, or ask for a new one.')),
      h('a', { class: 'btn', href: '#/forgot' }, t('Ask for a new link')));
    return;
  }
  const password = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true, placeholder: t('at least 8 characters') });
  const repeat = h('input', { type: 'password', autocomplete: 'new-password', maxlength: 128, required: true });
  const status = h('p', { class: 'error', role: 'status' });
  const submit = h('button', { class: 'btn primary', type: 'submit' }, t('Set new password'));
  const form = h('form', { class: 'account-form', onsubmit: async e => {
    e.preventDefault();
    status.textContent = '';
    if (password.value !== repeat.value) { status.textContent = t('The passwords are not the same.'); return; }
    submit.disabled = true;
    try {
      await api('/api/account/reset', { method: 'POST', body: JSON.stringify({ token, password: password.value }) });
      // Logged out everywhere, this browser too.
      me = null;
      renderNav();
      render(h('h1', {}, t('Password changed')),
        h('p', {}, t('Your new password is set and you were logged out on every device. Log in with the new password.')),
        h('a', { class: 'btn primary', href: '#/login' }, t('Log in')));
    } catch (error) {
      status.textContent = error.message;
      submit.disabled = false;
    }
  } }, field(t('New password'), password), field(t('New password again'), repeat), status, h('div', { class: 'row' }, submit));
  render(h('h1', {}, t('Choose a new password')), form);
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
  render(h('h1', {}, t('Confirming your email…')));
  try {
    if (!token) throw new Error(t('This link has no token. Open the link from the email again.'));
    await api('/api/account/verify', { method: 'POST', body: JSON.stringify({ token }) });
    if (me) await loadMe();
    render(h('h1', {}, t('Email confirmed')),
      h('p', {}, t('Thanks! You can now reset your password with this email if you ever forget it.')),
      h('div', { class: 'row' }, me ? h('a', { class: 'btn primary', href: '#/me' }, t('Your profile')) : h('a', { class: 'btn primary', href: '#/login' }, t('Log in')),
        h('a', { class: 'btn', href: '#/builds' }, t('Back to the builds'))));
  } catch (error) {
    render(h('h1', {}, t('The email was not confirmed')), h('p', { class: 'error' }, error.message),
      h('div', { class: 'row' }, h('a', { class: 'btn', href: me ? '#/me' : '#/login' }, me ? t('Your profile') : t('Log in'))));
  }
}

async function userPage(username) {
  await getCatalog();
  const { account, builds } = await api(`/api/users/${encodeURIComponent(username)}`);
  render(profileHeader(account),
    h('h2', {}, t('Builds ({n})', { n: builds.length })), buildGrid(builds, t('{name} has not published a build yet.', { name: account.nickname })));
}

// ---------- import a build from a replay ----------
// The player uploads a .rec; the server reads every player's build order (nothing is kept) and the page opens the chosen
// one in the editor, where it is checked, edited and published like any other build.

let importNotice = null; // what the editor says about a build that just came from a replay

const KIND_LABEL = { unit: t('Unit'), building: t('Build'), upgrade: t('Research'), battlegroup: t('Battlegroup'), unlock: t('Unlock'), ability: t('Ability') };

async function importPage() {
  if (!me) { location.hash = '#/login?next=%23%2Fimport'; return; }
  await getCatalog();
  const results = h('div', { class: 'import-results' });
  const status = h('p', { role: 'status' });
  const input = h('input', { type: 'file', accept: '.rec', onchange: () => read(input.files[0]) });

  async function read(file) {
    results.replaceChildren();
    if (!file) return;
    if (!file.name.toLowerCase().endsWith('.rec')) { status.className = 'error'; status.textContent = t('Pick a .rec file (a Company of Heroes 3 replay).'); return; }
    status.className = 'muted';
    status.textContent = t('Reading {file}…', { file: file.name });
    try {
      const replay = await api('/api/import/replay', { method: 'POST', body: file, headers: { 'Content-Type': 'application/octet-stream' } });
      status.textContent = `${replay.map} · ${replay.mode} · ${clock(replay.durationSeconds)}: ${t('pick a player to open their build in the editor.')}`;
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
        title: t('{what} on {map}', { what: `${player.name} · ${faction}${player.battlegroup ? ` ${player.battlegroup}` : ''}`, map: replay.map }).slice(0, 80),
        author: me.nickname, faction: player.faction, battlegroup: player.battlegroup ?? '',
        // The replay's mode when it is a regular one (an uneven "2v1" leaves it for any mode).
        mode: MODES.includes(replay.mode) ? replay.mode : '',
        // The replay does not say its patch; a replay being imported is almost always from the current one.
        patch: site.currentPatch ?? '',
        source: SOURCE_REPLAY,
        map: MAP_PATTERN.test(replay.map ?? '') ? replay.map : '',
        // A 1v1: the build is against that faction.
        vsFaction: opponents.length === 1 ? opponents[0].faction : '',
        notes: t('Imported from a replay on {map} ({mode}, {duration}).', { map: replay.map, mode: replay.mode, duration: clock(replay.durationSeconds) }),
        steps: player.steps, loop: null,
      };
      saveDraft('new', draft);
      importNotice = h('div', { class: 'notice' }, h('strong', {}, t('{name}’s build is in the editor.', { name: player.name }), ' '),
        t('Times are when each first unit was ordered. Check the steps (anything this faction or battlegroup does not have is marked), then publish.'),
        player.truncated ? ' ' + t('The match had more steps than a build holds ({n} kept).', { n: player.steps.length }) : '');
      location.hash = '#/new';
    };
    return h('div', { class: 'import-player' },
      h('div', { class: 'card-head' },
        h('div', { class: 'title' }, player.name),
        h('span', { class: 'meta' }, `${t('Team {n}', { n: player.team })} · ${faction}${player.battlegroup ? ` · ${player.battlegroup}` : ''}`)),
      h('div', { class: 'strip' }, player.steps.slice(0, 16).map(s => iconFor(s, player.faction, true))),
      h('div', { class: 'row' },
        h('button', { class: 'btn primary', onclick: use, disabled: player.steps.length === 0 }, t('Use this build')),
        h('span', { class: 'muted' }, t('{steps} steps · {orders} orders in the match', { steps: player.steps.length, orders: player.timeline.length }))),
      h('details', {},
        h('summary', {}, t('Full build order')),
        h('ol', { class: 'timeline' }, player.timeline.map(e => h('li', { class: `ev ${e.kind}` },
          h('span', { class: 'time' }, clock(e.at)), h('span', { class: 'kind' }, KIND_LABEL[e.kind] ?? e.kind), h('span', {}, e.name))))));
  }

  render(h('h1', {}, t('Import a build from a replay')),
    h('p', { class: 'muted' }, t('Pick a replay (.rec) and the page reads every player’s build order: what they ordered and when. Open one in the editor, adjust it and publish it to your profile.')),
    h('p', { class: 'muted small' }, t('Your own replays are in {folder}. The file is read and deleted right away; nothing from it is kept.',
      { folder: 'Documents\\My Games\\Company of Heroes 3\\playback' })),
    h('label', { class: 'field file' }, t('Replay file'), input), status, results);
}

// ---------- contact ----------

const CONTACT_KINDS = [['suggestion', t('Suggestion or build idea')], ['problem', t('Something is wrong')], ['other', t('Something else')]];
let contactAnswer = null; // whether the message just sent left a contact (null: page opened directly)

function contactSentPage() {
  render(h('h1', {}, t('Thanks!')),
    h('p', {}, t('Your message was sent.'), ' ',
      contactAnswer === true ? t('I will answer at the contact you left.')
        : contactAnswer === false ? t('You left no contact, so I cannot answer, but I will read it.') : ''),
    h('a', { class: 'btn', href: '#/builds' }, t('Back to the builds')));
  contactAnswer = null;
}

function contactPage() {
  const kind = h('select', {}, CONTACT_KINDS.map(([value, label]) => h('option', { value }, label)));
  const message = h('textarea', { rows: 7, maxlength: 2000, required: true, placeholder: t('What would you like to tell me?') });
  const contact = h('input', { type: 'text', maxlength: 120, placeholder: t('Email, Discord or Steam name (optional)') });
  // Hidden from people (and from screen readers); bots fill every field and are ignored.
  const website = h('input', { type: 'text', name: 'website', tabindex: '-1', autocomplete: 'off', 'aria-hidden': 'true' });
  const count = h('span', { class: 'muted' }, '0 / 2000');
  const status = h('p', { class: 'muted', role: 'status' });
  const send = h('button', { class: 'btn primary', type: 'submit' }, t('Send'));
  message.addEventListener('input', () => { count.textContent = `${message.value.length} / 2000`; });

  const form = h('form', {
    class: 'contact', onsubmit: async e => {
      e.preventDefault();
      if (message.value.trim().length < 10) {
        status.className = 'error';
        status.textContent = t('Write at least 10 characters.');
        return;
      }
      send.disabled = true;
      status.className = 'muted';
      status.textContent = t('Sending…');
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
        status.textContent = error.status === 429 ? t('Too many messages from this network. Try again in an hour.') : error.message;
      }
    },
  },
    h('label', { class: 'field' }, t('About'), kind),
    h('label', { class: 'field' }, t('Message'), message, count),
    h('label', { class: 'field' }, t('How to answer you'), contact),
    h('label', { class: 'trap', 'aria-hidden': 'true' }, 'Website', website),
    h('p', { class: 'muted small' }, t('Only the site owner reads messages. What you write and the contact you leave are kept only to read and answer it; leave the contact empty to stay anonymous. Your address is not stored.')),
    h('div', { class: 'actions' }, send, h('a', { class: 'btn', href: '#/builds' }, t('Cancel'))),
    status);

  render(h('h1', {}, t('Contact')),
    h('p', { class: 'muted' }, t('Ideas for builds, something broken, or anything about the site.')),
    form);
  message.focus();
}

// ---------- intro ----------

/** The front page (#/): what the alarm does, the way to the builds and a voice check. The builds list is #/builds. */
function introPage() {
  const testVoice = e => {
    // The header's panel closes on any click outside it: this click must not reach that listener.
    e.stopPropagation();
    playSample(voiceSettings());
    if (!voicePanel) openVoicePanel();
  };
  const step = (n, title, text) => h('li', { class: 'intro-step' },
    h('span', { class: 'intro-step-n' }, String(n)), h('strong', {}, title), h('p', { class: 'muted' }, text));
  render(
    h('section', { class: 'hero' },
      h('div', { class: 'hero-text' },
        h('p', { class: 'eyebrow' }, t('Voice-guided build orders')),
        h('h1', {}, t('Never miss a build order again')),
        h('p', { class: 'lead' }, t('Build Alarm reads out every step of your build order a few seconds before it is due, in your language. Whatever build you run, your timing stays sharp and your eyes stay on the fight.')),
        h('div', { class: 'row hero-actions' },
          h('a', { class: 'btn primary big', href: '#/builds' }, t('Browse build orders')),
          h('button', { class: 'btn big', onclick: testVoice }, t('▶ Test the voice'))),
        h('ul', { class: 'hero-points' },
          h('li', {}, t('{n} languages', { n: LANGUAGES.length })),
          h('li', {}, t('Callouts right on time')),
          h('li', {}, t('Speaks during the match')))),
      h('div', { class: 'hero-art', 'aria-hidden': 'true' }, h('img', { src: 'logo-large.webp', alt: '', width: 480, height: 480 }))),
    h('h2', {}, t('How it works')),
    h('ol', { class: 'intro-steps' },
      step(1, t('Pick a build'), t('Official and community builds, filtered by mode, faction, battlegroup and opponent.')),
      step(2, t('Start it with the match'), t('Press Start when the match loads: the timer runs next to the game.')),
      step(3, t('Listen and play'), t('Before each step the voice says what to build, then two beeps mark the moment.'))),
    h('p', { class: 'row intro-more' }, h('a', { class: 'btn', href: '#/new' }, t('New build')),
      h('a', { class: 'btn', href: '#/import' }, t('Import from a replay'))));
}

// ---------- usage statistics ----------
// Only for the admins (me.stats; the server answers 404 to anyone else): alarm starts and page views per UTC day.

const STATS_PERIODS = [7, 30, 90, 365];

/** One measure as bars, a day each; hovering (or focusing) a day says its number below. */
function statsChart(label, days, key) {
  const max = Math.max(1, ...days.map(d => d[key]));
  const total = days.reduce((sum, d) => sum + d[key], 0);
  const readout = h('p', { class: 'muted stat-readout', role: 'status' }, t('Most in a day: {n}', { n: max }));
  const bars = days.map(d => {
    const bar = h('span', { class: 'stat-bar' });
    bar.style.height = `${d[key] / max * 100}%`;
    const say = () => { readout.textContent = `${d.day}: ${d[key]}`; };
    return h('span', { class: 'stat-col', tabindex: 0, title: `${d.day}: ${d[key]}`, onmouseenter: say, onfocus: say }, bar);
  });
  return h('section', { class: 'stat-panel' },
    h('h2', {}, label, ' ', h('span', { class: 'stat-total' }, total)),
    h('div', { class: `stat-chart${days.length > 90 ? ' dense' : ''}`, role: 'img', 'aria-label': `${label}: ${total}` }, bars),
    h('div', { class: 'stat-axis muted' }, h('span', {}, days[0].day), h('span', {}, days[days.length - 1].day)),
    readout);
}

function statsTable(head, rows) {
  return h('table', { class: 'stat-table' },
    h('thead', {}, h('tr', {}, head.map((text, i) => h('th', { class: i ? 'num' : null }, text)))),
    h('tbody', {}, rows.map(cells => h('tr', {}, cells.map((cell, i) => h('td', { class: i ? 'num' : null }, cell))))));
}

async function statsPage(params) {
  if (!me) { location.hash = '#/login?next=%23%2Fstats'; return; }
  if (!me.stats) return listPage();
  const days = STATS_PERIODS.includes(Number(params.get('days'))) ? Number(params.get('days')) : 30;
  const stats = await api(`/api/private/stats?days=${days}`);
  const counted = stats.days.filter(d => d.uses || d.views).reverse();
  render(
    h('h1', {}, t('Usage statistics')),
    h('p', { class: 'muted' }, t('Each visitor counts once per build and day (UTC). Daily counts began when this page was added: earlier days show zero.')),
    h('div', { class: 'row stat-periods' }, STATS_PERIODS.map(n =>
      h('a', { class: `chip${n === days ? ' on' : ''}`, href: `#/stats?days=${n}` }, t('Last {n} days', { n })))),
    h('div', { class: 'stat-panels' },
      statsChart(t('Alarm starts'), stats.days, 'uses'),
      statsChart(t('Page views'), stats.days, 'views')),
    counted.length === 0 ? h('p', { class: 'muted' }, t('Nothing counted in this period yet.')) : [
      h('h2', {}, t('Per build')),
      statsTable([t('Build'), t('Alarm starts'), t('Page views')], stats.builds.map(b =>
        [b.title ? h('a', { href: `#/b/${b.id}` }, b.title) : h('span', { class: 'muted' }, t('(deleted build)')), b.uses, b.views])),
      h('h2', {}, t('Per day')),
      statsTable([t('Day'), t('Alarm starts'), t('Page views')], counted.map(d => [d.day, d.uses, d.views])),
    ]);
}

// ---------- tournament draft ----------
// Only for the accounts the server allows (me.tournament): the page's code is not in wwwroot and the server answers 404
// to anyone else. A visitor gets a page that says what it is and asks for a login; a draft's own link (an invitation)
// goes straight to the login and comes back to the draft.

async function tournamentRoute(id) {
  if (!me) {
    const next = `?next=${encodeURIComponent(id ? `#/tournament/${id}` : '#/tournament')}`;
    if (id) {
      flash = h('div', { class: 'notice' }, t('Log in to open this draft.'));
      location.replace(`#/login${next}`); // not a new history entry: "back" must not land here and be sent on again
      return;
    }
    render(h('h1', {}, 'Pick and Ban System'),
      h('p', { class: 'muted' }, t('Map, sides and, in the playoffs, battlegroup bans for a Ladder Tournament match, one choice at a time: each team chooses on its own turn.'), ' ',
        h('a', { href: 'https://laddertournament.com.br', rel: 'noopener' }, 'laddertournament.com.br')),
      h('p', {}, t('Log in to create a draft or to see yours.')),
      h('div', { class: 'row' }, h('a', { class: 'btn primary', href: `#/login${next}` }, t('Log in')),
        h('a', { class: 'btn', href: `#/signup${next}` }, t('Sign up'))));
    return;
  }
  if (!me.tournament) return listPage();
  const { tournamentPage } = await import('/api/private/tournament');
  return tournamentPage({ h, t, render, store, FACTION_LABEL, factionData, getCatalog });
}

// ---------- routing ----------

async function route() {
  // Leaving the editor by a link keeps its draft (Cancel and Save already dropped it).
  activeEditor?.persist();
  activeEditor = null;
  onVoicePrefs = null;
  alarm?.stop();
  alarm = null;
  floating?.win.close(); // it showed the build being left
  floating = null;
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
    } else if (parts[0] === 'builds') await listPage();
    else if (parts[0] === 'tournament') await tournamentRoute(parts[1]);
    else if (parts[0] === 'stats') await statsPage(params);
    else if (parts.length === 0) introPage();
    else await listPage();
  } catch (error) {
    app.replaceChildren(h('p', { class: 'error' }, error.status === 404 ? t('This page does not exist (or was deleted).') : error.message),
      h('a', { href: '#/builds' }, t('Back to the builds')));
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
/** The header's language picker (the page is loaded again in the chosen one) and index.html's fixed text. */
function setupLanguage() {
  translatePage();
  const select = document.getElementById('ui-language');
  if (!select) return;
  select.replaceChildren(...LANGUAGES.map(l => h('option', { value: l.code, selected: l.code === uiLanguage, lang: l.html }, l.name)));
  select.addEventListener('change', () => { chooseLanguage(select.value); location.reload(); });
}
setupLanguage();
/** The header's theme button: the icon shows the theme in use (sun/moon) and a click switches to the other one, kept in
 *  localStorage and read by theme.js. Until the first click the system setting decides (and the icon follows it). */
function setupTheme() {
  const button = document.getElementById('ui-theme');
  if (!button) return;
  const system = matchMedia('(prefers-color-scheme: dark)');
  const current = () => document.documentElement.dataset.theme || (system.matches ? 'dark' : 'light');
  const show = () => {
    const theme = current();
    button.dataset.icon = theme;
    const label = theme === 'dark' ? t('Switch to light theme') : t('Switch to dark theme');
    button.title = label;
    button.setAttribute('aria-label', label);
  };
  button.addEventListener('click', () => {
    const theme = current() === 'dark' ? 'light' : 'dark';
    document.documentElement.dataset.theme = theme;
    try { localStorage.setItem('coh3-build-theme', theme); } catch { }
    show();
  });
  system.addEventListener('change', show);
  show();
}
setupTheme();
// Who is logged in first: the editor and the build page depend on it.
Promise.all([loadMe(), loadSite()]).finally(route);
