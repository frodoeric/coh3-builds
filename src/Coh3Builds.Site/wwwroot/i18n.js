// The site's text in the visitor's language. English is written in the code and is the key; every other language is a
// file i18n/<code>.json ({ "English text": "translation" }), loaded once before the page is drawn. A text missing from a
// file shows in English. {name} marks a value put into the text. Unit, building and upgrade names are never translated:
// they are the game's names, the ones players see in the game.

/** The site's languages: code (of the file), name (in itself), the voice it speaks (BCP 47) and the page's lang. */
export const LANGUAGES = [
  { code: 'en', name: 'English', voice: 'en-US', html: 'en' },
  { code: 'pt', name: 'Português', voice: 'pt-BR', html: 'pt-BR' },
  { code: 'es', name: 'Español', voice: 'es-ES', html: 'es' },
  { code: 'de', name: 'Deutsch', voice: 'de-DE', html: 'de' },
  { code: 'ru', name: 'Русский', voice: 'ru-RU', html: 'ru' },
  { code: 'ja', name: '日本語', voice: 'ja-JP', html: 'ja' },
  { code: 'ko', name: '한국어', voice: 'ko-KR', html: 'ko' },
  { code: 'zh', name: '中文', voice: 'zh-CN', html: 'zh-Hans' },
];

const KEY = 'coh3-build-ui-language';
let dictionary = {};

/** The language the page is shown in (a LANGUAGES code). */
export let language = 'en';

const known = code => LANGUAGES.some(l => l.code === code);

/** The language the visitor chose, else the first of the browser's languages the site has, else English. */
function detect() {
  try {
    const saved = localStorage.getItem(KEY);
    if (known(saved)) return saved;
  } catch { /* storage blocked: the browser's language */ }
  for (const tag of navigator.languages ?? [navigator.language]) {
    const code = String(tag ?? '').slice(0, 2).toLowerCase();
    if (known(code)) return code;
  }
  return 'en';
}

/** Picks the language and loads its texts; call it (and wait) before drawing anything. */
export async function initLanguage() {
  language = detect();
  document.documentElement.lang = LANGUAGES.find(l => l.code === language).html;
  if (language === 'en') return;
  try {
    // The page asks for this module with the deploy's version (AssetVersions); the texts are asked for with the same one,
    // so a cache never mixes yesterday's texts with today's page.
    const version = new URL(import.meta.url).searchParams.get('v');
    const response = await fetch(`i18n/${language}.json${version ? `?v=${version}` : ''}`);
    if (response.ok) dictionary = await response.json();
  } catch { /* offline or blocked: English */ }
}

/** Remembers the visitor's choice; the page is then loaded again in it. */
export function chooseLanguage(code) {
  try { localStorage.setItem(KEY, code); } catch { /* not remembered: this page load only */ }
}

const fill = (text, values) => values ? text.replace(/\{(\w+)\}/g, (match, key) => key in values ? String(values[key]) : match) : text;

/** The text in the page's language: t('Best: {name}', { name }). */
export const t = (text, values) => fill(dictionary[text] || text, values);

/** A text with a count: the first form for 1, the second for any other number; {n} is the number. */
export const tn = (n, one, other, values) => t(n === 1 ? one : other, { n, ...values });

/** The voice language (BCP 47) that goes with a site language. */
export const voiceOf = code => LANGUAGES.find(l => l.code === code)?.voice ?? 'en-US';

/** The fixed text of index.html: data-i18n elements get their text translated, data-i18n-title their title (and aria-label). */
export function translatePage(root = document) {
  for (const el of root.querySelectorAll('[data-i18n]')) el.textContent = t(el.textContent.trim());
  for (const el of root.querySelectorAll('[data-i18n-title]')) {
    el.title = t(el.title);
    if (el.hasAttribute('aria-label')) el.setAttribute('aria-label', t(el.getAttribute('aria-label')));
  }
}
