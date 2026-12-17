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

// What the voice says, per voice language (the first two letters of "pt-BR"). Unit, building and upgrade names stay the
// game's (English) names; around them, each language says "build X", "in 10 seconds" and the choice conditions its own way.
// The conditions of English and Portuguese come from the server (BuildChoices.Signals); the others are here.
const ruSeconds = n => n % 10 === 1 && n % 100 !== 11 ? 'секунду'
  : [2, 3, 4].includes(n % 10) && ![12, 13, 14].includes(n % 100) ? 'секунды' : 'секунд';
const PHRASES = {
  en: {
    when: s => s <= 0 ? 'Now' : s === 1 ? 'In 1 second' : `In ${s} seconds`,
    count: (n, name) => `${n} ${name}`, build: x => `build ${x}`, research: x => `research ${x}`, unlock: x => `unlock ${x}`,
    equip: (upgrade, squad) => `${upgrade} on ${squad}`, against: f => `against ${f}`,
    factions: { AfrikaKorps: 'DAK', Wehrmacht: 'Wehrmacht', Americans: 'Americans', British: 'British' },
    sample: 'In 10 seconds: 2 Infantry Section. If you see light vehicles, Boys Anti-tank Rifle on Infantry Section. Otherwise, save the munitions.',
  },
  pt: {
    when: s => s <= 0 ? 'Agora' : s === 1 ? 'Em 1 segundo' : `Em ${s} segundos`,
    count: (n, name) => `${n} ${name}`, build: x => `construir ${x}`, research: x => `pesquisar ${x}`, unlock: x => `desbloquear ${x}`,
    equip: (upgrade, squad) => `equipar ${squad} com ${upgrade}`, against: f => `contra ${f}`,
    factions: { AfrikaKorps: 'DAK', Wehrmacht: 'Wehrmacht', Americans: 'americanos', British: 'britânicos' },
    sample: 'Em 10 segundos: 2 Infantry Section. Se vir veículos leves, equipar Infantry Section com Boys Anti-tank Rifle. Senão, guarde a munição.',
  },
  es: {
    when: s => s <= 0 ? 'Ahora' : s === 1 ? 'En 1 segundo' : `En ${s} segundos`,
    count: (n, name) => `${n} ${name}`, build: x => `construir ${x}`, research: x => `investigar ${x}`, unlock: x => `desbloquear ${x}`,
    equip: (upgrade, squad) => `equipar ${squad} con ${upgrade}`, against: f => `contra ${f}`,
    factions: { AfrikaKorps: 'DAK', Wehrmacht: 'Wehrmacht', Americans: 'estadounidenses', British: 'británicos' },
    signals: {
      lightVehicles: 'si ves vehículos ligeros', armor: 'si ves tanques', earlyMachineGun: 'si abre con ametralladora',
      machineGunHolds: 'si una ametralladora bloquea el centro', infantry: 'si va casi solo con infantería', entrenched: 'si se atrinchera',
      aggressive: 'si te ataca pronto', artillery: 'si usa artillería o morteros', openMap: 'si el mapa es abierto', otherwise: 'si no',
    },
    sample: 'En 10 segundos: 2 Infantry Section. Si ves vehículos ligeros, equipar Infantry Section con Boys Anti-tank Rifle. Si no, guarda la munición.',
  },
  de: {
    when: s => s <= 0 ? 'Jetzt' : s === 1 ? 'In 1 Sekunde' : `In ${s} Sekunden`,
    count: (n, name) => `${n} ${name}`, build: x => `${x} bauen`, research: x => `${x} erforschen`, unlock: x => `${x} freischalten`,
    equip: (upgrade, squad) => `${squad} mit ${upgrade} ausrüsten`, against: f => `gegen ${f}`,
    factions: { AfrikaKorps: 'DAK', Wehrmacht: 'Wehrmacht', Americans: 'Amerikaner', British: 'Briten' },
    signals: {
      lightVehicles: 'wenn du leichte Fahrzeuge siehst', armor: 'wenn du Panzer siehst', earlyMachineGun: 'wenn er mit einem MG eröffnet',
      machineGunHolds: 'wenn ein MG die Mitte blockiert', infantry: 'wenn er fast nur Infanterie spielt', entrenched: 'wenn er sich eingräbt',
      aggressive: 'wenn er dich früh angreift', artillery: 'wenn er Artillerie oder Mörser einsetzt', openMap: 'wenn die Karte offen ist', otherwise: 'sonst',
    },
    sample: 'In 10 Sekunden: 2 Infantry Section. Wenn du leichte Fahrzeuge siehst, Infantry Section mit Boys Anti-tank Rifle ausrüsten. Sonst Munition sparen.',
  },
  ru: {
    when: s => s <= 0 ? 'Сейчас' : `Через ${s} ${ruSeconds(s)}`,
    count: (n, name) => `${n} ${name}`, build: x => `построить ${x}`, research: x => `исследовать ${x}`, unlock: x => `открыть ${x}`,
    equip: (upgrade, squad) => `${squad}: улучшение ${upgrade}`, against: f => `против ${f}`,
    factions: { AfrikaKorps: 'DAK', Wehrmacht: 'вермахта', Americans: 'американцев', British: 'британцев' },
    signals: {
      lightVehicles: 'если видишь лёгкую технику', armor: 'если видишь танки', earlyMachineGun: 'если он начинает с пулемёта',
      machineGunHolds: 'если пулемёт держит центр', infantry: 'если у него почти одна пехота', entrenched: 'если он окопался',
      aggressive: 'если он рано атакует', artillery: 'если он использует артиллерию или миномёты', openMap: 'если карта открытая', otherwise: 'иначе',
    },
    sample: 'Через 10 секунд: 2 Infantry Section. Если видишь лёгкую технику, Infantry Section: улучшение Boys Anti-tank Rifle. Иначе береги боеприпасы.',
  },
  ja: {
    when: s => s <= 0 ? '今' : `${s}秒後`,
    count: (n, name) => `${name}を${n}つ`, build: x => `${x}を建設`, research: x => `${x}を研究`, unlock: x => `${x}をアンロック`,
    equip: (upgrade, squad) => `${squad}に${upgrade}を装備`, against: f => `${f}相手`,
    factions: { AfrikaKorps: 'DAK', Wehrmacht: '国防軍', Americans: 'アメリカ軍', British: 'イギリス軍' },
    signals: {
      lightVehicles: '軽車両が見えたら', armor: '戦車が見えたら', earlyMachineGun: '機関銃で始めてきたら', machineGunHolds: '機関銃が中央を押さえたら',
      infantry: 'ほぼ歩兵だけなら', entrenched: '守りを固めてきたら', aggressive: 'ラッシュしてきたら', artillery: '砲兵や迫撃砲を使ってきたら',
      openMap: 'マップが開けていたら', otherwise: 'それ以外なら',
    },
    sample: '10秒後、Infantry Sectionを2つ。軽車両が見えたら、Infantry SectionにBoys Anti-tank Rifleを装備。それ以外なら、弾薬を温存。',
    comma: '、', stop: '。', colon: '、',
  },
  ko: {
    when: s => s <= 0 ? '지금' : `${s}초 후`,
    count: (n, name) => `${name} ${n}개`, build: x => `${x} 건설`, research: x => `${x} 연구`, unlock: x => `${x} 잠금 해제`,
    equip: (upgrade, squad) => `${squad}에 ${upgrade} 장착`, against: f => `${f} 상대`,
    factions: { AfrikaKorps: 'DAK', Wehrmacht: '국방군', Americans: '미군', British: '영국군' },
    signals: {
      lightVehicles: '경차량이 보이면', armor: '전차가 보이면', earlyMachineGun: '기관총으로 시작하면', machineGunHolds: '기관총이 중앙을 막으면',
      infantry: '거의 보병만 쓰면', entrenched: '방어를 굳히면', aggressive: '초반에 몰아치면', artillery: '포병이나 박격포를 쓰면',
      openMap: '맵이 트여 있으면', otherwise: '아니면',
    },
    sample: '10초 후: Infantry Section 2개. 경차량이 보이면, Infantry Section에 Boys Anti-tank Rifle 장착. 아니면, 탄약을 아끼세요.',
  },
  zh: {
    when: s => s <= 0 ? '现在' : `${s}秒后`,
    count: (n, name) => `${n}个${name}`, build: x => `建造${x}`, research: x => `研究${x}`, unlock: x => `解锁${x}`,
    equip: (upgrade, squad) => `给${squad}装备${upgrade}`, against: f => `对阵${f}`,
    factions: { AfrikaKorps: 'DAK', Wehrmacht: '国防军', Americans: '美军', British: '英军' },
    signals: {
      lightVehicles: '如果看到轻型车辆', armor: '如果看到坦克', earlyMachineGun: '如果对方先出机枪', machineGunHolds: '如果机枪封锁了中路',
      infantry: '如果对方几乎全是步兵', entrenched: '如果对方固守', aggressive: '如果对方早期猛攻', artillery: '如果对方使用火炮或迫击炮',
      openMap: '如果地图开阔', otherwise: '否则',
    },
    sample: '10秒后：2个Infantry Section。如果看到轻型车辆，给Infantry Section装备Boys Anti-tank Rifle。否则，节省弹药。',
    comma: '，', stop: '。', colon: '：',
  },
};

/** The phrases of a voice language ("de-DE" → German); English for one the alarm does not have. */
export const phrasesFor = language => PHRASES[String(language ?? '').slice(0, 2).toLowerCase()] ?? PHRASES.en;
const comma = p => p.comma ?? ', ';
const stop = p => p.stop ?? '. ';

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

/** What to say for one thing (unit, building, upgrade, text), with a voice language's phrases. */
export function what(thing, phrases) {
  // The author's own words, read as written (its Portuguese version, when it has one, for the Portuguese voice).
  if (thing.kind === 'note') return (phrases === PHRASES.pt && thing.namePt) || thing.name;
  if (thing.kind === 'building') return phrases.build(thing.name);
  if (thing.kind === 'upgrade' && thing.squad) return phrases.equip(strip(thing.name, [' Package']), spokenUnit(thing.squad));
  if (thing.kind === 'upgrade') {
    const unlock = /^unlock\s+/i.exec(thing.name);
    if (unlock) return phrases.unlock(strip(thing.name.slice(unlock[0].length).replace(/^Towed\s+/i, ''), UNLOCK_SUFFIXES));
    return phrases.research(thing.name);
  }
  const name = spokenUnit(thing.name);
  return (thing.quantity || 1) > 1 ? phrases.count(thing.quantity, name) : name;
}

/** "against DAK, if you see light vehicles". signals = the server's { id: [English, Portuguese] }. */
function condition(option, signals, phrases) {
  const parts = [];
  if (option.vsFaction) parts.push(phrases.against(phrases.factions[option.vsFaction] ?? option.vsFaction));
  if (option.if) {
    const server = signals[option.if] ?? [option.if, option.if];
    parts.push(phrases.signals?.[option.if] ?? (phrases === PHRASES.pt ? server[1] : server[0]));
  }
  return parts.join(comma(phrases));
}

const sentence = text => {
  const t = text.trim().replace(/[.!?;:,。、，：]+$/, '');
  return t.charAt(0).toUpperCase() + t.slice(1);
};

/** The sentences for a step: one per option of a choice ("If you see tanks, Crusader II."), so the voice pauses between them. */
function sentences(step, signals, phrases) {
  if (step.kind !== 'choice') return [sentence(what(step, phrases))];
  return step.options.map(o => sentence(`${condition(o, signals, phrases)}${comma(phrases)}${what(o, phrases)}`));
}

export const spoken = (step, signals, phrases) => sentences(step, signals, phrases).join(stop(phrases));

export function warningText(steps, secondsLeft, signals, phrases) {
  const things = steps.flatMap(s => sentences(s, signals, phrases)).join(stop(phrases));
  return `${phrases.when(Math.round(secondsLeft))}${phrases.colon ?? ': '}${things}${stop(phrases).trim()}`;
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
export const sampleLine = phrases => phrases.sample;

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

/**
 * Plays a build. onChange() is called on every tick and state change; onSay(steps, text) when a warning is said.
 * resolve(step) → what to say for a step: the option the player picked for a choice, the step itself, or null for a
 * choice the player skipped (nothing said, no beep).
 */
export class BuildAlarm {
  constructor({ steps, signals, language, voiceName = '', volume = 1, leadSeconds, onChange, onSay, resolve = step => step }) {
    this.steps = steps;
    this.resolve = resolve;
    this.signals = signals;
    this.language = language; // a voice language: 'en-US', 'pt-BR', 'de-DE'...
    this.voiceName = voiceName; // '' = the best voice for the language (voicesFor)
    this.volume = volume; // 0 to 1, for the voice and the beeps alike
    this.leadSeconds = leadSeconds;
    this.onChange = onChange;
    this.onSay = onSay;
    this.running = false;
    this.startedAt = 0;
    this.delays = []; // ms each warning came after its due moment
    this.countFrom = 0; // warnings due at or before this second are late by design (the start, a jump) and not measured
    this.worker = null;
    this.audio = null;
  }

  get phrases() { return phrasesFor(this.language); }

  elapsed() { return this.running ? (performance.now() - this.startedAt) / 1000 : 0; }

  start() {
    // Created on the click that starts it: browsers only allow sound after a user gesture.
    this.audio = audioContext();
    speechSynthesis.cancel();
    this.warned = this.steps.map(() => false);
    this.done = this.steps.map(() => false);
    this.delays = [];
    this.countFrom = 0;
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

  /**
   * The player says where the match is (a click on a step): the clock jumps to `seconds`, forward or back. The steps
   * from there on are said again, the one at that moment right away ("Now: ..."); the ones before count as done.
   */
  jumpTo(seconds) {
    if (!this.running) return;
    this.startedAt = performance.now() - seconds * 1000;
    this.countFrom = seconds;
    this.steps.forEach((step, i) => { this.warned[i] = this.done[i] = step.at < seconds; });
    speechSynthesis.cancel();
    this.tick();
  }

  /**
   * New steps (the loop turned on or off) without stopping the clock: the steps already due count as done and the
   * ones already warned are not said again.
   */
  setSteps(steps) {
    this.steps = steps;
    if (!this.running) return;
    const elapsed = this.elapsed();
    this.warned = steps.map(step => elapsed >= step.at - this.leadSeconds);
    this.done = steps.map(step => elapsed >= step.at);
    this.onChange?.();
  }

  tick() {
    if (!this.running) return;
    const elapsed = this.elapsed();
    const warnings = [];
    let beep = false;
    this.steps.forEach((step, i) => {
      const warnAt = step.at - this.leadSeconds;
      const said = this.resolve(step);
      if (!this.warned[i] && elapsed >= warnAt) {
        this.warned[i] = true;
        if (said && elapsed <= step.at + LATE_TOLERANCE_SECONDS) {
          warnings.push(said);
          // Only warnings due after the start count: the first ones are "late" by design.
          if (warnAt > this.countFrom) this.delays.push((elapsed - warnAt) * 1000);
        }
      }
      if (!this.done[i] && elapsed >= step.at) {
        this.done[i] = true;
        beep ||= !!said && elapsed <= step.at + LATE_TOLERANCE_SECONDS;
      }
    });
    if (warnings.length > 0) {
      const text = warningText(warnings, Math.min(...warnings.map(s => s.at)) - elapsed, this.signals, this.phrases);
      this.say(text);
      this.onSay?.(warnings, text);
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
    this.say(sampleLine(this.phrases));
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

  /** Index of the next step not yet due (after index `after`, when given), or -1. Skipped choices don't count. */
  nextIndex(after = -1) {
    const elapsed = this.elapsed();
    return this.steps.findIndex((s, i) => i > after && s.at > elapsed && this.resolve(s) !== null);
  }

  delayStats() {
    if (this.delays.length === 0) return null;
    return { count: this.delays.length, max: Math.max(...this.delays), avg: this.delays.reduce((a, b) => a + b, 0) / this.delays.length };
  }
}
