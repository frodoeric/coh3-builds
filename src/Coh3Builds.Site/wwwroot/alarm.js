// The voice alarm, in the visitor's browser. Same rules as the original desktop alarm
// it was ported from: each unit of a step is called one build time after the previous,
// a few seconds early ("In 10 seconds: 2 Panzergrenadier"), with two beeps when due.
// The clock is read from performance.now() on every tick, so a late tick never shifts the
// schedule; ticks come from a Web Worker (ticker.js), which browsers throttle less than a
// background tab's own timers. The delay of every warning is measured and shown, to test it
// with the game in full screen.

export const DEFAULT_BUILD_SECONDS = 30;
export const MATCH_END_SECONDS = 3600;
const LATE_TOLERANCE_SECONDS = 3;

/**
 * The late-game loop: steps at or after loop.from are played again every loop.every seconds until
 * `until`. Every step gets src (its index in the build) and round (0 = the first time it is played).
 */
export function expandLoop(steps, loop, until = MATCH_END_SECONDS) {
  const tagged = steps.map((step, src) => ({ ...step, src, round: 0 }));
  if (!loop || !(loop.every > 0)) return tagged;
  const body = tagged.filter(s => s.at >= loop.from);
  const result = [...tagged];
  for (let round = 1; loop.from + round * loop.every <= until; round++) {
    for (const step of body) {
      const at = step.at + round * loop.every;
      if (at <= until) result.push({ ...step, at, round });
    }
  }
  return result;
}

/** One alarm per unit; buildings, upgrades, text steps and choices are one alarm each. buildSeconds(name) → seconds or null. */
export function onePerUnit(steps, buildSeconds) {
  const result = [];
  for (const step of steps) {
    if (step.kind !== 'unit') {
      result.push({ ...step, quantity: step.kind === 'choice' ? step.quantity : 1, part: 0 });
      continue;
    }
    const spacing = Math.round(buildSeconds(step.name) ?? DEFAULT_BUILD_SECONDS);
    for (let k = 0; k < (step.quantity || 1); k++) result.push({ ...step, at: step.at + k * spacing, quantity: 1, part: k });
  }
  return result.sort((a, b) => a.at - b.at);
}

/** Settles the choices that only depend on the opponent's faction (null = unknown: every choice stays a question). */
export function resolveChoices(steps, opponent) {
  if (!opponent) return steps;
  return steps.map(step => {
    if (step.kind !== 'choice') return step;
    let kept = step.options.filter(o => !o.vsFaction || o.vsFaction === opponent);
    // The opponent's own "otherwise" replaces the generic one; without it the generic one stays the fallback.
    if (kept.some(o => o.vsFaction && o.if === 'otherwise')) kept = kept.filter(o => o.vsFaction || o.if !== 'otherwise');
    if (kept.length === 0) return step;
    kept = kept.map(o => ({ ...o, vsFaction: null }));
    if (kept.length === 1 && kept[0].if === 'otherwise') {
      const only = kept[0];
      return { at: step.at, kind: only.kind, name: only.name, quantity: only.quantity, squad: only.squad };
    }
    return { ...step, options: kept };
  });
}

const FACTION_NAMES = {
  AfrikaKorps: ['DAK', 'DAK'], Wehrmacht: ['Wehrmacht', 'Wehrmacht'],
  Americans: ['Americans', 'americanos'], British: ['British', 'britânicos'],
};

// Spoken names drop what the listener already knows, so "Vickers Machine Gun Team" is "Vickers" and
// "Bishop Self-propelled Artillery" is "Bishop": shorter phrases, and less English for a Portuguese voice.
const UNIT_SUFFIXES = [' Squad', ' Team', ' Medium Tank', ' Heavy Tank', ' Light Tank', ' Tank Destroyer',
  ' Self-propelled Artillery', ' Light Scout Car', ' Armored Car', ' Light Anti-tank Gun', ' Anti-tank Gun', ' Machine Gun'];
const UNLOCK_SUFFIXES = [' Medium Tanks', ' Heavy Tanks', ' Light Tanks', ' Tank Destroyers', ' Self-propelled Artillery',
  ' Anti-tank Guns', ' Squad'];

function strip(name, suffixes) {
  let result = name.trim().replace(/\.$/, '');
  for (let changed = true; changed;) {
    changed = false;
    for (const suffix of suffixes) {
      if (result.length > suffix.length && result.toLowerCase().endsWith(suffix.toLowerCase())) {
        result = result.slice(0, -suffix.length);
        changed = true;
      }
    }
  }
  return result;
}

export const spokenUnit = name => strip(name, UNIT_SUFFIXES);

/** What to say for one thing (unit, building, upgrade, text). pt = Portuguese. */
export function what(thing, pt) {
  if (thing.kind === 'note') return (pt && thing.namePt) || thing.name; // the author's own words, read as written
  if (thing.kind === 'building') return `${pt ? 'construir' : 'build'} ${thing.name}`;
  if (thing.kind === 'upgrade' && thing.squad) {
    const upgrade = strip(thing.name, [' Package']);
    return pt ? `equipar ${spokenUnit(thing.squad)} com ${upgrade}` : `${upgrade} on ${spokenUnit(thing.squad)}`;
  }
  if (thing.kind === 'upgrade') {
    const unlock = /^unlock\s+/i.exec(thing.name);
    if (unlock) return `${pt ? 'desbloquear' : 'unlock'} ${strip(thing.name.slice(unlock[0].length).replace(/^Towed\s+/i, ''), UNLOCK_SUFFIXES)}`;
    return `${pt ? 'pesquisar' : 'research'} ${thing.name}`;
  }
  const name = spokenUnit(thing.name);
  return (thing.quantity || 1) > 1 ? `${thing.quantity} ${name}` : name;
}

function condition(option, signals, pt) {
  const parts = [];
  if (option.vsFaction) parts.push(`${pt ? 'contra' : 'against'} ${(FACTION_NAMES[option.vsFaction] || [option.vsFaction])[pt ? 1 : 0]}`);
  if (option.if) parts.push((signals[option.if] || [option.if, option.if])[pt ? 1 : 0]);
  return parts.join(', ');
}

const sentence = text => {
  const t = text.trim().replace(/[.!?;:,]+$/, '');
  return t.charAt(0).toUpperCase() + t.slice(1);
};

/** The sentences for a step: one per option of a choice ("If you see tanks, Crusader II."), so the voice pauses between them. */
function sentences(step, signals, pt) {
  if (step.kind !== 'choice') return [sentence(what(step, pt))];
  return step.options.map(o => sentence(`${condition(o, signals, pt)}, ${what(o, pt)}`));
}

export const spoken = (step, signals, pt) => sentences(step, signals, pt).join('. ');

export function warningText(steps, secondsLeft, signals, pt) {
  const things = steps.flatMap(s => sentences(s, signals, pt)).join('. ');
  const seconds = Math.round(secondsLeft);
  if (pt) return `${seconds <= 0 ? 'Agora' : seconds === 1 ? 'Em 1 segundo' : `Em ${seconds} segundos`}: ${things}.`;
  return `${seconds <= 0 ? 'Now' : seconds === 1 ? 'In 1 second' : `In ${seconds} seconds`}: ${things}.`;
}

const sameLanguage = (voice, language) => voice.lang.replace('_', '-').toLowerCase() === language.toLowerCase();

/** The voices for a language ("pt-BR"), best first: neural ("Natural"/"Online", Edge), then Google's (Chrome), then the rest. */
export function voicesFor(language) {
  const all = speechSynthesis.getVoices();
  let voices = all.filter(v => sameLanguage(v, language));
  if (voices.length === 0) voices = all.filter(v => v.lang.toLowerCase().startsWith(language.slice(0, 2).toLowerCase()));
  const score = v => /natural|online|neural/i.test(v.name) ? 0 : /google/i.test(v.name) ? 1 : 2;
  return voices.map((v, i) => ({ v, i })).sort((a, b) => score(a.v) - score(b.v) || a.i - b.i).map(x => x.v);
}

/** The line the "Test voice" buttons say: a warning with a choice, as the alarm says them. */
export function sampleLine(pt) {
  return pt
    ? 'Em 10 segundos: 2 Infantry Section. Se vir veículos leves, equipar Infantry Section com Boys Anti-tank Rifle. Senão, guarde a munição.'
    : 'In 10 seconds: 2 Infantry Section. If you see light vehicles, Boys Anti-tank Rifle on Infantry Section. Otherwise, save the munitions.';
}

// One audio context for the page: browsers allow sound only after a click, and only a few contexts.
let sharedAudio = null;
function audioContext() {
  sharedAudio ??= new AudioContext();
  sharedAudio.resume();
  return sharedAudio;
}

export function clock(seconds) {
  const s = Math.max(0, Math.floor(seconds));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}

/** Plays a build. onChange() is called on every tick and state change. */
export class BuildAlarm {
  constructor({ steps, signals, language, voiceName = '', volume = 1, leadSeconds, onChange }) {
    this.steps = steps;
    this.signals = signals;
    this.language = language; // 'pt-BR' or 'en-US'
    this.voiceName = voiceName; // '' = the best voice for the language (voicesFor)
    this.volume = volume; // 0 to 1, for the voice and the beeps alike
    this.leadSeconds = leadSeconds;
    this.onChange = onChange;
    this.running = false;
    this.startedAt = 0;
    this.delays = []; // ms each warning came after its due moment
    this.worker = null;
    this.audio = null;
  }

  get pt() { return this.language.startsWith('pt'); }

  elapsed() { return this.running ? (performance.now() - this.startedAt) / 1000 : 0; }

  start() {
    // Created on the click that starts it: browsers only allow sound after a user gesture.
    this.audio = audioContext();
    speechSynthesis.cancel();
    this.warned = this.steps.map(() => false);
    this.done = this.steps.map(() => false);
    this.delays = [];
    this.startedAt = performance.now();
    this.running = true;
    this.worker ??= new Worker('ticker.js');
    this.worker.onmessage = () => this.tick();
    this.worker.postMessage('start');
    this.tick();
  }

  stop() {
    this.running = false;
    this.worker?.postMessage('stop');
    speechSynthesis.cancel();
    this.onChange?.();
  }

  /** Positive: the game is ahead of the alarm. Skipped warnings are not said late; going back repeats them. */
  shift(seconds) {
    if (!this.running) return;
    this.startedAt -= seconds * 1000;
    const elapsed = this.elapsed();
    this.steps.forEach((step, i) => {
      if (elapsed < step.at - this.leadSeconds) this.warned[i] = false;
      if (elapsed < step.at) this.done[i] = false;
    });
    this.onChange?.();
  }

  tick() {
    if (!this.running) return;
    const elapsed = this.elapsed();
    const warnings = [];
    let beep = false;
    this.steps.forEach((step, i) => {
      const warnAt = step.at - this.leadSeconds;
      if (!this.warned[i] && elapsed >= warnAt) {
        this.warned[i] = true;
        if (elapsed <= step.at + LATE_TOLERANCE_SECONDS) {
          warnings.push(step);
          // Only warnings due after the start count: the first ones are "late" by design.
          if (warnAt > 0) this.delays.push((elapsed - warnAt) * 1000);
        }
      }
      if (!this.done[i] && elapsed >= step.at) {
        this.done[i] = true;
        beep ||= elapsed <= step.at + LATE_TOLERANCE_SECONDS;
      }
    });
    if (warnings.length > 0) {
      this.say(warningText(warnings, Math.min(...warnings.map(s => s.at)) - elapsed, this.signals, this.pt));
    } else if (beep) {
      this.beep();
    }
    if (this.steps.length > 0 && this.done.every(Boolean) && elapsed > this.steps[this.steps.length - 1].at + 5) {
      this.running = false;
      this.worker?.postMessage('stop');
    }
    this.onChange?.();
  }

  /** A sample warning and the two beeps at this alarm's language, voice and volume, to check the sound (call it on a click). */
  sample() {
    this.audio = audioContext();
    speechSynthesis.cancel();
    this.beep();
    this.say(sampleLine(this.pt));
  }

  say(text) {
    const utterance = new SpeechSynthesisUtterance(text);
    utterance.lang = this.language;
    utterance.volume = this.volume;
    const voices = voicesFor(this.language);
    const voice = voices.find(v => v.name === this.voiceName) ?? voices[0];
    if (voice) utterance.voice = voice;
    speechSynthesis.speak(utterance);
  }

  beep() {
    if (!this.audio || !(this.volume > 0)) return;
    const now = this.audio.currentTime;
    const peak = 0.25 * Math.min(1, this.volume);
    for (const offset of [0, 0.22]) {
      const osc = this.audio.createOscillator();
      const gain = this.audio.createGain();
      osc.frequency.value = 880;
      gain.gain.setValueAtTime(peak, now + offset);
      gain.gain.exponentialRampToValueAtTime(Math.min(0.001, peak / 2), now + offset + 0.15);
      osc.connect(gain).connect(this.audio.destination);
      osc.start(now + offset);
      osc.stop(now + offset + 0.16);
    }
  }

  /** Index of the next step not yet due, or -1. */
  nextIndex() {
    const elapsed = this.elapsed();
    return this.steps.findIndex(s => s.at > elapsed);
  }

  delayStats() {
    if (this.delays.length === 0) return null;
    return { count: this.delays.length, max: Math.max(...this.delays), avg: this.delays.reduce((a, b) => a + b, 0) / this.delays.length };
  }
}
