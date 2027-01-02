'use strict';
// ALYMAN TOOL page. Talks to the exe through WebView2 postMessage (no HTTP).
// Every value from a device is put on the page with textContent, never as HTML.

(function () {
  const wv = window.chrome && window.chrome.webview;
  const preview = !wv;

  // ---------- helpers ----------
  const $ = (id) => document.getElementById(id);
  function h(tag, attrs, ...kids) {
    const el = document.createElement(tag);
    if (attrs) for (const [k, v] of Object.entries(attrs)) {
      if (v === null || v === undefined || v === false) continue;
      if (k === 'class') el.className = v;
      else if (k === 'on') for (const [ev, fn] of Object.entries(v)) el.addEventListener(ev, fn);
      else el.setAttribute(k, v === true ? '' : String(v));
    }
    for (const k of kids.flat(Infinity)) {
      if (k === null || k === undefined || k === false) continue;
      el.append(k instanceof Node ? k : document.createTextNode(String(k)));
    }
    return el;
  }
  const ltr = (t) => h('bdi', null, t);
  const chip = (kind, text) => h('span', { class: 'chip ' + kind }, text);
  function fill(el, ...kids) { el.replaceChildren(...kids.flat(Infinity).filter(Boolean)); }
  const SVG = 'http://www.w3.org/2000/svg';
  function icon(name) {
    const s = document.createElementNS(SVG, 'svg'), u = document.createElementNS(SVG, 'use');
    s.setAttribute('class', 'i'); s.setAttribute('aria-hidden', 'true'); u.setAttribute('href', '#i-' + name);
    s.append(u);
    return s;
  }
  const spin = () => h('span', { class: 'spin' });
  // what is on the page stays there while it is read again; only an empty place says that something is on its way
  function wait(el, words) { if (!el.querySelector('.row, .card, .tool')) fill(el, h('div', { class: 'empty' }, spin(), ' ' + words)); }
  // one way to write a day and an hour everywhere: 19/12/2026 15:42
  const DAY = { day: '2-digit', month: '2-digit', year: 'numeric' }, HOUR = { hour: '2-digit', minute: '2-digit' };
  const stamp = (iso, how) => { const d = new Date(iso); return iso && !Number.isNaN(d.getTime()) ? d.toLocaleString('en-GB', how || { ...DAY, ...HOUR }).replace(',', '') : ''; };
  const when = (iso) => (iso ? stamp(iso) || '—' : 'لم يُفحص بعد');
  let toastTimer = 0;
  function toast(msg) {
    const t = $('toast'); t.textContent = msg; t.hidden = false;
    clearTimeout(toastTimer); toastTimer = setTimeout(() => { t.hidden = true; }, 4000);
  }

  // ---------- bridge ----------
  let nextId = 1;
  const waiting = new Map();
  const listeners = {};
  function onEvent(name, fn) { listeners[name] = fn; }
  function receive(msg) {
    if (!msg || typeof msg !== 'object') return;
    if (msg.ev) { const fn = listeners[msg.ev]; if (fn) fn(msg.data); return; }
    const w = waiting.get(msg.id);
    if (!w) return;
    waiting.delete(msg.id);
    if (msg.ok) w.resolve(msg.data); else w.reject(new Error(msg.error || 'خطأ'));
  }
  function call(cmd, args) {
    const id = nextId++;
    return new Promise((resolve, reject) => {
      waiting.set(id, { resolve, reject });
      if (wv) wv.postMessage({ id, cmd, args: args || {} });
      else Mock.handle(id, cmd, args || {}).then(receive);
    });
  }
  if (wv) wv.addEventListener('message', (e) => receive(e.data));

  // ---------- words ----------
  const ADB_STATE = {
    Device: ['ok', 'جاهز'], Recovery: ['info', 'ريكفري'], Sideload: ['info', 'Sideload'],
    Unauthorized: ['warn', 'بانتظار السماح على الجوال'], Offline: ['bad', 'غير متصل'],
    NoPermissions: ['bad', 'لا صلاحية'], Bootloader: ['info', 'بوتلودر'], Unknown: ['plain', 'غير معروف'],
  };
  const LOCK = { Locked: ['ok', 'مقفول'], Unlocked: ['warn', 'مفتوح'], Unknown: ['plain', 'غير معروف'] };
  const VENDOR = { Other: 'أخرى', Tensor: 'Google Tensor', MediaTek: 'MediaTek', Qualcomm: 'Qualcomm', Unisoc: 'Unisoc', Kirin: 'Kirin', Exynos: 'Exynos' };
  function driverChip(code) {
    if (code === 0) return chip('ok', 'التعريف شغّال');
    if (code === 28) return chip('bad', 'بدون تعريف');
    if (code === 22) return chip('warn', 'الجهاز معطّل');
    return chip('warn', 'مشكلة رقم ' + code);
  }

  // ---------- navigation ----------
  const loaded = {};
  // what a page reads when it is opened for the first time
  const OPEN = {
    phone: () => loadPhones(),
    drivers: () => { loadBackups(); loadGuard(); openTab('drivers'); },
    pc: () => { runPc(); openTab('pc'); },
    setup: () => openTab('setup'),
    jobs: () => loadJobs(),
    backup: () => loadBackup(),
    about: () => loadAbout(),
  };
  // what a tab reads when it is looked at for the first time, and not before: some of it is seconds of work
  const TAB = {
    'drivers/modes': () => loadModes(),
    'drivers/vault': () => loadVault(),
    'pc/ready': () => loadReadiness(),
    'pc/tools': () => loadTools(),
    'pc/security': () => loadSecurity(),
    'setup/format': () => { checkFormat(); loadKit(); },
    'setup/programs': () => loadPrograms(),
    'setup/netstick': () => loadNet(),
  };
  const bar = (page) => document.querySelector('.tabs[data-tabs=' + page + ']');
  function openTab(page) {
    const key = page + '/' + bar(page).querySelector('.on').dataset.tab;
    if (loaded[key] || !TAB[key]) return;
    loaded[key] = true;
    TAB[key]();
  }
  function show(page, tab) {
    for (const b of $('nav').querySelectorAll('[data-page]')) b.classList.toggle('on', b.dataset.page === page);
    for (const s of document.querySelectorAll('.page')) s.hidden = s.id !== 'page-' + page;
    if (tab) showTab(bar(page), tab);
    $('main').scrollTop = 0;
    if (!loaded[page]) { loaded[page] = true; if (OPEN[page]) OPEN[page](); }
    else if (page === 'pc') loadProblems();        // devices come and go, and Windows answers this in a moment
  }
  $('nav').addEventListener('click', (e) => { const b = e.target.closest('[data-page]'); if (b) show(b.dataset.page); });

  // ---------- tabs inside a page (the last one opened is remembered) ----------
  function showTab(tabs, key) {
    if (!tabs.querySelector(`[data-tab="${key}"]`)) return;
    for (const b of tabs.querySelectorAll('[data-tab]')) { const on = b.dataset.tab === key; b.classList.toggle('on', on); b.setAttribute('aria-selected', on); }
    for (const p of tabs.closest('.page').querySelectorAll('.pane')) p.hidden = p.dataset.pane !== key;
    if (loaded[tabs.dataset.tabs]) openTab(tabs.dataset.tabs);
    try { localStorage.setItem('tab-' + tabs.dataset.tabs, key); } catch (_) { /* not remembered, that is all */ }
  }
  for (const tabs of document.querySelectorAll('.tabs')) {
    tabs.addEventListener('click', (e) => { const b = e.target.closest('[data-tab]'); if (b) showTab(tabs, b.dataset.tab); });
    let last = null;
    try { last = localStorage.getItem('tab-' + tabs.dataset.tabs); } catch (_) { /* first time */ }
    if (last) showTab(tabs, last);
  }

  // ---------- theme ----------
  function setTheme(t) {
    document.documentElement.dataset.theme = t;
    $('theme-text').textContent = t === 'dark' ? 'الوضع الفاتح' : 'الوضع الداكن';
    $('theme').querySelector('use').setAttribute('href', t === 'dark' ? '#i-sun' : '#i-moon');
    try { localStorage.setItem('theme', t); } catch (_) { /* storage blocked: the choice just is not remembered */ }
  }
  let saved;
  // dark with gold is the program's own look; the light one stays one click away
  try { saved = localStorage.getItem('theme') || 'dark'; } catch (_) { saved = 'dark'; }
  setTheme(saved === 'light' ? 'light' : 'dark');
  $('theme').addEventListener('click', () => setTheme(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark'));

  // ---------- home: live USB ----------
  // flash-mode watch: a phone that just appeared in a service mode (BROM, EDL, Download…) is announced
  let seenUsb = null;
  const fresh = new Set();
  function chime() {
    try {
      const a = new (window.AudioContext || window.webkitAudioContext)();
      [880, 1320].forEach((f, n) => {
        const o = a.createOscillator(); const g = a.createGain();
        o.frequency.value = f; g.gain.value = 0.08;
        o.connect(g); g.connect(a.destination);
        o.start(a.currentTime + n * 0.16); o.stop(a.currentTime + n * 0.16 + 0.14);
      });
      setTimeout(() => a.close(), 800);
    } catch (_) { /* no sound device: the message is enough */ }
  }
  // «تعريف تلقائي»: the repairs themselves run in the program (AutoPilot), with or without this page; the switch is kept there too
  let autoHeal = true;
  try { autoHeal = localStorage.getItem('autoHeal') !== 'off'; } catch (_) { /* default on */ }
  const autoBox = $('auto-heal');
  function setAutoHeal(on, tell) {
    autoHeal = on; autoBox.checked = on;
    try { localStorage.setItem('autoHeal', on ? 'on' : 'off'); } catch (_) { /* the program remembers it */ }
    if (tell) call('settings.set', { autoHeal: on }).catch((e) => toast(e.message));
  }
  autoBox.checked = autoHeal;
  autoBox.addEventListener('change', () => setAutoHeal(autoBox.checked, true));
  function watchModes(list) {
    const ids = new Set(list.map((d) => d.instanceId));
    if (seenUsb) {
      for (const d of list) {
        if (seenUsb.has(d.instanceId) || !d.phone) continue;
        fresh.add(d.instanceId);
        setTimeout(() => { fresh.delete(d.instanceId); drawSoon(); }, 15000);
        if (d.phone.service) {
          toast('دخل الجوال وضع ' + d.phone.label + (d.driverOk ? '، والتعريف شغّال' : '، لكنه يحتاج تعريف'));
          chime();
        }
      }
    }
    seenUsb = ids;
  }

  // each phone's link (speed, hub, drops), sent by the app after every USB change
  let links = {};
  let lastUsb = [];
  // who each phone is (model), read by the app without unlocking it
  let idents = {};
  const asking = new Set();
  // «كل المعلومات»: everything the phone tells, read-only, grouped like a spec sheet
  const GROUPS = [['phone', 'الجوال'], ['system', 'النظام'], ['security', 'الحماية'], ['storage', 'التخزين']];
  let detailsFor = '';
  async function showDetails(d, title) {
    detailsFor = d.instanceId;
    fill($('phone-details'), h('div', { class: 'card' }, spin(), ' عم اقرأ كل معلومات الجوال (قراءة بس)…'));
    $('phone-details').scrollIntoView({ block: 'nearest' });
    try {
      const r = await call('phone.details', { instanceId: d.instanceId });
      if (detailsFor !== d.instanceId) return;
      const parts = GROUPS.map(([g, name]) => {
        const items = r.rows.filter((x) => x.group === g);
        return items.length ? [h('h2', { class: 'section' }, name),
          h('div', { class: 'grid' }, items.map((x) => h('div', { class: 'kv' }, h('span', null, x.label),
          // a value with Arabic in it reads right to left; a code (SM-S948B, S948BXXU1AZA1) left to right
          h('b', null, /[\u0600-\u06FF]/.test(x.value) ? x.value : ltr(x.value)))))] : null;
      });
      fill($('phone-details'), h('div', { class: 'card' },
        h('div', { class: 'card-head' }, h('h2', null, 'كل معلومات الجوال: ', ltr(title)),
          h('div', { class: 'actions' },
            h('button', { class: 'link', on: { click: () => showDetails(d, title) } }, 'اقرأ من جديد'),
            h('button', { class: 'link', on: { click: () => { detailsFor = ''; fill($('phone-details')); } } }, 'إغلاق'))),
        parts.filter(Boolean).flat(),
        r.notes.length ? h('ul', { class: 'advice muted small' }, r.notes.map((n) => h('li', null, n))) : null));
    } catch (e) { fill($('phone-details'), h('div', { class: 'card' }, h('b', null, 'تعذّرت القراءة: '), e.message)); }
  }
  async function askModel(instanceId) {
    if (asking.has(instanceId)) return;
    asking.add(instanceId); drawPhones();
    try {
      const r = await call('phone.identify', { instanceId });
      idents[instanceId] = r;
      toast(r.model ? 'الموديل: ' + r.model : r.note);
    } catch (e) { toast(e.message); }
    asking.delete(instanceId); drawPhones();
  }
  onEvent('ident', (rows) => {
    idents = {};
    for (const r of rows || []) idents[r.instanceId] = r;
    drawSoon();
  });
  onEvent('link', (d) => {
    links = {};
    for (const l of (d && d.links) || []) links[l.instanceId] = l;
    $('usb-fail').hidden = !(d && d.failed);
    drawSoon();
  });

  // ---------- «عرّف كل شي»: one button for every phone and every part of the PC ----------
  let look = null;              // what the program saw last: what lacks a driver, and how many phone modes are ready
  let steps = { id: 0, list: [] };     // the stages of the job that runs, or of the last one
  const MARK = { Done: 'check', Warn: 'warn', Skipped: 'minus' };
  const mark = (state) => h('span', { class: 'mark ' + state }, state === 'Running' ? spin() : MARK[state] ? icon(MARK[state]) : null);
  const allRuns = () => steps.list.length > 0 && jobBusy() && steps.id === jobId;
  const many = (n, one, two, few, lots) => (n === 1 ? one : n === 2 ? two : n <= 10 ? n + ' ' + few : n + ' ' + lots);
  function drawAll() {
    const runs = allRuns(), now = steps.list.find((s) => s.state === 'Running');
    const todo = look ? look.todo : [], last = look && look.last;
    let kind = '', sign = 'plug', title = 'عم نشوف التعاريف…', sub = '';
    if (!look && !runs && steps.list.length) title = 'خلص. عم نتأكد من مدير الأجهزة…';
    if (runs) {
      [kind, title, sub] = ['gold', 'عم نعرّف كل شي…', now ? now.title + (now.detail ? ': ' + now.detail : '') : 'فيك تكمّل شغلك، وبيخلص لحاله'];
    } else if (look) {
      const names = [todo.slice(0, 4).map((t, i) => [i ? '، ' : '', ltr(t.name)]), todo.length > 4 ? ' و' + (todo.length - 4) + ' غيرهم' : ''];
      if (todo.length) [kind, sign, title, sub] = ['warn', 'warn', many(todo.length, 'جهاز واحد بده تعريف', 'جهازين بدهم تعريف', 'أجهزة بدها تعريف', 'جهاز بده تعريف'), names];
      else if (look.ready < look.all && !(last && last.online)) [kind, sign, title, sub] = ['ok', 'check', 'الكمبيوتر والجوالات الموصولة معرّفة', 'ضل تجهيز أوضاع باقي الجوالات: كبسة وحدة بتجيبها كلها'];
      else [kind, sign, title, sub] = ['ok', 'check', 'كل شي معرّف', 'أي جوال أو قطعة بتوصلها بتتعرّف لحالها'];
      if (last) sub = [sub, ' · آخر مرة ' + when(last.at)];
      if (last && last.restart) sub = ['أعد تشغيل الكمبيوتر ليكمّل التعريف. ', sub];
    }
    $('all-ic').className = 'hero-ic ' + kind;
    fill($('all-ic'), runs ? spin() : icon(sign));
    $('all-title').textContent = title;
    fill($('all-sub'), h('span', null, sub));
    $('all-run').disabled = runs;
    $('all-steps').hidden = !steps.list.length;
    fill($('all-steps'), steps.list.map((s) => h('li', { class: s.state }, h('b', null, s.state === 'Waiting' ? null : mark(s.state), s.title), h('span', null, s.detail))));
    drawFacts();
  }
  let shop = null, today = null;       // the weekly copy's state and today's phones
  function drawFacts() {
    const phones = lastUsb.filter((d) => d.phone).length, pc = look ? look.todo.filter((t) => !t.phone).length : 0;
    const fact = (label, value, go, extra) => h(go ? 'button' : 'div', { class: 'fact', on: go ? { click: go } : null }, h('span', null, label), h('b', null, value), extra || null);
    fill($('stats'),
      fact('جوالات موصولة', phones),
      fact('قطع الكمبيوتر', !look ? '…' : pc ? pc + ' بدها تعريف' : 'كلها معرّفة', () => show('pc', 'faults')),
      fact('أوضاع الجوال الجاهزة', look ? look.ready + ' من ' + look.all : '…', () => show('drivers', 'modes'), look ? h('progress', { max: look.all || 1, value: look.ready }) : null),
      fact('نسخة المحل', shop ? (BACKUP[shop.level] || BACKUP.None)[1] : '…', () => show('backup')),
      fact('زبائن اليوم', today === null ? '…' : today, () => show('jobs')));
    $('nav-n-pc').textContent = look ? look.todo.length : '';
    $('nav-n-pc').hidden = !look || !look.todo.length;
  }
  let looking = 0;
  // devices come and go in bursts, and a driver takes a moment to start: one look after it is quiet again
  function lookSoon(ms) {
    clearTimeout(looking);
    looking = setTimeout(async () => {
      if (jobBusy()) return;           // the end of the job asks again
      try { look = await call('all.look'); } catch (e) { $('all-title').textContent = 'تعذّرت قراءة التعاريف'; $('all-sub').textContent = e.message; return; }
      drawAll();
    }, ms);
  }
  lookSoon(600);        // the first one waits for no device: a PC can have none on USB
  async function countToday() {
    const d = isoDay(new Date());
    try { today = (await call('jobs.list', { from: d, to: d })).count; drawFacts(); } catch (_) { /* its page says why */ }
  }
  $('all-run').addEventListener('click', () => startJob('all.drivers', '', 'عرّف كل شي', () => {
    if (loaded.pc) loadProblems();
    if (loaded['drivers/modes']) loadModes();
  }, true));
  onEvent('jobsteps', (d) => { if (early) early.push(['jobsteps', d]); else if (mine(d.id)) { steps = { id: d.id, list: d.steps }; drawAll(); jobNow(); } });

  // ---------- home: the connected phones, each one card ----------
  function drawPhones() {
    drawing = 0;
    const here = new Map(lastUsb.filter((d) => d.phone).map((d) => [d.instanceId, d]));
    const open = new Set([...$('cards').querySelectorAll('details[open]')].map((d) => d.dataset.key));
    const cards = [], taken = new Set();
    for (const c of lastCards) {
      const parts = c.ids.map((i) => here.get(i)).filter(Boolean);
      if (!parts.length) continue;
      for (const p of parts) taken.add(p.instanceId);
      cards.push(phoneCard(c, parts, open));
    }
    // one that was plugged a moment ago: shown at once, its advice follows
    for (const d of here.values()) if (!taken.has(d.instanceId)) cards.push(phoneCard(null, [d], open));
    fill($('cards'), cards);
    if (cards.length) fill($('usb-list'));
    else if (!$('usb-list').firstChild) fill($('usb-list'), h('div', { class: 'empty' }, h('b', null, 'وصّل جوال بكبل USB'), 'بيظهر هون خلال ثانية، وبيتعرّف لحاله',
      h('details', null, h('summary', null, 'الجوال موصول وما عم يبين؟'),
        h('p', null, 'إذا الجوال مقفول وعم يشحن بس، ما في بيانات أبداً: ادخل وضع التحميل ', ltr('(Download)'), ' أو افتح القفل، أو بدّل الكابل بكابل بيانات أصلي ومنفذ خلفي.'),
        h('p', null, h('b', null, 'سامسونج حديث؟ '), 'ممكن ', ltr('Auto Blocker'), ' مانع ', ltr('USB'), '، خصوصي مع «أقصى القيود». إذا الجوال مفتوح: الإعدادات ← الأمان والخصوصية ← ', ltr('Auto Blocker'), ' ← إطفاء. وإذا بيرفض أدوات التفليش بعدها، جرّب وضع ', ltr('Download'), '.'))));
    drawFacts();
  }
  let drawing = 0;
  const drawSoon = () => { if (!drawing) drawing = setTimeout(drawPhones, 20); };
  const LEVEL_IC = { Ready: ['ok', 'جاهز'], Attention: ['warn', 'انتبه'], Problem: ['bad', 'لازم يتصلّح'] };
  function phoneCard(c, parts, open) {
    const bad = parts.find((d) => !d.driverOk && !(c && c.level !== 'Problem')), d = bad || parts[0], p = d.phone;
    const level = c ? c.level : bad ? 'Problem' : 'Ready', [kind, word] = LEVEL_IC[level] || LEVEL_IC.Ready;
    const known = parts.find((x) => idents[x.instanceId] && idents[x.instanceId].model) || parts.find((x) => idents[x.instanceId]) || d;
    const who = idents[known.instanceId], l = parts.map((x) => links[x.instanceId]).find(Boolean);
    const model = (who && who.model) || (c && c.model) || d.model;
    const mode = c ? c.mode : [p.brand, p.mode].filter(Boolean).join(' · ');
    const ports = [...new Set(parts.map((x) => x.comPort).filter(Boolean))], key = c ? c.key : d.instanceId;
    const isNew = parts.some((x) => fresh.has(x.instanceId)), mayAsk = who && (!p.service || (p.brand === 'Samsung' && /^Download/.test(p.mode)));
    const acts = [];
    if (c && c.action) acts.push(h('button', { class: 'primary', on: { click: () => {
      if (c.action === 'heal') startJob('pc.heal', c.arg, 'إصلاح: ' + c.title, null);
      else if (c.action === 'guard') startJob('guard.restore', c.arg, 'إرجاع تعريف: ' + c.title, () => { if (loaded.drivers) loadGuard(); });
      else if (c.action === 'page') show(c.arg);
    } } }, c.label));
    if (c && level !== 'Problem') for (const t of toolsFor(c.family)) acts.push(h('button', { class: 'link', on: { click: () => launchTool(t) } }, 'افتح ' + t.name));
    // never in a flash mode other than Samsung Download: EDL / BROM ports must not be asked anything
    if (mayAsk && (who.note || /\\[^\\&]+$/.test(known.instanceId))) {
      const busy = asking.has(known.instanceId);
      if (!model && who.note) acts.push(h('button', { class: 'link', disabled: busy, on: { click: () => askModel(known.instanceId) } }, busy ? [spin(), ' عم اسأل الجوال…'] : 'اقرأ الموديل'));
      acts.push(h('button', { class: 'link', on: { click: () => showDetails(known, model || p.brand) } }, 'كل المعلومات'));
    }
    return h('div', { class: 'phone ' + level + (isNew ? ' new' : '') },
      h('div', { class: 'phone-top' }, h('span', { class: 'phone-ic ' + kind }, icon('phone')),
        h('div', null, h('b', null, ltr(model || (c ? c.title : p.brand))), model || !c || c.title !== mode ? h('span', { class: 'muted' }, ltr(mode)) : null),
        chip(isNew ? 'info' : kind, isNew ? 'وصل هلّق' : word)),
      h('div', { class: 'say' }, c ? c.sentence : p.hintAr || (bad ? 'عم نشوف تعريفه…' : 'موصول والتعريف شغّال')),
      who && !model && who.note ? h('div', { class: 'hint' }, who.note) : null,
      who && who.extra ? h('div', { class: 'hint' }, who.extra) : null,
      l && l.level === 'info' && l.advice ? h('div', { class: 'hint' }, l.advice) : null,
      h('div', { class: 'chips' }, parts.length > 1 && !bad ? chip('ok', 'التعاريف شغّالة') : driverChip(d.errorCode), ports.map((x) => chip('plain', ltr(x))), l && l.chip ? chip(l.level || 'plain', l.chip) : null),
      c && c.help && c.help.length ? h('details', { 'data-key': key, open: open.has(key) }, h('summary', null, c.helpTitle), h('ol', null, c.help.map((x) => h('li', null, x)))) : null,
      acts.length ? h('div', { class: 'actions' }, acts) : null);
  }
  function renderUsb(list) {
    const before = new Map(lastUsb.map((d) => [d.instanceId, d.errorCode]));
    lastUsb = Array.isArray(list) ? list : [];
    watchModes(lastUsb);
    if (lastUsb.length !== before.size || lastUsb.some((d) => before.get(d.instanceId) !== d.errorCode)) lookSoon(look ? 2500 : 600);
    drawPhones();
  }
  onEvent('usb', renderUsb);

  // ---------- «سجل الزبائن» ----------
  const isoDay = (d) => d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');
  function jobRange(days) {
    const to = new Date(); const from = new Date(); from.setDate(to.getDate() - days);
    $('jobs-from').value = isoDay(from); $('jobs-to').value = isoDay(to);
  }
  jobRange(6);
  const jobWhen = (x) => new Date(x).toLocaleDateString('ar', { weekday: 'long' }) + ' ' + stamp(x);
  async function loadJobs() {
    try {
      const r = await call('jobs.list', { from: $('jobs-from').value, to: $('jobs-to').value });
      $('jobs-count').textContent = r.count + ' جوال';
      $('jobs-notice').textContent = r.notice || '';
      $('jobs-notice').hidden = !r.notice;
      fill($('jobs-list'), r.visits.length ? r.visits.map((v) => {
        const field = (name, ph, val) => h('input', { type: 'text', dir: 'auto', placeholder: ph, value: val || '', maxlength: name === 'work' ? 300 : 80, 'data-f': name,
          on: { change: (e) => saveJob(v.id, e.target.closest('.fields')) } });
        return h('div', { class: 'row job' },
          h('div', null,
            h('div', { class: 'when' }, jobWhen(v.start)),
            h('div', { class: 'dev' }, ltr(v.device || 'جهاز')),
            h('div', { class: 'tags' }, v.open ? chip('ok', 'موصول هلّق') : null, v.modes.map((m) => chip('plain', m)), v.done.map((d) => chip('info', d)))),
          h('button', { class: 'link', title: 'احذف من السجل', on: { click: async () => {
            if (!window.confirm('تحذف هالسطر من السجل؟')) return;
            try { await call('jobs.remove', { id: v.id }); loadJobs(); } catch (e) { toast(e.message); }
          } } }, '✕'),
          h('div', { class: 'fields' }, field('customer', 'الزبون', v.customer), field('work', 'شو انعمل (العطل والشغل)', v.work), field('price', 'السعر', v.price)));
      }) : h('div', { class: 'empty' }, h('b', null, 'ما في جوالات بهالفترة'), 'أي جوال بينوصل بينكتب هون لحاله'));
    } catch (e) { fill($('jobs-list'), h('div', { class: 'empty' }, e.message)); }
  }
  async function saveJob(id, box) {
    const get = (n) => box.querySelector(`[data-f="${n}"]`).value;
    try { await call('jobs.edit', { id, customer: get('customer'), work: get('work'), price: get('price') }); toast('انحفظ'); }
    catch (e) { toast(e.message); }
  }
  $('jobs-from').addEventListener('change', loadJobs);
  $('jobs-to').addEventListener('change', loadJobs);
  $('jobs-today').addEventListener('click', () => { jobRange(0); loadJobs(); });
  $('jobs-week').addEventListener('click', () => { jobRange(6); loadJobs(); });
  $('jobs-report').addEventListener('click', async () => {
    try { const r = await call('jobs.report', { from: $('jobs-from').value, to: $('jobs-to').value, hideNames: $('jobs-hide').checked }); toast('انعمل التقرير (' + r.count + ' جوال): ' + r.file); }
    catch (e) { toast(e.message); }
  });
  $('jobs-export').addEventListener('click', async () => {
    try { const r = await call('jobs.export', { from: $('jobs-from').value, to: $('jobs-to').value }); toast('انصدّر ' + r.count + ' جوال: ' + r.file); }
    catch (e) { toast(e.message); }
  });

  // ---------- «أدواتي» and quiet mode ----------
  let tools = { tools: [], families: [], quiet: false, running: [] };
  let lastCards = [];
  const toolsFor = (family) => tools.tools.filter((t) => t.present && (t.families.includes('All') || t.families.includes(family))).slice(0, 4);
  const famWord = (k) => (tools.families.find((f) => f.key === k) || { word: k }).word;
  function renderTools(t) {
    tools = t || tools;
    $('quiet').hidden = !tools.quiet;
    $('quiet').textContent = tools.quiet ? 'وضع الهدوء: ' + tools.running.join('، ') + ' شغّالة. اليمان ما بيصلّح ولا بيرجّع تعاريف ولا بيسأل الجوال لحاله لحد ما تتسكّر' : '';
    fill($('tool-list'), tools.tools.length ? tools.tools.map((x) => h('div', { class: 'mytool' + (x.present ? '' : ' missing'), title: x.path },
      h('button', { class: 'mytool-go', disabled: !x.present, on: { click: () => launchTool(x) } }, h('i', null, ltr(x.name.slice(0, 2))),
        h('span', null, h('b', null, ltr(x.name)), h('small', null, x.present ? x.families.map(famWord).join('، ') : 'الملف مش بمكانه'))),
      h('button', { class: 'bare', title: 'لأي جوالات', 'aria-label': 'لأي جوالات', on: { click: () => editTool(x) } }, icon('edit')),
      h('button', { class: 'bare', title: 'شيلها من القائمة', 'aria-label': 'شيلها من القائمة', on: { click: () => call('tools.remove', { id: x.id }).then(renderTools).catch((e) => toast(e.message)) } }, icon('x'))))
      : h('div', { class: 'empty' }, 'ضيف أدوات التفليش تبعك (', ltr('Chimera'), '، ', ltr('Pandora'), '، ', ltr('TFT'), '…) ولأي جوالات هي: بطاقة كل جوال بتعرضلك أداته'));
    drawSoon();
  }
  async function launchTool(t) {
    try { renderTools(await call('tools.launch', { id: t.id })); toast('انفتحت ' + t.name + '. اليمان بيسكت لحد ما تسكّرها'); }
    catch (e) { toast(e.message); }
  }
  // the editor: a tool's name and the phones it is for; a new one (path) or an existing one (id)
  function editTool(x) {
    const boxes = tools.families.map((f) => h('label', null, h('input', { type: 'checkbox', value: f.key, checked: x.families && x.families.includes(f.key) ? '' : null }), f.word));
    const name = h('input', { type: 'text', value: x.name || '', maxlength: 60, 'aria-label': 'اسم الأداة' });
    const save = async () => {
      const families = boxes.map((b) => b.querySelector('input')).filter((i) => i.checked).map((i) => i.value);
      try {
        renderTools(x.id ? await call('tools.families', { id: x.id, families }) : await call('tools.save', { path: x.path, name: name.value, families }));
        closeTool();
      } catch (e) { toast(e.message); }
    };
    fill($('tool-edit'), h('div', { class: 'tool-form' },
      x.id ? h('b', null, ltr(x.name)) : name,
      h('div', { class: 'path' }, x.path),
      h('div', null, 'لأي جوالات؟'), h('div', { class: 'fams' }, boxes),
      h('div', { class: 'actions' }, h('button', { class: 'primary', on: { click: save } }, 'احفظ'), h('button', { class: 'link', on: { click: closeTool } }, 'إلغاء'))));
    $('tool-edit').hidden = false;
  }
  const closeTool = () => { $('tool-edit').hidden = true; fill($('tool-edit')); };
  async function pickTool() {
    try {
      const p = await call('tools.pick');
      if (p.path) editTool({ path: p.path, name: p.name, families: [] });
    } catch (e) { toast(e.message); }
  }
  // a new tool: every program on the desktop, also the icons installed for all users, which Windows' file picker leaves out
  async function addTool() {
    let found;
    try { found = (await call('tools.found')).programs; }
    catch (e) { toast(e.message); return; }
    const rows = found.map((p) => h('button', { title: p.path, on: { click: () => editTool({ path: p.path, name: p.name, families: [] }) } }, h('i', null, ltr(p.name.slice(0, 2))), h('span', null, ltr(p.name))));
    const none = h('div', { class: 'muted', hidden: true }, 'ما في برنامج بهالاسم على سطح المكتب');
    const find = found.length > 12 ? h('input', { type: 'text', placeholder: 'اكتب اسم الأداة…', 'aria-label': 'ابحث عن أداة', on: { input: () => {
      const q = find.value.trim().toLowerCase();
      rows.forEach((r, i) => { r.hidden = !found[i].name.toLowerCase().includes(q); });
      none.hidden = rows.some((r) => !r.hidden);
    } } }) : null;
    fill($('tool-edit'), h('div', { class: 'tool-form' },
      h('b', null, found.length ? 'اختار الأداة من سطح المكتب' : 'ما في برامج جديدة على سطح المكتب'), find,
      h('div', { class: 'desk' }, rows), none,
      h('div', { class: 'actions' }, h('button', { class: 'link', on: { click: pickTool } }, 'مش هون؟ اختار ملفها'), h('button', { class: 'link', on: { click: closeTool } }, 'إلغاء'))));
    $('tool-edit').hidden = false;
    if (find) find.focus();
  }
  $('tool-add').addEventListener('click', addTool);
  onEvent('quiet', renderTools);
  setTimeout(() => call('tools.list').then(renderTools).catch(() => {}), 0);

  // «الخطوة الجاية»: one card per phone, from the fixed rules of NextSteps (C#): a light, one sentence, one button
  let jobsTimer = 0;
  onEvent('cards', (cards) => {
    lastCards = cards || []; drawSoon();
    clearTimeout(jobsTimer);
    jobsTimer = setTimeout(() => {
      countToday();
      // the log follows plugged phones while it is open (a typed field is never redrawn under the cursor)
      if (!$('page-jobs').hidden && !$('page-jobs').contains(document.activeElement)) loadJobs();
    }, 800);
  });
  // adb and fastboot just arrived from Google: the phone page can use them at once
  onEvent('tools', () => { if (loaded.phone) loadPhones(); });

  // ---------- driver guard ----------
  const GUARD = { protected: ['ok', 'محمي'], replaced: ['bad', 'انبدّل'], other: ['warn', 'تعريف تاني'], absent: ['plain', 'مش موصول هلّق'] };
  function guardRow(r) {
    const [k, t] = GUARD[r.state] || GUARD.absent;
    const swapped = r.state === 'replaced' || r.state === 'other';
    return h('div', { class: 'row' }, h('span', { class: 'dot ' + k }),
      h('div', { class: 'body' },
        h('div', { class: 'title' }, ltr(r.label)),
        h('div', { class: 'sub' }, 'المحفوظ: ', ltr([r.kept, r.keptProvider, r.keptVersion].filter(Boolean).join(' · '))),
        swapped ? h('div', { class: 'hint' }, 'هلّق عليه: ', r.now ? ltr([r.now, r.nowProvider].filter(Boolean).join(' · ')) : 'ولا تعريف شغّال') : null),
      chip(k, t),
      r.instanceId && swapped ? h('button', { class: 'link', on: { click: () => startJob('guard.restore', r.key, 'إرجاع تعريف: ' + r.label, loadGuard) } }, 'رجّع المحفوظ') : null,
      r.instanceId && r.state === 'other' ? h('button', { class: 'link', on: { click: () =>
        call('guard.accept', { key: r.key }).then(() => { toast('صار التعريف الجديد هو المحفوظ'); loadGuard(); }).catch((e) => toast(e.message)) } }, 'اعتمد الجديد') : null,
      h('button', { class: 'link', on: { click: () => call('guard.forget', { key: r.key }).then(loadGuard).catch((e) => toast(e.message)) } }, 'انسَ'));
  }
  async function loadGuard() {
    wait($('guard-list'), 'جاري القراءة…');
    try {
      const rows = await call('guard.list');
      fill($('guard-list'), rows.length ? rows.map(guardRow)
        : h('div', { class: 'empty' }, h('b', null, 'ما في تعاريف محفوظة لسّا'), 'وصّل أي جوال تعريفه شغّال، والحارس بيحفظه لحاله'));
    } catch (e) { fill($('guard-list'), h('div', { class: 'empty' }, e.message)); }
  }
  $('guard-refresh').addEventListener('click', loadGuard);
  // a swapped driver goes back by itself when auto-driver is on (once per 10 minutes per phone); otherwise it is told
  const guardTold = new Map();
  onEvent('guard', (rows) => {
    let fresh = false;
    for (const r of rows || []) {
      const last = guardTold.get(r.instanceId + '|' + r.now);
      if (last && Date.now() - last < 10 * 60 * 1000) continue;
      guardTold.set(r.instanceId + '|' + r.now, Date.now());
      fresh = true;
      // never by itself on a phone in a flash mode whose driver works now: a flashing tool may have chosen it
      if (r.state === 'replaced' && autoHeal && !tools.quiet && r.autoRestore !== false) {
        toast('ويندوز بدّل تعريف ' + r.label + '، والحارس رح يرجّعه');
      } else {
        toast((r.state === 'other' ? 'انركّب تعريف تاني لـ ' : 'ويندوز بدّل تعريف ') + r.label + '. لترجّع المحفوظ: تعاريف الجوال ← الحارس');
      }
    }
    if (fresh && loaded.drivers) loadGuard();
  });

  // ---------- phone card ----------
  let selected = '';
  // the card that is shown is of the phone that was chosen last, however long another one takes to answer
  function choose(serial, words) {
    selected = serial;
    for (const r of $('phone-devices').querySelectorAll('.row')) r.classList.toggle('sel', r.dataset.serial === serial);
    fill($('phone-card'), h('div', { class: 'card' }, spin(), words));
  }
  async function loadPhones() {
    const btn = $('phone-refresh'); btn.disabled = true;
    wait($('phone-devices'), 'جاري البحث عن الأجهزة…');
    try {
      const r = await call('phone.list');
      if (!r.adbFound) {
        // the program fetches adb and fastboot from Google by itself; the button only does it now instead of in the background
        fill($('phone-devices'), h('div', { class: 'empty' }, h('b', null, 'أدوات ADB و Fastboot لسّا مش موجودة'),
          'البرنامج بينزّلها لحاله من موقع Google الرسمي أول ما يكون في إنترنت، وبيفحص بصمتها وتوقيعها. ما في شي تنصّبه إنت.',
          h('div', { class: 'actions below' }, h('button', { class: 'primary', on: { click: () =>
            startJob('tools.install', '', 'تنزيل أدوات ADB و Fastboot من Google', loadPhones) } }, 'نزّلها الآن'))));
        return;
      }
      const rows = [];
      for (const d of r.adb) {
        const [k, t] = ADB_STATE[d.state] || ADB_STATE.Unknown;
        rows.push(h('div', { class: 'row' + (selected === d.serial ? ' sel' : ''), 'data-serial': d.serial },
          h('span', { class: 'dot ' + (k === 'plain' ? 'info' : k) }),
          h('div', { class: 'body' },
            h('div', { class: 'title' }, ltr(d.model || d.product || d.serial)),
            h('div', { class: 'sub' }, 'الرقم التسلسلي ', h('span', { class: 'mono' }, d.serial))),
          chip(k, t),
          d.usable ? h('button', { class: 'link', on: { click: () => readCard(d.serial) } }, 'اقرأ البطاقة') : null));
      }
      for (const s of r.fastboot) {
        rows.push(h('div', { class: 'row' + (selected === s ? ' sel' : ''), 'data-serial': s },
          h('span', { class: 'dot info' }),
          h('div', { class: 'body' }, h('div', { class: 'title' }, 'جوال بوضع ', ltr('Fastboot')),
            h('div', { class: 'sub' }, 'الرقم التسلسلي ', h('span', { class: 'mono' }, s))),
          chip('info', 'Fastboot'),
          h('button', { class: 'link', on: { click: () => readFastboot(s) } }, 'اقرأ المعلومات')));
      }
      fill($('phone-devices'), rows.length ? rows : h('div', { class: 'empty' }, h('b', null, 'لا يوجد جوال عبر ADB'),
        'فعّل ', ltr('USB Debugging'), ' من خيارات المطوّر ثم وافق على رسالة السماح في الجوال'));
    } catch (e) {
      fill($('phone-devices'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message));
    } finally { btn.disabled = false; }
  }
  $('phone-refresh').addEventListener('click', loadPhones);

  function kv(label, value, isLtr) {
    const v = value === null || value === undefined || value === '' ? '—' : value;
    return h('div', { class: 'kv' }, h('span', null, label), h('b', null, isLtr && v !== '—' ? ltr(v) : v));
  }
  async function readCard(serial) {
    choose(serial, ' جاري قراءة البطاقة… قد يطلب الجوال السماح');
    try {
      const c = await call('phone.read', { serial });
      if (selected !== serial) return;
      const [lk, lt] = LOCK[c.lock] || LOCK.Unknown;
      fill($('phone-card'), h('div', { class: 'card' },
        h('div', { class: 'card-head' }, h('h2', null, ltr(c.marketName || c.name || serial)), chip(lk, 'البوتلودر ' + lt)),
        h('div', { class: 'grid' },
          kv('الشركة', c.brand, true), kv('الموديل', c.model, true), kv('اسم الجهاز', c.device, true),
          kv('أندرويد', c.android ? c.android + (c.sdk ? '  (SDK ' + c.sdk + ')' : '') : '', true),
          kv('رقم البناء', c.build, true), kv('رقعة الأمان', c.securityPatch, true),
          kv('المعالج', (VENDOR[c.vendor] || '') + (c.chip || c.platform ? '  ' + (c.chip || c.platform) : ''), true),
          kv('المنطقة', c.region, true),
          h('div', { class: 'kv' }, h('span', null, 'IMEI'), h('b', null, c.imei ? ltr(c.imei) : '—', ' ',
            c.imei ? chip(c.imeiValid ? 'ok' : 'bad', c.imeiValid ? 'صحيح' : 'غير صحيح') : null)),
          kv('الروت', c.rooted === null || c.rooted === undefined ? '' : c.rooted ? 'مفعّل' : 'غير مفعّل'),
          kv('البطارية', c.batteryPercent === null || c.batteryPercent === undefined ? '' : c.batteryPercent + '٪'),
          kv('الرقم التسلسلي', c.serial, true)),
        h('div', { class: 'kv wide' }, h('span', null, 'Fingerprint'), h('b', { class: 'mono small' }, c.fingerprint || '—')),
        phoneTools(serial, false)));
    } catch (e) {
      if (selected === serial) fill($('phone-card'), h('div', { class: 'card' }, h('b', null, 'تعذّرت القراءة: '), e.message));
    }
  }
  const REBOOT = {
    adb: [['system', 'تشغيل عادي'], ['recovery', 'الريكفري'], ['bootloader', 'البوتلودر / Fastboot'], ['download', 'وضع التحميل (سامسونج)'], ['edl', 'EDL 9008 (كوالكوم)']],
    fastboot: [['fb-system', 'تشغيل عادي'], ['fb-bootloader', 'إعادة البوتلودر'], ['fb-recovery', 'الريكفري']],
  };
  function phoneTools(serial, fastboot) {
    const sel = h('select', { 'aria-label': 'وضع إعادة التشغيل' }, (fastboot ? REBOOT.fastboot : REBOOT.adb).map(([k, t]) => h('option', { value: k }, t)));
    const result = h('div');
    const reboot = h('button', { class: 'link', on: { click: async () => {
      const label = sel.options[sel.selectedIndex].text;
      if (!window.confirm('إعادة تشغيل الجوال إلى: ' + label + '؟')) return;
      try { const r = await call('phone.reboot', { serial, target: sel.value }); toast(r.ok ? 'أُرسل أمر إعادة التشغيل' : 'لم يقبل الجوال الأمر: ' + (r.lines.join(' ') || '')); }
      catch (e) { toast(e.message); }
    } } }, 'إعادة التشغيل');
    const rows = [h('div', { class: 'actions' }, h('b', null, 'إعادة التشغيل إلى'), sel, reboot)];
    if (!fastboot) {
      const shotBtn = h('button', { class: 'link', on: { click: async () => {
        shotBtn.disabled = true;
        fill(result, spin(), ' جاري أخذ اللقطة…');
        try {
          const r = await call('phone.shot', { serial });
          fill(result, h('div', { class: 'actions' }, h('span', { class: 'muted small' }, 'حُفظت في ', ltr(r.path)),
            h('button', { class: 'link', on: { click: () => call('shell.open', { kind: 'folder', target: r.folder }).catch((e) => toast(e.message)) } }, 'افتح المجلد')),
            h('img', { class: 'shot', src: r.image, alt: 'لقطة شاشة الجوال' }));
        } catch (e) { fill(result, h('span', { class: 'bad-text' }, e.message)); }
        finally { shotBtn.disabled = false; }
      } } }, 'لقطة شاشة');
      const input = h('input', { type: 'text', placeholder: 'getprop ro.product.model', maxlength: 500, spellcheck: 'false', 'aria-label': 'أمر shell' });
      const runShell = async () => {
        const cmd = input.value.trim();
        if (!cmd) return;
        fill(result, spin(), ' جاري التنفيذ…');
        try {
          const r = await call('phone.shell', { serial, cmd });
          fill(result, h('div', { class: 'log' }, h('pre', { class: 'out' }, r.lines.join('\n') || '(لا يوجد ناتج)'),
            r.timedOut ? h('div', { class: 'k-Warn' }, 'انتهت المهلة (60 ثانية)') : null));
        } catch (e) { fill(result, h('span', { class: 'bad-text' }, e.message)); }
      };
      input.addEventListener('keydown', (e) => { if (e.key === 'Enter') runShell(); });
      const reportBtn = h('button', { class: 'link', on: { click: async () => {
        try { const r = await call('report.phone', { serial }); toast('حُفظ التقرير وفُتح للطباعة: ' + r.path); }
        catch (e) { toast(e.message); }
      } } }, 'تقرير للزبون');
      rows.push(h('div', { class: 'actions' }, h('b', null, 'أمر', ' ', ltr('shell')), input, h('button', { class: 'link', on: { click: runShell } }, 'تنفيذ'), shotBtn, reportBtn));
    }
    rows.push(result);
    return h('div', { class: 'phone-tools' }, rows);
  }

  async function readFastboot(serial) {
    choose(serial, ' جاري القراءة…');
    try {
      const c = await call('fastboot.read', { serial });
      if (selected !== serial) return;
      if (!c) throw new Error('أداة fastboot غير موجودة');
      const [lk, lt] = LOCK[c.lock] || LOCK.Unknown;
      fill($('phone-card'), h('div', { class: 'card' },
        h('div', { class: 'card-head' }, h('h2', null, ltr(c.product || serial)), chip(lk, 'البوتلودر ' + lt)),
        h('div', { class: 'grid' }, kv('المنتج', c.product, true), kv('الشريحة الحالية', c.slot, true),
          kv('Anti-Rollback', c.antiRollback, true), kv('Secure', c.secure, true), kv('الرقم التسلسلي', c.serial, true)),
        phoneTools(serial, true)));
    } catch (e) {
      if (selected === serial) fill($('phone-card'), h('div', { class: 'card' }, h('b', null, 'تعذّرت القراءة: '), e.message));
    }
  }

  // ---------- drivers ----------
  async function loadModes() {
    wait($('mode-list'), 'جاري الفحص…');
    try {
      const rows = await call('modes.status');
      const packs = [];
      for (const r of rows) {
        let p = packs.find((x) => x.key === r.pack);
        if (!p) { p = { key: r.pack, name: r.packName, modes: [] }; packs.push(p); }
        p.modes.push(r);
      }
      fill($('mode-list'), packs.map((p) => {
        const miss = p.modes.filter((m) => !m.ready).length;
        return h('div', { class: 'row' },
          h('span', { class: 'dot ' + (miss ? 'warn' : 'ok') }),
          h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(p.name)),
            h('div', { class: 'modes' }, p.modes.map((m) => chip(m.ready ? 'ok' : 'plain', (m.ready ? '✓ ' : '✗ ') + m.label)))),
          miss ? h('button', { class: 'link', on: { click: () => startJob('modes.prepare', p.key, 'تجهيز تعاريف ' + p.name, loadModes) } }, 'جهّز') : chip('ok', 'جاهز'));
      }));
    } catch (e) {
      fill($('mode-list'), h('div', { class: 'empty' }, h('b', null, 'تعذّر الفحص'), e.message));
    }
  }
  $('mode-prep').addEventListener('click', () => startJob('modes.prepare', '', 'تجهيز تعاريف كل أوضاع الجوال', loadModes));

  // ---------- the Alyman driver vault ----------
  const SIG = { Whql: 'ok', Vendor: 'ok', NotSigned: 'warn' };
  async function loadVault() {
    wait($('vault-list'), 'جاري القراءة…');
    try {
      const rows = await call('vault.list');
      fill($('vault-list'), rows.length ? rows.map((v) => h('div', { class: 'row' },
        h('span', { class: 'dot ' + (SIG[v.signature] || 'warn') }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(v.name)),
          h('div', { class: 'sub' }, v.ids + ' معرّف  ·  ' + v.files + ' ملف  ·  ' + when(v.addedAt), v.sample ? ['  ·  ', ltr(v.sample)] : '')),
        chip(SIG[v.signature] || 'warn', v.words),
        h('button', { class: 'link', on: { click: () => {
          if (!window.confirm('شيل «' + v.name + '» من الخزنة؟\n\nالتعاريف يلي انثبّتت منها بتضل بويندوز.')) return;
          startJob('vault.remove', v.name, 'شيل من الخزنة: ' + v.name, loadVault);
        } } }, 'شيل')))
        : h('div', { class: 'empty' }, h('b', null, 'الخزنة فاضية'), 'حط تعاريف أدوات التفليش (SP Flash، QFIL، Research…) أو أي تعريف نادر بمجلد الاستيراد واكبس «استورد»'));
    } catch (e) { fill($('vault-list'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message)); }
  }
  $('vault-inbox').addEventListener('click', () => call('vault.inbox').catch((e) => toast(e.message)));
  $('vault-import').addEventListener('click', () => startJob('vault.import', '', 'استيراد تعاريف للخزنة', () => { loadVault(); loadModes(); }));
  $('vault-verify').addEventListener('click', () => startJob('vault.verify', '', 'فحص سلامة الخزنة', loadVault));

  async function runDrivers() {
    const btn = $('drv-run'); btn.disabled = true;
    wait($('drv-list'), 'جاري فحص التعاريف… قد يأخذ دقيقة');
    try {
      const rows = await call('drivers.health');
      const ok = rows.filter((r) => r.ok).length;
      const missing = rows.filter((r) => !r.ok && !r.infoOnly).length;
      fill($('drv-sum'),
        h('div', { class: 'fact' }, h('span', null, 'عائلة تعاريف سليمة'), h('b', null, ok + ' من ' + rows.length)),
        h('div', { class: 'fact' }, h('span', null, 'ناقصة أو معطّلة'), h('b', { class: missing ? 'bad-text' : null }, missing)));
      fill($('drv-list'), rows.map((r) => {
        const kind = r.ok ? 'ok' : r.infoOnly ? 'info' : 'bad';
        return h('div', { class: 'row' },
          h('span', { class: 'dot ' + kind }),
          h('div', { class: 'body' }, h('div', { class: 'title' }, r.title), h('div', { class: 'sub' }, r.description),
            r.detail ? h('div', { class: 'hint' }, r.detail) : null),
          chip(kind, r.ok ? 'سليم' : r.infoOnly ? 'اختياري' : 'ناقص'),
          !r.ok && r.install ? h('button', { class: 'link', on: { click: () => startInstall(r.key, r.title) } }, 'تثبيت') : null,
          !r.ok && r.key === 'mtp' ? h('button', { class: 'link', on: { click: () => { if (window.confirm('إصلاح MTP الجذري\n\nسيعدّل فلاتر الريجستري ويزيل حزمة MTP تبع سامسونج إذا كانت هي السبب، مع نسخة احتياطية من الاثنين\n\nمتابعة؟')) startJob('repair', 'mtpfix', 'إصلاح MTP الجذري', runDrivers); } } }, 'إصلاح جذري') : null);
      }));
    } catch (e) {
      fill($('drv-list'), h('div', { class: 'empty' }, h('b', null, 'تعذّر الفحص'), e.message));
    } finally { btn.disabled = false; }
  }
  $('drv-run').addEventListener('click', runDrivers);

  const MB = (b) => (b / 1048576).toFixed(b < 10485760 ? 1 : 0) + ' MB';
  async function loadBackups() {
    try {
      const list = await call('backup.list');
      fill($('bak-list'), list.length ? list.map((b) => h('div', { class: 'row' },
        h('span', { class: 'dot info' }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(b.name)),
          h('div', { class: 'sub' }, b.infCount + ' تعريف  ·  ', ltr(MB(b.bytes)))),
        h('button', { class: 'link', on: { click: () => {
          if (!window.confirm('تثبيت كل التعاريف من النسخة ' + b.name + '؟\nقد يأخذ عدة دقائق.')) return;
          startJob('drivers.restore', b.name, 'استرجاع التعاريف', runDrivers);
        } } }, 'استرجاع')))
        : h('div', { class: 'empty' }, h('b', null, 'لا توجد نسخ احتياطية'), 'النسخ تُحفظ في مجلد ', ltr('DriverBackup'), ' بجانب البرنامج'));
    } catch (e) { fill($('bak-list'), h('div', { class: 'empty' }, e.message)); }
  }
  $('bak-run').addEventListener('click', () => startJob('drivers.backup', '', 'نسخ احتياطي للتعاريف', loadBackups));

  // ---------- format and move: is this PC ready, the kit, the disk map, the steps ----------
  const GB = (b) => (b / 1073741824).toFixed(1) + ' GB';
  const SIZE = (b) => (b >= 1073741824 ? GB(b) : b >= 1048576 ? Math.round(b / 1048576) + ' MB' : b > 0 ? '1 MB' : '0 MB');
  const LEVEL = { Ok: 'ok', Info: 'warn', Warn: 'bad' };
  const WIPED = { desktop: 'سطح المكتب', documents: 'المستندات', downloads: 'التنزيلات', pictures: 'الصور', videos: 'الفيديو', music: 'الموسيقى' };
  let kitDrives = null, kitFiles = null;

  async function checkFormat() {
    const btn = $('fmt-run'); btn.disabled = true;
    fill($('fmt-verdict')); fill($('fmt-links'));
    fill($('fmt-rows'), h('div', { class: 'empty' }, spin(), ' عم افحص الكمبيوتر…'));
    try {
      const r = await call('format.check');
      const [bar, mark] = { Ok: ['good', '✔ '], Info: ['warn', ''], Warn: ['bad', '⛔ '] }[r.verdict.level];
      fill($('fmt-verdict'), h('div', { class: 'banner ' + bar }, h('span', null, mark + r.verdict.text)));
      fill($('fmt-rows'), r.rows.map((x) => h('div', { class: 'row' },
        h('span', { class: 'dot ' + LEVEL[x.level] }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, x.title), h('div', { class: 'sub' }, x.detail),
          x.fix ? h('div', { class: 'hint' }, x.fix) : null),
        chip(LEVEL[x.level], x.level === 'Ok' ? 'تمام' : x.level === 'Info' ? 'انتبه' : 'لازم ينحل'))));
      const open = (url) => call('shell.open', { kind: 'url', target: url }).catch((e) => toast(e.message));
      fill($('fmt-links'), h('button', { class: 'link', on: { click: () => open(r.media) } }, 'فلاشة ويندوز 11 من موقع مايكروسوفت'),
        h('button', { class: 'link', on: { click: () => open(r.cpus) } }, 'قائمة المعالجات عند مايكروسوفت'));
      fill($('fmt-map'), r.disks.length ? r.disks.map((d) => h('div', { class: 'card flat map' },
        h('div', { class: 'card-head' }, h('h2', null, 'القرص ', ltr(String(d.number)), '  ·  ', ltr(d.name), '  ·  ', ltr(SIZE(d.bytes))),
          chip(d.windows ? 'warn' : 'plain', d.windows ? 'عليه ويندوز' : d.external ? 'خارجي: اشلحه' : 'لا تلمسه')),
        r.map.filter((l) => l.disk === d.number).map((l) => h('div', { class: 'part' },
          h('span', null, ltr('Partition ' + l.partition)), h('span', null, ltr(SIZE(l.bytes))), h('span', null, l.letter ? ltr(l.letter) : ''), h('span', { class: 'what' }, l.what),
          chip(l.wipe ? 'bad' : 'ok', l.wipe ? 'امسحه' : 'لا تلمسه')))))
        : h('div', { class: 'empty' }, 'ما قدرت اقرأ الأقراص. شوفها من ', ltr('diskmgmt.msc')));
      let n = 0;
      fill($('fmt-steps'), r.steps.map((s) => h('div', { class: 'card' }, h('h2', null, s.when),
        h('ol', { class: 'steps', start: n + 1 }, s.steps.map((t) => { n++; return h('li', null, t); })))));
    } catch (e) {
      fill($('fmt-rows'), h('div', { class: 'empty' }, h('b', null, 'تعذّر الفحص'), e.message));
    } finally { btn.disabled = false; }
  }
  $('fmt-run').addEventListener('click', checkFormat);

  // OneDrive has these already; its folder fills again by itself
  const inCloud = (f) => f.kind === 'home' && f.name.toLowerCase().startsWith('onedrive');
  const kitChosen = () => [...document.querySelectorAll('#fmt-files input:checked')].map((x) => kitFiles.find((f) => f.id === x.dataset.id)).filter(Boolean);
  function wipedName(f) {
    if (f.kind === 'files') return ['ملفات بـ ', ltr('C:\\')];
    if (f.kind === 'homefiles') return ['ملفات بمجلد ', ltr(f.user)];
    if (f.kind === 'root') return [ltr('C:\\' + f.name)];
    return [WIPED[f.kind] || ltr(f.name), ...(f.mine ? [] : [' (', ltr(f.user), ')'])];
  }

  async function loadKit() {
    const btn = $('kit-refresh'); btn.disabled = true;
    kitDrives = null; kitFiles = null;
    fill($('kit-made'));
    fill($('kit-list'), h('div', { class: 'empty' }, spin(), ' جاري قراءة الأقراص…'));
    fill($('fmt-files'), h('div', { class: 'empty' }, spin(), ' عم احسب ملفاتك… ممكن ياخد دقيقة'));
    try {
      const wiped = call('format.contents');
      wiped.catch(() => {});       // told below, unless the drives could not be read either
      const r = await call('kit.targets');
      kitDrives = r;
      drawKits();
      drawDrives();
      kitFiles = await wiped;
      fill($('fmt-files'), kitFiles.length ? kitFiles.map((f) => {
        const cloud = inCloud(f);
        return h('label', { class: 'row' },
          h('input', { type: 'checkbox', checked: !cloud, 'data-id': f.id, on: { change: drawDrives } }),
          h('div', { class: 'body' }, h('div', { class: 'title' }, wipedName(f)),
            h('div', { class: 'sub' }, ltr(f.path), '  ·  ', ltr(String(f.files)), ' ملف'),
            cloud ? h('div', { class: 'hint' }, 'محفوظ بالسحابة وبيرجع لحاله لما تسجّل دخولك بعد الفورمات')
              : f.cloud ? h('div', { class: 'hint' }, ltr(String(f.cloud)), ' ملف منه بالسحابة بس، بيرجع لما تسجّل دخولك بـ ', ltr('OneDrive')) : null),
          chip('plain', ltr(SIZE(f.bytes))));
      }) : h('div', { class: 'empty' }, 'ما في ملفات إلك على قرص ويندوز'));
    } catch (e) {
      const why = h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message);
      if (!kitDrives) fill($('kit-list'), why);
      if (!kitFiles) fill($('fmt-files'), kitDrives ? why : null);
    } finally { btn.disabled = false; drawDrives(); }
  }

  function drawDrives() {
    if (!kitDrives) return;
    const r = kitDrives, chosen = kitFiles ? kitChosen() : [];
    const own = chosen.reduce((sum, f) => sum + f.bytes + f.files * r.perFile, 0), need = r.need + r.margin + own;
    fill($('kit-list'), r.targets.length ? r.targets.map((t) => {
      const fits = t.freeBytes >= need;
      return h('div', { class: 'row' },
        h('span', { class: 'dot ' + (!fits ? 'bad' : t.sameDisk ? 'warn' : 'ok') }),
        h('div', { class: 'body' },
          h('div', { class: 'title' }, ltr(t.root), t.label ? ' ' : '', t.label ? ltr(t.label) : ''),
          h('div', { class: 'sub' }, (t.kind === 'usb' ? 'فلاشة' : 'قرص') + (t.format ? '  ·  ' : ''), t.format ? ltr(t.format) : '', '  ·  فاضي ', ltr(GB(t.freeBytes)), '  ·  الحقيبة بدها حوالي ', ltr(GB(need))),
          t.sameDisk ? h('div', { class: 'hint' }, 'على نفس قرص ويندوز: غلطة وحدة وقت الفورمات بتمسحه. الأأمن هارد خارجي أو فلاشة') : null,
          t.format === 'FAT32' && chosen.length ? h('div', { class: 'hint' }, 'نوعه ', ltr('FAT32'), ': ما بيقبل ملف أكبر من ', ltr('4 GB'), '. إذا في منه، رح قلّك قبل ما ابدأ') : null),
        !kitFiles ? chip('plain', 'عم احسب ملفاتك…')
          : fits ? h('button', { class: 'link', on: { click: () => {
            // what stays behind is named: after the format it is too late to notice
            const left = kitFiles.filter((f) => !chosen.includes(f) && !inCloud(f)).map((f) => wipedName(f).map((x) => x.textContent || x).join(''));
            if (!window.confirm('تجهيز الحقيبة على ' + t.root + '  (حوالي ' + GB(need) + ')\n\n' + (left.length ? '⚠ هدول ما اخترتهم، ورح ينمسحوا مع الفورمات: ' + left.join('، ') + '\n\n' : 'البرنامج والخزنة والأدوات والتعاريف وكل ملفاتك.\n\n') + 'بعد النسخ بينقرأ كل ملف من القرص وبيتقارن بالأصل. حسب الحجم والقرص ممكن ياخد من ربع ساعة لساعة وأكتر.\nسكّر البرامج يلي فاتحة ملفاتك قبل ما تبلّش.\n\nمتابعة؟')) return;
            startJob('kit.create', t.root + '|' + chosen.map((f) => f.id).join(','), 'حقيبة نقل المحل', loadKit);
          } } }, 'جهّز الحقيبة هون') : chip('bad', 'المساحة ما بتكفي'));
    }) : h('div', { class: 'empty' }, h('b', null, 'ما في فلاشة ولا هارد خارجي'), 'وصّل واحد فاضي عليه ', ltr(GB(need)), ' أو أكتر واكبس «حدّث». قرص الويندوز ما بينفع: الفورمات بيمسحه'));
  }

  function drawKits() {
    const kits = kitDrives.kits || [];
    fill($('kit-made'), kits.length ? [h('h2', { class: 'section' }, 'حقائب جاهزة'), h('div', { class: 'list' }, kits.map((k) => h('div', { class: 'row' },
      h('span', { class: 'dot ' + (k.complete ? 'ok' : 'bad') }),
      h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(k.folder)),
        h('div', { class: 'sub' }, k.machine ? ['من ', ltr(k.machine), '  ·  '] : '', ltr(stamp(k.created)), k.files ? ['  ·  ', ltr(String(k.files)), ' ملف  ·  ', ltr(SIZE(k.bytes))] : ''),
        k.complete ? null : h('div', { class: 'hint' }, k.machine ? 'ناقصة، أو من إصدار قديم ما كان يفحصها: اعمل وحدة جديدة' : 'انقطعت بنص الشغل: ما بتنفع، امسح مجلدها')),
      k.files ? h('button', { class: 'link', on: { click: () => startJob('kit.verify', k.folder, 'فحص الحقيبة') } }, 'افحص الحقيبة') : null)))] : null);
  }
  $('kit-refresh').addEventListener('click', loadKit);

  // ---------- network stick: drivers for a customer's PC that has no internet ----------
  async function loadNet() {
    const btn = $('net-refresh'); btn.disabled = true;
    wait($('net-list'), 'جاري قراءة الأقراص…');
    try {
      const r = await call('netstick.targets');
      fill($('net-list'), r.targets.length ? r.targets.map((t) => {
        const fits = t.made || t.freeBytes >= r.need;
        return h('div', { class: 'row' },
          h('span', { class: 'dot ' + (t.made ? 'ok' : fits ? '' : 'warn') }),
          h('div', { class: 'body' },
            h('div', { class: 'title' }, ltr(t.root), t.label ? ' ' : '', t.label ? ltr(t.label) : ''),
            h('div', { class: 'sub' }, (t.kind === 'usb' ? 'فلاشة' : 'قرص') + '  ·  فاضي ', ltr(GB(t.freeBytes)),
              t.made ? ['  ·  عليها ', ltr(String(t.packages)), ' حزمة تعاريف  ·  تاريخها ', ltr(String(t.made).slice(0, 10))] : ['  ·  بدها حوالي ', ltr(GB(r.need))]),
            t.needs ? h('div', { class: 'hint' }, 'سجّلت ', ltr(String(t.needs)), ' كرت ما كان إله تعريف عليها: جدّدها وبينجاب') : null),
          fits ? h('button', { class: 'link', on: { click: () => {
            if (!window.confirm((t.made ? 'تجديد الفلاشة ' : 'تجهيز الفلاشة ') + t.root + '\n\nبينكتب عليها مجلد ALYMAN-NET بس، وملفاتك التانية ما بتنلمس.'
              + (t.made ? '\nبينفحص يلي عليها، وبينكتب بس الناقص أو يلي تغيّر.' : '\nبينزّل ' + r.packages + ' حزمة تعاريف من مايكروسوفت. ممكن ياخد كم دقيقة.') + '\n\nمتابعة؟')) return;
            startJob('netstick.create', t.root, 'فلاشة تعاريف الشبكة', loadNet);
          } } }, t.made ? 'جدّد الفلاشة' : 'جهّز الفلاشة هون') : chip('warn', 'المساحة ما بتكفي'));
      }) : h('div', { class: 'empty' }, h('b', null, 'ما في فلاشة'), 'وصّل فلاشة فاضي عليها ', ltr(GB(r.need)), ' أو أكثر واكبس «حدّث الأقراص»'));
    } catch (e) {
      fill($('net-list'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message));
    } finally { btn.disabled = false; }
  }
  $('net-refresh').addEventListener('click', loadNet);

  async function checkKit() {
    try {
      const k = await call('kit.status');
      if (!k || !k.needsRestore) { $('kit-banner').hidden = true; return; }
      fill($('kit-text'), 'هالنسخة من حقيبة نقل من ', ltr(k.machine), ' بتاريخ ', ltr(String(k.created).slice(0, 10)),
        ': بالخزنة ', ltr(String(k.vaultPackages)), ' حزمة', k.drivers ? '، وكل تعاريف الكمبيوتر القديم' : '',
        '، و', ltr(String(k.tools)), ' أداة محل. ركّب المحل على هالكمبيوتر بضغطة');
      $('kit-banner').hidden = false;
    } catch (_) { /* the banner is a shortcut only */ }
  }
  $('kit-restore').addEventListener('click', async () => {
    if (!window.confirm('تركيب المحل على هالكمبيوتر\n\nبيركّب البرنامج على C:\\ALYMAN، بيرجّع ملفاتك لمكانها (وما بيمسح شي موجود)، وبيرجّع الخزنة والتعاريف، وبيقلّك أي أدوات محل لسا ما انصّبت. ممكن ياخد نص ساعة. خلّي الحقيبة موصولة لتخلص.\n\nمتابعة؟')) return;
    $('kit-banner').hidden = true;
    if (!await startJob('kit.restore', '', 'تركيب المحل', checkKit)) checkKit();
  });

  // ---------- driver conflict cleaner ----------
  const CLEAN = { Broken: ['bad', 'معطوب'], Old: ['warn', 'نسخة قديمة'], Ghost: ['plain', 'شبح'] };
  function cleanCount() {
    const n = document.querySelectorAll('#cln-list input:checked').length;
    $('cln-count').textContent = n ? 'محدد ' + n : '';
    $('cln-apply').disabled = n === 0;
  }
  async function scanClean() {
    const btn = $('cln-scan'); btn.disabled = true; $('cln-actions').hidden = true;
    fill($('cln-list'), h('div', { class: 'card' }, spin(), ' جاري فحص مخزن التعاريف… قد يأخذ دقيقة'));
    try {
      const items = await call('clean.scan');
      if (!items.length) { fill($('cln-list'), h('div', { class: 'empty' }, h('b', null, 'نظيف'), 'لا يوجد تعاريف مكرّرة ولا معطوبة ولا أجهزة شبح')); return; }
      fill($('cln-list'), items.map((it) => {
        const [kind, label] = CLEAN[it.kind] || CLEAN.Ghost;
        return h('label', { class: 'row' },
          h('input', { type: 'checkbox', checked: true, 'data-id': it.id, on: { change: cleanCount } }),
          h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(it.title)), h('div', { class: 'sub' }, ltr(it.detail))),
          chip(kind, label));
      }));
      $('cln-actions').hidden = false; cleanCount();
    } catch (e) {
      fill($('cln-list'), h('div', { class: 'empty' }, h('b', null, 'تعذّر الفحص'), e.message));
    } finally { btn.disabled = false; }
  }
  $('cln-scan').addEventListener('click', scanClean);
  $('cln-apply').addEventListener('click', async () => {
    const ids = [...document.querySelectorAll('#cln-list input:checked')].map((x) => x.dataset.id);
    if (!ids.length) return;
    if (!window.confirm('رح ينشال ' + ids.length + ' عنصر.\n\nقبلها: نقطة استعادة، ونسخة احتياطية من كل تعريف بينشال. ويندوز بيرفض حذف أي تعريف مستعمل.\n\nمتابعة؟')) return;
    $('cln-actions').hidden = true;
    if (!await startJob('drivers.clean', ids.join(','), 'تنظيف التعاريف المتضاربة', scanClean)) $('cln-actions').hidden = false;
  });

  // ---------- the weekly copy of the shop on another disk ----------
  const BACKUP = { None: ['bad', 'ما في نسخة'], Off: ['plain', 'مطفية'], Good: ['ok', 'محميّة'], Warn: ['warn', 'انتبه'], Bad: ['bad', 'بدها إيدك'] };
  let backup = null;
  function drawBackup(r) {
    backup = r;
    const c = r.choice, [kind, label] = BACKUP[r.state.level] || BACKUP.None;
    $('bk-run').disabled = !c || !c.there || r.state.running;
    fill($('bk-state'), h('div', { class: 'card' },
      h('div', { class: 'card-head' }, h('h2', null, r.state.title), r.state.running ? h('span', { class: 'chip info' }, spin(), ' عم ينتسخ هلّق لحاله') : chip(kind, label)),
      h('p', { class: 'muted' }, r.state.words),
      c ? h('div', { class: 'grid' },
        h('div', { class: 'kv' }, h('span', null, 'القرص'), h('b', null, c.disk, ' ', c.there ? chip('ok', 'موصول') : chip('plain', 'مش موصول'))),
        kv('آخر نسخة كاملة', c.at ? when(c.at) : 'لسّا ما في'),
        c.at ? h('div', { class: 'kv' }, h('span', null, 'فيها'), h('b', null, ltr(String(c.files)), ' ملف  ·  ', ltr(SIZE(c.bytes)))) : null,
        c.folder ? kv('المجلد', c.folder, true) : null) : null,
      c ? h('div', { class: 'actions below' },
        h('label', { class: 'toggle' }, h('input', { type: 'checkbox', id: 'bk-on', checked: c.on, on: { change: (e) => setBackup('backup.set', { on: e.target.checked }) } }), ' كل أسبوع لحالها'),
        c.folder ? h('button', { class: 'link', on: { click: () => call('shell.open', { kind: 'folder', target: c.folder }).catch((e) => toast(e.message)) } }, 'افتح المجلد') : null) : null));
    fill($('bk-disks'), r.targets.length ? r.targets.map((t) => {
      const mine = c && c.root === t.root, fits = t.freeBytes >= r.size + 536870912;
      return h('div', { class: 'row' },
        h('span', { class: 'dot ' + (mine ? 'ok' : t.sameDisk || !fits ? 'bad' : '') }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, t.name),
          h('div', { class: 'sub' }, (t.kind === 'usb' ? 'فلاشة' : 'هارد') + (t.format ? '  ·  ' : ''), t.format ? ltr(t.format) : '', '  ·  فاضي ', ltr(GB(t.freeBytes)), '  ·  النسخة بدها حوالي ', ltr(SIZE(r.size))),
          t.sameDisk ? h('div', { class: 'hint' }, 'قسم من نفس القرص يلي عليه المحل: إذا خرب بيروحوا الاتنين سوا') : null),
        mine ? chip('ok', 'القرص المعتمد') : t.sameDisk ? chip('plain', 'ما بينفع') : !fits ? chip('bad', 'المساحة ما بتكفي')
          : h('button', { class: 'link', on: { click: async () => {
            if (!window.confirm('اعتماد القرص ' + t.name + ' لنسخة المحل\n\nبينعمل عليه مجلد ALYMAN-Backup، وملفاتك التانية ما بتنلمس. وسجل الزبائن فيه أسماء زباين: خلّي هالقرص إلك ولمحلك بس.\n\nبتبلّش أول نسخة هلّق. متابعة؟')) return;
            if (await setBackup('backup.choose', { root: t.root })) startJob('backup.run', '', 'نسخة المحل الأسبوعية', loadBackup);
          } } }, 'اعتمد هالقرص وانسخ'));
    }) : h('div', { class: 'empty' }, h('b', null, 'ما في قرص تاني موصول'), 'وصّل هارد خارجي أو فلاشة فاضي عليها ', ltr(GB(r.size + 536870912)), ' أو أكتر واكبس «حدّث»'));
    fill($('bk-copies'), r.copies.length ? [h('h2', { class: 'section' }, 'النسخ الموجودة على الأقراص'), h('div', { class: 'list' }, r.copies.map((k) => h('div', { class: 'row' },
      h('span', { class: 'dot ' + (k.finished ? 'ok' : 'warn') }),
      h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(k.folder)),
        h('div', { class: 'sub' }, 'من ', ltr(k.machine), '  ·  ', k.finished ? when(k.finished) : 'ما خلصت', k.files ? ['  ·  ', ltr(String(k.files)), ' ملف  ·  ', ltr(SIZE(k.bytes))] : ''),
        k.mine ? null : h('div', { class: 'hint' }, 'من كمبيوتر تاني، أو من قبل الفورمات')),
      h('button', { class: 'link', on: { click: () => startJob('backup.check', k.folder, 'فحص نسخة المحل', loadBackup) } }, 'افحص'),
      h('button', { class: 'link', on: { click: () => {
        if (window.confirm('رجوع بيانات المحل من هالنسخة\n\n' + k.folder + '\n\nسجل الزبائن وقائمة الأدوات والخزنة: بينضاف عليهم الناقص بس. وأي ملف تاني مختلف هون بينبدّل بيلي بالنسخة، والقديم بينحفظ بمجلد Backups.\n\nمتابعة؟'))
          startJob('backup.return', k.folder, 'رجوع بيانات المحل', loadBackup);
      } } }, 'رجّع'))))] : null);
  }
  async function loadBackup() {
    const btn = $('bk-refresh'); btn.disabled = true;
    if (!backup) fill($('bk-state'), h('div', { class: 'card' }, spin(), ' جاري قراءة الأقراص…'));
    try { const r = await call('backup.status'); drawBackup(r); tellBackup(r.state); }
    catch (e) { fill($('bk-state'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message)); }
    finally { btn.disabled = false; }
  }
  async function setBackup(cmd, args) {
    try { const r = await call(cmd, args); drawBackup(r); tellBackup(r.state); return true; } catch (e) { toast(e.message); loadBackup(); return false; }
  }
  // ✕ puts a notice off for a week, but only what it said: when things get worse it comes back at once
  // what: the things the notice is about. It stays away while it is about nothing else
  function putOff(key, what) {
    try { localStorage.setItem(key, Date.now() + '|' + JSON.stringify(what)); } catch (_) { /* only until the next start */ }
  }
  function isPutOff(key, what) {
    let was = '';
    try { was = localStorage.getItem(key) || ''; } catch (_) { /* it is said again, that is all */ }
    const cut = was.indexOf('|'), at = Number(was.slice(0, Math.max(cut, 0)));
    if (!(at > Date.now() - 7 * 864e5 && at <= Date.now())) return false;
    try { const then = JSON.parse(was.slice(cut + 1)); return what.every((w) => then.includes(w)); } catch (_) { return false; }
  }
  // on the first page, until it is done or put off. Its words count the days, its title does not
  let backupSays = [];
  function tellBackup(s) {
    shop = s; drawFacts();
    backupSays = [s.level + ' ' + s.about];
    $('bk-notice-text').textContent = s.title + ': ' + s.words;
    $('bk-notice').hidden = s.running || s.level === 'Good' || s.level === 'Off' || isPutOff('backup-later', backupSays);
  }
  $('bk-notice-x').addEventListener('click', () => { $('bk-notice').hidden = true; putOff('backup-later', backupSays); });
  $('bk-notice-go').addEventListener('click', () => show('backup'));
  $('bk-refresh').addEventListener('click', loadBackup);
  $('bk-run').addEventListener('click', () => startJob('backup.run', '', 'نسخة المحل الأسبوعية', loadBackup));
  onEvent('backup', (s) => { tellBackup(s); if (!$('page-backup').hidden) loadBackup(); });
  setTimeout(() => call('backup.state').then(tellBackup).catch(() => {}), 1500);

  // ---------- the running job, at the foot of the window ----------
  // jobId is null between asking the app to start a job and getting its id back: a quick job can
  // send its first lines (or even finish) before that reply arrives, so those events must not be dropped.
  let jobId = 0;
  let jobAfter = null;
  let jobLast = 0;     // the number of the last line shown: a line that came with the state is not shown twice
  let jobText = '';
  const jobBusy = () => !$('job').hidden && !$('job-stop').hidden;
  function fold(on) { $('job').classList.toggle('folded', on); $('job-fold').setAttribute('aria-expanded', !on); }
  // the one line beside the title when the panel is folded: the stage that runs, or the last line
  function jobNow() {
    const n = steps.id === jobId ? steps.list.findIndex((s) => s.state === 'Running') : -1;
    $('job-now').textContent = n < 0 ? jobText : 'الخطوة ' + (n + 1) + ' من ' + steps.list.length + ': ' + steps.list[n].title + (steps.list[n].detail ? ' · ' + steps.list[n].detail : '');
  }
  function openPanel(title, folded) {
    $('job').hidden = false;
    $('job-title').textContent = title;
    fill($('job-log')); fill($('job-links'));
    $('job-stop').hidden = false; $('job-close').hidden = true;
    $('job-ic').className = 'mark Running'; fill($('job-ic'), spin());
    jobLast = 0; jobText = '';
    fold(!!folded); jobNow();
  }
  // one job at a time: a second one is refused here, before the running job's panel is touched
  // (resetting it would drop the running job's lines and hide its Stop button). True when it started.
  async function startJob(task, arg, title, after, folded) {
    if (jobBusy() || jobId === null) {
      toast('في مهمة شغّالة هلّق. استنّى لتخلص، أو اكبس «إيقاف»');
      return false;
    }
    jobId = null; jobAfter = after || null;
    openPanel(title, folded);
    try { const r = await call('job.start', { task, arg, title }); if (jobId === null) jobId = r.id; return true; }
    catch (e) {
      // one of the program's own jobs started in the same moment: its panel is the one that is open now
      if (jobId !== null) { toast(e.message); return false; }
      jobId = 0; fold(false); jobLine({ kind: 'Bad', text: e.message }); closeable(false); return false;
    }
  }
  function closeable(ok) {
    $('job-stop').hidden = true; $('job-close').hidden = false;
    $('job-ic').className = 'mark ' + (ok ? 'Done' : 'Warn'); fill($('job-ic'), icon(ok ? 'check' : 'warn'));
  }
  // the panel of a job this page did not start: one the program started by itself, or one that ran before the page opened
  function openJob(d) {
    jobId = d.id; jobAfter = null;
    const staged = d.steps && d.steps.length > 0;
    if (staged) steps = { id: d.id, list: d.steps };
    openPanel(d.title, staged);
    for (const l of d.lines || []) jobLine(l);
    if (staged) { drawAll(); jobNow(); }
    if (d.lines && !d.running) endJob(d);
  }
  onEvent('jobstart', (d) => { openJob(d); jobAfter = () => { if (loaded.drivers) loadGuard(); }; });
  const startInstall = (key, title) => startJob('driver.install', key, 'تثبيت: ' + title, runDrivers);
  const mine = (id) => { if (jobId === null) jobId = id; return id === jobId; };
  function jobLine(d) {
    if (d.n) { if (d.n <= jobLast) return; jobLast = d.n; }
    const log = $('job-log'), atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
    log.append(h('div', { class: 'k-' + d.kind }, d.text));
    if (atEnd) log.scrollTop = log.scrollHeight;          // somebody who reads higher up is not pulled down
    jobText = d.text.trim(); jobNow();
  }
  // until the program told which job runs, its lines wait: they belong to a panel that is not open yet
  let early = [];
  onEvent('job', (d) => { if (early) early.push(['job', d]); else if (mine(d.id)) jobLine(d); });
  onEvent('jobdone', (d) => { if (early) early.push(['jobdone', d]); else if (mine(d.id)) endJob(d); });
  function endJob(d) {
    if (!$('job-close').hidden) return;      // already shown as ended
    closeable(d.ok);
    jobLine({ kind: d.ok ? 'Ok' : 'Warn', text: d.ok ? 'انتهت المهمة بنجاح' : 'انتهت المهمة' });
    if (d.restartNeeded) jobLine({ kind: 'Note', text: 'أعد تشغيل الكمبيوتر لإكمال التثبيت' });
    fill($('job-links'), (d.links || []).map((l) => h('button', { class: 'link', on: { click: () =>
      call('shell.open', { kind: l.kind, target: l.target }).catch((e) => toast(e.message)) } }, l.label)));
    if (steps.id === jobId && steps.list.length) look = null;       // what it knew before the job is over
    drawAll(); lookSoon(400);
    // also after a job that failed or was stopped half way: what it did change must be seen
    if (jobAfter) jobAfter();
  }
  $('job-stop').addEventListener('click', () => call('job.stop').catch(() => {}));
  $('job-close').addEventListener('click', () => {
    $('job').hidden = true;
    if (steps.id === jobId && steps.list.length) { steps = { id: 0, list: [] }; drawAll(); }
  });
  $('job-fold').addEventListener('click', () => { fold(!$('job').classList.contains('folded')); $('job-log').scrollTop = $('job-log').scrollHeight; });

  // ---------- Defender review (read-only) ----------
  const THREAT = { Danger: ['bad', 'فيروس حقيقي'], Remote: ['bad', 'تحكّم عن بعد'], Suspect: ['warn', 'مشكوك فيه'],
    ShopTool: ['info', 'أداة محل'], Unwanted: ['plain', 'غير مرغوب'] };
  async function loadSecurity() {
    const btn = $('sec-run'); btn.disabled = true;
    wait($('sec-list'), 'عم اقرأ من Defender…');
    try {
      const r = await call('security.review');
      const st = r.status;
      const yesNo = (v) => (v ? 'شغّالة' : 'مطفية');
      fill($('sec-status'), st.available ? h('div', { class: 'card flat' }, h('div', { class: 'grid' },
        h('div', { class: 'kv' }, h('span', null, 'Defender'), h('b', { class: st.antivirusOn ? null : 'bad-text' }, yesNo(st.antivirusOn))),
        h('div', { class: 'kv' }, h('span', null, 'الحماية الفورية'), h('b', { class: st.realTimeOn ? null : 'bad-text' }, yesNo(st.realTimeOn))),
        h('div', { class: 'kv' }, h('span', null, 'الحماية من التلاعب'), h('b', null, yesNo(st.tamperProtected))),
        h('div', { class: 'kv' }, h('span', null, 'آخر تحديث لقاعدة الفيروسات'), h('b', null, ltr(stamp(st.signaturesUpdated)))))) :
        h('div', { class: 'empty' }, h('b', null, 'ما قدرت اقرأ Defender'), 'ممكن يكون في برنامج حماية تاني مكانه، أو Defender مطفي'));

      const rank = { Danger: 0, Remote: 1, Suspect: 2, ShopTool: 3, Unwanted: 4 };
      const order = (d) => (d.kind === 'Danger' && !d.active ? 5 : rank[d.kind]);   // dealt-with viruses go last
      const list = r.detections.slice().sort((a, b) => (order(a) - order(b)) || ((b.at || '') > (a.at || '') ? 1 : -1));
      fill($('sec-list'), list.length ? list.map((d) => {
        let [k, t] = THREAT[d.kind] || THREAT.Suspect;
        // a real virus Defender already dealt with is history, not an alarm
        const done = d.kind === 'Danger' && !d.active;
        if (done) [k, t] = ['ok', 'Defender خلّص منه'];
        const count = [d.times > 1 ? 'انكشف ' + d.times + ' مرة' : '', d.fileCount > 1 ? 'على ' + d.fileCount + ' ملف' : ''].filter(Boolean).join(' · ');
        return h('div', { class: 'row' }, h('span', { class: 'dot ' + (k === 'plain' ? 'info' : k) }),
          h('div', { class: 'body' },
            h('div', { class: 'title' }, d.title),
            h('div', { class: 'sub' }, ltr(d.name), '  ·  آخر حالة: ', d.status, d.at ? ['  ·  ', ltr(stamp(d.at))] : '', d.severity ? '  ·  الخطورة: ' + d.severity : ''),
            count ? h('div', { class: 'sub' }, count) : null,
            d.files.length ? h('div', { class: 'sub mono' }, d.files.map((f) => h('div', { class: d.present.includes(f) ? 'bad-text' : null }, f))) : null,
            d.fileCount > d.files.length ? h('div', { class: 'sub' }, 'وغيرهم ' + (d.fileCount - d.files.length) + ' ملف') : null,
            d.present.length ? h('div', { class: 'sub bad-text' }, 'Defender فشل ينضّفه ولسّا موجود: ', d.present.length === 1 ? 'الملف' : d.present.length + ' ملفات', ' بالأحمر فوق') : null,
            done ? h('div', { class: 'sub ok-text' }, 'سجل قديم: Defender نضّف أو شال كل ملف لقاه فيه. الملف «المنضّف» بيضل بمكانه بس صار سليم.') : null,
            done ? null : h('div', { class: 'hint' }, d.advice)),
          d.active ? chip('bad', 'إصابة نشطة') : null,
          chip(k, t));
      }) : h('div', { class: 'empty' }, h('b', null, 'ما في إنذارات بآخر ' + r.days + ' يوم'), 'Defender ما لقى شي'));
      // a real virus still on this PC: say it on top, with the one place to clean it
      $('sec-infected').hidden = !r.infected;
      $('sec-infected-text').textContent = r.infected ? 'في ' + (r.infected === 1 ? 'فيروس حقيقي' : r.infected + ' فيروسات حقيقية') +
        ' لسّا على هالكمبيوتر. اعمل فحص «Microsoft Defender Offline» من «خيارات الفحص»، بعدين فحص كامل. وحقيبة نقل المحل موقوفة لحتى يتنضّف، حتى ما ينتقل الفيروس.' : '';

      fill($('sec-remote'), r.remote.length ? r.remote.map((x) => h('div', { class: 'row' }, h('span', { class: 'dot ' + (x.running ? 'warn' : 'info') }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(x.product)), h('div', { class: 'sub' }, ltr(x.service)),
          h('div', { class: 'hint' }, 'برنامج بيخلّي حدا يتحكّم بالكمبيوتر من بعيد. إذا إنت ركّبته وبتعرفه، عادي. إذا لأ: افصل الإنترنت، شيله من «الإعدادات ← التطبيقات»، وغيّر كلمات السر من جهاز تاني.')),
        x.running ? chip('warn', 'شغّال هلّق') : chip('plain', 'مش شغّال'),
        x.startsWithWindows ? chip('warn', 'بيقلع مع ويندوز') : null))
        : h('div', { class: 'empty' }, h('b', null, 'ما في برامج تحكّم عن بعد معروفة'), 'ما لقيت AnyDesk ولا TeamViewer ولا Chrome Remote Desktop ولا غيرهم كخدمة على هالكمبيوتر'));

      fill($('sec-excl'), r.exclusions.length ? r.exclusions.map((x) => h('div', { class: 'row' }, h('span', { class: 'dot ' + (x.risky ? 'bad' : 'ok') }),
        h('div', { class: 'body' }, h('div', { class: 'title mono' }, x.value),
          h('div', { class: 'sub' }, { path: 'مجلد أو ملف', process: 'برنامج', extension: 'نوع ملفات' }[x.kind] || x.kind),
          h('div', { class: 'hint' }, x.why)),
        x.risky ? chip('bad', 'واسع وخطر') : chip('ok', 'محدود')))
        : h('div', { class: 'empty' }, h('b', null, 'ما في استثناءات'), 'Defender بيفحص كل شي'));

      const bad = r.infected + r.detections.filter((d) => d.kind === 'Remote').length
        + r.exclusions.filter((x) => x.risky).length + (st.available && !st.realTimeOn ? 1 : 0);
      $('tab-n-security').textContent = bad;
      $('tab-n-security').hidden = bad === 0;
    } catch (e) {
      fill($('sec-list'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message));
    }
    btn.disabled = false;
  }
  $('sec-run').addEventListener('click', loadSecurity);
  $('sec-open').addEventListener('click', () => call('security.open').catch((e) => toast(e.message)));

  // ---------- PC ----------
  const MEDIA = { HDD: 'قرص ميكانيكي HDD', SSD: 'قرص SSD', SCM: 'SCM', '': '' };
  const READY = { Ok: ['ok', 'سليم'], Info: ['info', 'معلومة'], Warn: ['warn', 'انتبه'] };
  async function loadReadiness() {
    try {
      const r = await call('pc.readiness');
      fill($('pc-ready'), r.rows.map((x) => {
        const [kind, label] = READY[x.level] || READY.Info;
        return h('div', { class: 'row' }, h('span', { class: 'dot ' + kind }),
          h('div', { class: 'body' }, h('div', { class: 'title' }, x.title), h('div', { class: 'sub' }, x.detail),
            x.fix ? h('div', { class: 'hint' }, x.fix) : null),
          chip(kind, label));
      }));
    } catch (e) { fill($('pc-ready'), h('div', { class: 'empty' }, e.message)); }
  }

  // a driver Windows refused (48, 52): which one, why, the safe steps, and the last resort with what it costs
  function blockedView(b) {
    return h('div', { class: 'blocked' },
      h('div', { class: 'b-title' }, b.title),
      h('div', { class: 'b-why' }, b.why),
      h('ol', null, b.steps.map((s) => h('li', null, s))),
      b.lastResort ? h('details', null, h('summary', null, 'آخر حل، إذا ما في بديل أبداً'),
        h('div', null, b.lastResort), h('div', { class: 'b-cost' }, '⚠ ' + b.lastResortCost)) : null);
  }

  // ---------- old drivers and Windows' driver policy ----------
  const FATE = { Stopped: 'bad', WillStop: 'bad', NotSigned: 'warn', Unread: 'warn', Listed: 'ok', Microsoft: 'ok', Windows: 'ok' };
  const MODE = { NotHere: ['ok', 'توقّع لويندوز 11'], NotYet: ['ok', 'مش مفعّلة'], Evaluation: ['warn', 'وضع التقييم'], Enforced: ['bad', 'مفعّلة'] };
  function policyRow(d) {
    const no = d.missing.length ? ['ما في لهلّق بديل موقّع لـ: ', d.missing.map((m, i) => [i ? '، ' : '', h('bdi', null, m)]), d.missingCount > d.missing.length ? ' وغيرهن' : ''] : null;
    return h('div', { class: 'row' }, h('span', { class: 'dot ' + (d.risk && d.replacement && !d.missing.length ? 'warn' : FATE[d.fate] || 'warn') }),
      h('div', { class: 'body' },
        h('div', { class: 'title' }, ltr(d.name), d.loose ? ' · جابه برنامج' : [' · ', ltr(d.cls)]),
        h('div', { class: 'sub' }, ltr([d.published, d.version ? 'v' + d.version : '', d.files.join(', ')].filter(Boolean).join(' · ')), d.signer && d.signer !== d.name ? ['  ·  موقّع من ', ltr(d.signer)] : null),
        d.recorded ? h('div', { class: 'hint' }, 'ويندوز نفسه سجّل إنه مخالف للسياسة') : null,
        d.replacement ? h('div', { class: 'hint' }, 'بديله الموقّع موجود بويندوز: ', ltr(d.replacement)) : null,
        d.risk && d.phone && no ? h('div', { class: 'hint' }, no) : null,
        d.risk && !d.phone ? h('div', { class: 'hint' }, 'مو تعريف جوال: بديله نسخة أحدث من موقع الشركة أو البرنامج يلي جابه') : null),
      chip(FATE[d.fate] || 'warn', d.word));
  }
  async function loadPolicy() {
    const btn = $('policy-run'); btn.disabled = true;
    fill($('policy'), h('div', { class: 'empty' }, spin(), ' عم اقرأ التعاريف ولائحة مايكروسوفت…'));
    try {
      const r = await call('drivers.policy');
      const of = (...f) => r.drivers.filter((d) => f.includes(d.fate));
      const risk = r.drivers.filter((d) => d.risk), listed = of('Listed'), odd = of('NotSigned', 'Unread'), good = of('Microsoft', 'Windows');
      const ready = risk.filter((d) => d.replacement && !d.missing.length).length;
      const group = (title, list, open) => list.length ? h('details', open ? { open: '' } : null, h('summary', null, title + ' (' + list.length + ')'), h('div', { class: 'list' }, list.map(policyRow))) : null;
      const [kind, word] = MODE[r.mode] || MODE.NotYet;
      $('policy-prepare').hidden = !r.open;
      fill($('policy'),
        h('div', { class: 'card flat policy-card' },
          h('div', { class: 'card-head' }, h('b', null, r.title), chip(kind, word)),
          h('p', { class: 'muted' }, r.words),
          h('div', { class: 'grid' },
            h('div', { class: 'kv' }, h('span', null, r.mode === 'Enforced' ? 'ما بتشتغل' : 'رح توقف'), h('b', { class: risk.length ? 'bad-text' : null }, risk.length)),
            h('div', { class: 'kv' }, h('span', null, 'بديلها الموقّع جاهز'), h('b', null, ready)),
            h('div', { class: 'kv' }, h('span', null, 'قديمة ومسموحة'), h('b', null, listed.length))),
          risk.length ? h('ol', { class: 'plan' },
            r.open ? h('li', null, 'اكبس «جهّز البدائل الموقّعة»: بينجاب لكل وضع جوال تعريف موقّع من مايكروسوفت، والقديم بيضل مكانه') : null,
            risk.some((d) => !d.phone) ? h('li', null, 'الدونغلات والبرامج: نزّل أحدث نسخة من موقع الشركة صاحبتها') : null,
            h('li', null, 'لا تطفّي حماية ويندوز لتمشّي تعريف قديم: هيك الكمبيوتر كله بيصير مكشوف')) : null,
          h('div', { class: 'hint' }, 'هالكمبيوتر: ', h('bdi', { dir: 'rtl', class: 'rtl' }, r.windows), '. ', r.list.own ? 'الحكم من لائحة هالويندوز نفسه (' : 'الحكم من لائحة مايكروسوفت يلي مع البرنامج (', ltr(r.list.version + (r.list.day ? ' · ' + r.list.day : '')), ')  ',
            h('button', { class: 'link', on: { click: () => call('shell.open', { kind: 'url', target: r.page }).catch((e) => toast(e.message)) } }, 'صفحة مايكروسوفت عن السياسة'))),
        risk.length ? h('div', { class: 'list' }, risk.map(policyRow)) : h('div', { class: 'empty' }, h('b', null, 'ولا تعريف عندك بيوقف'), 'كل تعاريفك موقّعة من مايكروسوفت أو على لائحة السماح تبعها'),
        group('ما انقرأت أو بلا توقيع', odd, true), group('قديمة، بس على لائحة السماح: بتكمّل', listed), group('الحديثة وتعاريف ويندوز', good));
    } catch (e) { fill($('policy'), h('div', { class: 'empty' }, h('b', null, 'تعذّر الفحص'), e.message)); }
    btn.disabled = false;
  }
  $('policy-run').addEventListener('click', loadPolicy);
  $('policy-prepare').addEventListener('click', () => startJob('policy.prepare', '', 'تجهيز البدائل الموقّعة', loadPolicy));
  // on the first page only when something has to be done now or soon; put off for a week by its ✕
  let policySays = [];
  function tellPolicy(s) {
    policySays = s.about || [];
    $('policy-notice-text').textContent = s.words;
    $('policy-notice').hidden = !s.words || isPutOff('policy-later', policySays);
  }
  $('policy-notice-x').addEventListener('click', () => { $('policy-notice').hidden = true; putOff('policy-later', policySays); });
  $('policy-notice-go').addEventListener('click', () => { show('pc', 'ready'); loadPolicy(); });
  onEvent('policy', tellPolicy);
  setTimeout(() => call('policy.state').then(tellPolicy).catch(() => {}), 4500);

  // ---------- the shop's programs, from their makers' own sites ----------
  const PROG_GROUP = [['Base', 'أساسيات أدوات التفليش', 'أغلب أدوات التفليش ما بتفتح بدون هدول'], ['Phone', 'برامج الجوالات', ''], ['General', 'برامج عامة', ''],
    ['Remote', 'التحكّم عن بعد', 'أي حدا معه الرقم والكلمة بيدخل على كمبيوترك: نصّب بس يلي بتشتغل عليه']];
  const openUrl = (url) => call('shell.open', { kind: 'url', target: url }).catch((e) => toast(e.message));
  function progCount() {
    const n = document.querySelectorAll('#prog-list input:checked').length;
    $('prog-install').textContent = 'نصّب المحدد' + (n ? ' (' + n + ')' : '');
    $('prog-install').disabled = n === 0;
  }
  function progRow(p) {
    const here = p.state === 'Here';
    const mark = here ? ['ok', p.version ? ['منصّب ', ltr(p.version)] : 'منصّب'] : p.state === 'Old' ? ['warn', ['قديم ', ltr(p.version)]] : p.had ? ['warn', 'كان عندك'] : p.usual ? ['bad', 'ناقص'] : ['plain', 'مش منصّب'];
    return h(here ? 'div' : 'label', { class: 'row', 'data-id': p.id },
      here ? h('span', { class: 'dot ok' }) : h('input', { type: 'checkbox', checked: p.chosen, 'data-id': p.id, on: { change: progCount } }),
      h('div', { class: 'body' }, h('div', { class: 'title' }, progName(p.name)), h('div', { class: 'sub' }, p.use)),
      h('button', { class: 'link', on: { click: (e) => { e.preventDefault(); openUrl(p.page); } } }, 'موقعه'), chip(mark[0], mark[1]));
  }
  const progName = (n) => /[\u0600-\u06ff]/.test(n) ? h('bdi', { dir: 'rtl', class: 'rtl' }, n) : ltr(n);
  const handRow = (o) => h('div', { class: 'row' }, h('span', { class: 'dot warn' }),
    h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(o.name)), h('div', { class: 'sub' }, o.version ? ltr(o.version) : null, o.host ? [o.version ? '  ·  ' : '', 'الموقع يلي كاتبه البرنامج نفسه: ', ltr(o.host)] : null)),
    o.site ? h('button', { class: 'link', on: { click: () => openUrl(o.site) } }, 'افتح موقعه') : null);
  function drawPrograms(r) {
    const lost = r.rows.filter((p) => p.had), tools = r.others.filter((o) => o.shopTool), rest = r.others.filter((o) => !o.shopTool);
    $('prog-had-text').textContent = lost.length ? 'كان عندك قبل الفورمات ' + lost.length + ' من هالبرامج وناقصين هلّق: معلّمين تحت، اكبس «نصّب المحدد»' : 'لسّا في برامج كانت عندك قبل الفورمات وما رجعت (تحت)';
    $('prog-had').hidden = !lost.length && !r.others.length;
    fill($('prog-list'),
      PROG_GROUP.map(([key, title, note]) => {
        const list = r.rows.filter((p) => p.group === key), order = { Missing: 0, Old: 0, Here: 1 };
        return [h('h2', { class: 'section' }, title), note ? h('p', { class: 'muted' }, note) : null,
          h('div', { class: 'list' }, list.map((p, i) => [p, i]).sort((a, b) => order[a[0].state] - order[b[0].state] || a[1] - b[1]).map(([p]) => progRow(p)))];
      }),
      tools.length ? [h('h2', { class: 'section' }, 'بدها إيدك (' + tools.length + ')'),
        h('p', { class: 'muted' }, 'كانت عندك وإلها حساب أو بوكس، فما بنزّلها: أسماءها مليانة مواقع مزيفة بغوغل فيها فيروسات. نزّلها من حسابك أو من صاحب البوكس'), h('div', { class: 'list' }, tools.map(handRow))] : null,
      r.gone.length ? [h('h2', { class: 'section' }, 'من «أدواتي»: برنامجها مش بمكانه'), h('div', { class: 'list' }, r.gone.map((t) => h('div', { class: 'row' }, h('span', { class: 'dot warn' }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(t.name)), h('div', { class: 'sub' }, 'كان هون: ', ltr(t.path))))))] : null,
      rest.length ? h('details', null, h('summary', null, 'باقي البرامج يلي كانت عندك (' + rest.length + ')'), h('div', { class: 'list' }, rest.map(handRow))) : null);
    $('prog-actions').hidden = false; progCount();
  }
  async function loadPrograms() {
    $('prog-refresh').disabled = true;
    try { drawPrograms(await call('programs.list')); }
    catch (e) { $('prog-actions').hidden = true; fill($('prog-list'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message)); }
    $('prog-refresh').disabled = false;
    call('programs.state').then(tellPrograms).catch(() => {});
  }
  $('prog-refresh').addEventListener('click', loadPrograms);
  $('prog-install').addEventListener('click', () => {
    const ids = [...document.querySelectorAll('#prog-list input:checked')].map((c) => c.dataset.id);
    if (!ids.length || !window.confirm('تنصيب ' + ids.length + ' من برامج المحل\n\nسكّر قبلها أدوات التفليش والبرامج المفتوحة، ولا تبلّش إذا في جوال عم يتفلّش: المنصّبات ممكن تسكّر يلي مفتوح لحالها.\n\nمتابعة؟')) return;
    startJob('programs.install', ids.join(','), 'تنصيب برامج المحل', loadPrograms);
  });
  $('prog-forget').addEventListener('click', async () => {
    if (!window.confirm('أنسى البرامج يلي كانت عندك قبل الفورمات؟\n\nما بينمسح شي من الكمبيوتر، بس ما عاد ذكّرك فيهم.')) return;
    try { drawPrograms(await call('programs.forget')); tellPrograms({ words: '' }); } catch (e) { toast(e.message); }
  });
  // on the first page after a format, until they are back, not wanted any more, or put off for a week by its ✕
  function tellPrograms(s) {
    let later = 0;
    try { later = Number(localStorage.getItem('prog-later')) || 0; } catch (_) { /* it is said again, that is all */ }
    $('prog-notice-text').textContent = s.words;
    $('prog-notice').hidden = !s.words || (later > Date.now() - 7 * 864e5 && later <= Date.now());
  }
  $('prog-notice-x').addEventListener('click', () => {
    $('prog-notice').hidden = true;
    try { localStorage.setItem('prog-later', String(Date.now())); } catch (_) { /* only until the next start */ }
  });
  $('prog-notice-go').addEventListener('click', () => { show('setup', 'programs'); loadPrograms(); });
  setTimeout(() => call('programs.state').then(tellPrograms).catch(() => {}), 5500);

  async function runPc() {
    const btn = $('pc-run'); btn.disabled = true;
    await Promise.all([loadProblems(), loadHardware(), loaded['pc/ready'] ? loadReadiness() : null]);
    btn.disabled = false;
  }
  async function loadHardware() {
    wait($('pc-info'), 'جاري القراءة…');
    try {
      const r = await call('pc.info'), i = r.info;
      renderVendorLinks(r.links);
      fill($('pc-info'), h('div', { class: 'card flat' }, h('div', { class: 'grid' },
        kv('اسم الكمبيوتر', i.machine, true), kv('النظام', i.os, true),
        kv('اللوحة الأم', [i.boardVendor, i.boardModel].filter(Boolean).join(' '), true), kv('البيوس', i.bios, true),
        kv('المعالج', i.cpu, true), kv('الذاكرة', i.ramGb ? i.ramGb + ' GB' : '', true),
        ...i.gpus.map((g) => kv('كرت الشاشة', g.name + (g.driverVersion ? '  ·  ' + g.driverVersion : ''), true)),
        kv('البطارية', i.hasBattery ? 'لابتوب، فيه بطارية' : 'جهاز مكتبي'))));
      fill($('pc-disks'), i.disks.length ? i.disks.map((d) => h('div', { class: 'row' },
        h('span', { class: 'dot ' + (d.healthy ? 'ok' : 'bad') }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(d.name)),
          h('div', { class: 'sub' }, [MEDIA[d.mediaType] || d.mediaType, d.sizeGb + ' GB',
            d.temperatureC ? 'الحرارة ' + d.temperatureC + '°' : '', d.wearPercent !== null && d.wearPercent !== undefined ? 'الاهتراء ' + d.wearPercent + '٪' : '',
            d.powerOnHours ? 'ساعات التشغيل ' + d.powerOnHours : ''].filter(Boolean).join('  ·  '))),
        chip(d.healthy ? 'ok' : 'bad', d.healthy ? 'سليم' : d.health === 'Warning' ? 'تحذير' : 'معطوب')))
        : h('div', { class: 'empty' }, 'تعذّرت قراءة الأقراص'));
      fill($('pc-advice'), r.advice.length ? h('ul', { class: 'advice' }, r.advice.map((a) => h('li', null, a))) : h('span', { class: 'muted' }, 'لا توجد توصيات'));
    } catch (e) {
      fill($('pc-info'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message));
    }
  }
  async function loadProblems() {
    wait($('pc-problems'), 'عم اقرأ مدير الأجهزة…');
    try {
      const problems = await call('pc.problems');
      fill($('pc-problems'), problems.length ? problems.map((p) => p.minor ? h('div', { class: 'row' },
        h('span', { class: 'dot info' }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(p.name || p.maker || p.instanceId)),
          h('div', { class: 'sub' }, p.meaning, '  ·  ', ltr(p.instanceId)),
          h('div', { class: 'hint' }, p.minor)),
        chip('plain', 'تنبيه خفيف، مش عطل')) : h('div', { class: 'row' },
        h('span', { class: 'dot ' + (p.code === 22 ? 'warn' : 'bad') }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(p.name || p.maker || p.instanceId)),
          h('div', { class: 'sub' }, p.meaning, p.maker && p.maker !== p.name ? ['  ·  ', ltr(p.maker)] : '', p.phone ? ['  ·  ', ltr(p.phone.brand + (p.phone.mode ? ' ' + p.phone.mode : ''))] : ''),
          p.blocked ? blockedView(p.blocked) : p.fix ? h('div', { class: 'hint' }, p.fix) : null,
          h('div', { class: 'actions below' },
            h('button', { class: 'link', title: 'إصلاح حسب العطل، ربط تعريف موثوق، الخزنة ومجلد Drivers، مكتبة مايكروسوفت، ثم ويندوز أبديت', on: { click: () =>
              startJob('pc.heal', p.instanceId, 'إصلاح تلقائي: ' + (p.name || p.instanceId), loadProblems) } }, p.blocked ? 'دوّر على بديل موقّع' : 'إصلاح تلقائي'),
            p.phone || (p.code === 28 && /^USB\\/i.test(p.instanceId)) ? h('button', { class: 'link', title: 'يربط تعريف ويندوز موقّع على الواجهة، متل Have Disk', on: { click: () =>
              startJob('driver.bind', 'auto|' + p.instanceId, 'ربط تعريف: ' + (p.name || p.instanceId), loadProblems) } }, 'ربط تعريف') : null)),
        chip('plain', 'رمز ' + p.code)))
        : h('div', { class: 'empty' }, h('b', null, 'مدير الأجهزة نظيف'), 'لا يوجد أي جهاز عليه علامة صفراء'));
      const real = problems.filter((p) => !p.minor).length;
      $('pc-heal').hidden = real < 2;
      $('tab-n-faults').textContent = real;
      $('tab-n-faults').hidden = real === 0;
    } catch (e) {
      fill($('pc-problems'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message));
    }
    loadNeeds();
  }
  // ---------- devices auto-heal could not fix ----------
  async function copyText(text) {
    try { await navigator.clipboard.writeText(text); toast('انسخ ✓'); }
    catch { toast('ما قدرت أنسخ: ' + text); }
  }
  async function loadNeeds() {
    try {
      const rows = await call('needs.list');
      $('needs-head').hidden = rows.length === 0;
      fill($('pc-needs'), rows.map((n) => h('div', { class: 'row' },
        h('span', { class: 'dot bad' }),
        h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(n.name)),
          h('div', { class: 'sub' }, n.maker ? [ltr(n.maker), '  ·  '] : '', n.mode ? [ltr(n.mode), '  ·  '] : '', n.state, '  ·  ', when(n.at)),
          h('div', { class: 'hint' }, ltr(n.hw[0] || n.id))),
        h('button', { class: 'link', title: 'كل معرّفات الجهاز، لتدوّر عليها', on: { click: () => copyText((n.hw.length ? n.hw : [n.id]).join('\n')) } }, 'انسخ المعرّف'),
        n.catalog ? h('button', { class: 'link', on: { click: () => call('shell.open', { kind: 'url', target: n.catalog }).catch((e) => toast(e.message)) } }, 'مكتبة مايكروسوفت') : null,
        h('button', { class: 'link', title: 'شيله من القائمة (انحلّ بطريقة تانية)', on: { click: () => call('needs.forget', { id: n.id }).then(loadNeeds).catch((e) => toast(e.message)) } }, 'انحلّت'))));
    } catch (_) { $('needs-head').hidden = true; fill($('pc-needs')); }
  }

  // ---------- the whole PC's drivers ----------
  const ADVICE = { Recommended: ['ok', 'مستحسن'], Optional: ['plain', 'اختياري'], Risky: ['warn', 'بحذر'] };
  const day = (iso) => stamp(iso, DAY);
  function pcdCount() {
    const n = document.querySelectorAll('#pcd-list input:checked').length;
    $('pcd-count').textContent = n ? 'محدد ' + n : '';
    $('pcd-apply').disabled = n === 0;
  }
  async function loadPcDrivers() {
    try {
      const { rows, scanned, left } = await call('pcdrivers.list');
      const none = left && left.length ? h('div', { class: 'card' }, h('b', null, 'ضلّ بلا تعريف: ' + left.length), left.slice(0, 8).map((n) => h('div', { class: 'hint' }, ltr(n))),
        h('div', { class: 'hint' }, 'ما لقيناله شي لحد هلّق بويندوز أبديت ومكتبة مايكروسوفت، ولا بموقع الشركة إذا الجهاز Dell أو HP أو Lenovo أو ASUS. جرّب صفحة دعم الشركة من الأزرار فوق')) : null;
      if (!rows.length) {
        fill($('pcd-list'), none, scanned && none ? null : scanned
          ? h('div', { class: 'empty' }, h('b', null, 'كل التعاريف محدّثة'), 'لا ويندوز أبديت ولا مكتبة مايكروسوفت عندهم شي أحدث لهالكمبيوتر')
          : h('div', { class: 'empty' }, h('b', null, 'ما في فحص كامل'), 'ما لقينا شي أحدث لحد هلّق، بس واحد من المصدرين ما جاوب عن كل القطع. تأكد من الإنترنت واكبس «افحص التعاريف» مرة تانية'));
        $('pcd-actions').hidden = true; return;
      }
      fill($('pcd-list'), none, rows.map((u) => {
        const [kind, label] = ADVICE[u.advice] || ADVICE.Optional;
        const now = [u.currentVersion, day(u.currentDate)].filter(Boolean).join(' · ') || 'ما في';
        const next = [u.newVersion, day(u.newDate)].filter(Boolean).join(' · ');
        return h('label', { class: 'row' },
          h('input', { type: 'checkbox', checked: u.advice === 'Recommended', 'data-id': u.id, on: { change: pcdCount } }),
          h('div', { class: 'body' }, h('div', { class: 'title' }, ltr(u.device || u.title)),
            h('div', { class: 'sub' }, u.cls, '  ·  المثبّت: ', ltr(now), '  ←  الجديد: ', ltr(next || '—'), u.bytes ? ['  ·  ', ltr(MB(u.bytes))] : ''),
            h('div', { class: 'hint' }, u.why, '  ·  المصدر: ', u.source === 'Maker' ? ['موقع ', ltr(u.manufacturer), ' الرسمي'] : u.source === 'Catalog' ? 'مكتبة مايكروسوفت' : 'ويندوز أبديت')),
          chip(kind, label));
      }));
      $('pcd-actions').hidden = false; pcdCount();
    } catch (e) { fill($('pcd-list'), h('div', { class: 'empty' }, h('b', null, 'تعذّرت القراءة'), e.message)); }
  }
  $('pcd-scan').addEventListener('click', async () => {
    $('pcd-actions').hidden = true;
    fill($('pcd-list'), h('div', { class: 'card' }, 'عم يسأل ويندوز أبديت ومكتبة مايكروسوفت عن كل قطعة، ويلي ما لقاها بيسأل عنها موقع الشركة إذا الجهاز Dell أو HP أو Lenovo أو ASUS (دقيقة لتلات دقايق). تابع بالسجل فوق، والنتيجة بتطلع هون'));
    if (!await startJob('pcdrivers.scan', '', 'فحص تعاريف الكمبيوتر', loadPcDrivers)) loadPcDrivers();
  });
  $('pcd-apply').addEventListener('click', () => {
    const ids = [...document.querySelectorAll('#pcd-list input:checked')].map((i) => i.getAttribute('data-id'));
    if (!ids.length) return;
    const risky = [...document.querySelectorAll('#pcd-list input:checked')].some((i) => i.closest('.row').querySelector('.chip.warn'));
    if (!window.confirm('رح يتثبّت ' + ids.length + ' تعريف رسمي موقّع من مايكروسوفت.\n\nقبلها: نقطة استعادة، ونسخة احتياطية من كل تعريف قديم بينبدّل.'
      + (risky ? '\n\n⚠ في شي من يلي اخترته عليه «بحذر»: اقرا الملاحظة يلي تحته. وإذا فيرموير، لا تطفي الكمبيوتر أثناءه.' : '') + '\n\nمتابعة؟')) return;
    startJob('pcdrivers.install', ids.join(','), 'تحديث تعاريف الكمبيوتر', loadPcDrivers);
  });
  function renderVendorLinks(links) {
    fill($('pcd-links'), (links || []).map((l) => h('button', { class: 'link', on: { click: () =>
      call('shell.open', { kind: 'url', target: l.url }).catch((e) => toast(e.message)) } }, l.label)));
  }

  $('pc-run').addEventListener('click', runPc);
  $('pc-heal').addEventListener('click', () => startJob('pc.heal', '', 'الإصلاح التلقائي لكل الأجهزة', loadProblems));

  async function loadTools() {
    try {
      const tools = await call('repair.list');
      fill($('pc-tools'), tools.map((t) => h('div', { class: 'tool' },
        h('div', { class: 'title' }, t.title), h('div', { class: 'sub' }, t.description),
        h('button', { class: 'link', on: { click: () => {
          const warn = [t.warning, t.needsRestart ? 'ستحتاج إعادة تشغيل الكمبيوتر بعدها.' : ''].filter(Boolean).join('\n');
          if (warn && !window.confirm(t.title + '\n\n' + warn + '\n\nمتابعة؟')) return;
          startJob('repair', t.key, t.title);
        } } }, 'تشغيل'))));
    } catch (e) { fill($('pc-tools'), h('div', { class: 'empty' }, e.message)); }
  }

  // ---------- about ----------
  let info = {};
  let infoReady = null;
  function renderUpdate(s) {
    fill($('upd-state'),
      kv('النسخة الحالية', s.version ? 'v' + s.version : '', true),
      h('div', { class: 'kv' }, h('span', null, 'الحالة'), h('b', null,
        !s.enabled ? chip('plain', 'غير مفعّل') : s.ready ? chip('ok', 'نسخة ' + s.ready + ' جاهزة') : chip('info', 'مفعّل'))),
      kv('آخر فحص', when(s.lastCheck)),
      kv('النتيجة', s.lastResult),
      s.exe ? kv('ملف البرنامج', s.exe, true) : null);
    $('upd-check').disabled = !s.enabled || !!s.ready;
    $('upd-restart').hidden = !s.ready;
    $('logs-path').replaceChildren(s.logs ? ltr(s.logs) : 'لا يوجد مجلد سجل قابل للكتابة');
    $('logs-open').disabled = !s.logs;
  }
  async function loadAbout() {
    await infoReady;
    fill($('about-info'), h('div', { class: 'card' }, h('div', { class: 'grid' },
      kv('النسخة', info.version ? 'v' + info.version : '', true), kv('الكمبيوتر', info.machine, true),
      kv('ويندوز', info.os, true), kv('مجلد البرنامج', info.station, true))));
    try { renderUpdate(await call('update.status')); } catch (e) { toast(e.message); }
    try { renderLink(await call('link.status')); } catch (e) { toast(e.message); }
  }

  // ---------- the link with Claude's app on this PC ----------
  function renderLink(s) {
    fill($('link-state'),
      h('div', { class: 'kv' }, h('span', null, 'الحالة'), h('b', null, !s.on ? chip('plain', 'مطفي') : s.open ? chip('ok', 'شغّال') : chip('bad', 'ما انفتح'))),
      s.on ? h('div', { class: 'kv' }, h('span', null, 'الإضافة بتطبيق Claude'), h('b', null, s.seen ? chip('ok', 'وصلت') : chip('warn', 'لسا ما وصلت'))) : null,
      s.on ? kv('آخر طلب من Claude', s.last ? when(s.last) : 'لسا ما طلب شي') : null,
      s.why ? h('div', { class: 'kv' }, h('span', null, 'السبب'), h('b', null, s.why)) : null);
    $('link-go').textContent = s.on ? 'ركّب الإضافة بـ Claude' : 'اربط مع Claude';
    $('link-off').hidden = !s.on;
    $('link-steps').hidden = !s.on;
    fill($('link-step-1'), s.claude
      ? ['اكبس «ركّب الإضافة بـ Claude». بيطلع تطبيق Claude ومعه نافذة ', ltr('ALYMAN TOOL'), ': اكبس ', h('b', null, 'Install'), ' (مرة وحدة بس).']
      : [h('b', null, 'تطبيق Claude مو موجود على هالكمبيوتر، والمتصفح ما بيكفي.'), ' نزّله من ', ltr('claude.ai/download'), '، سجّل دخول، وارجع اكبس «ركّب الإضافة بـ Claude».']);
    fill($('link-step-help'), 'ما طلعت النافذة؟ بتطبيق Claude: ', ltr('Settings → Extensions → Advanced settings → Install Extension…'), ' واختار الملف ', ltr(s.file),
      '. (بالنسخ الجديدة: ', ltr('Settings → Desktop app'), ' وبعدها ', ltr('Manage'), ' جنب ', ltr('Extensions'), '.)');
  }
  // after the extension went to Claude, the page says by itself that it has arrived; it stops asking after 3 minutes
  let linkWait = 0;
  async function awaitLink(before) {
    const mine = ++linkWait;
    for (let i = 0; i < 60; i++) {
      await new Promise((r) => setTimeout(r, 3000));
      if (mine !== linkWait || $('link-go').offsetParent === null) return;
      try {
        const s = await call('link.status');
        if (!s.on) return;
        if (s.seen && s.seen !== before) { renderLink(s); toast('وصل Claude باليمان. اكتبله: شيك على ALYMAN'); return; }
      } catch { return; }
    }
  }
  $('link-go').addEventListener('click', async () => {
    const btn = $('link-go'); btn.disabled = true;
    const old = btn.textContent; btn.replaceChildren(spin(), ' عم نفتح Claude…');
    try {
      const r = await call('link.install');
      btn.textContent = old;
      renderLink(r.status);
      toast(r.given ? 'بتطبيق Claude: اكبس Install' : r.app ? 'ما قدرنا نفتحها لحالها: اعمل الخطوة 2' : 'تطبيق Claude مو موجود على هالكمبيوتر');
      if (r.given) awaitLink(r.status.seen);
    } catch (e) { btn.textContent = old; toast(e.message); } finally { btn.disabled = false; }
  });
  $('link-off').addEventListener('click', async () => {
    try { renderLink(await call('link.set', { on: false })); toast('انفصل الربط: Claude ما عاد يشوف البرنامج'); } catch (e) { toast(e.message); }
  });
  $('upd-check').addEventListener('click', async () => {
    const btn = $('upd-check'); btn.disabled = true;
    const old = btn.textContent; btn.replaceChildren(spin(), ' جاري الفحص…');
    try { renderUpdate(await call('update.check')); } catch (e) { toast(e.message); btn.disabled = false; } finally { btn.textContent = old; }
  });
  $('upd-restart').addEventListener('click', () => call('app.restart').catch((e) => toast(e.message)));
  $('logs-open').addEventListener('click', () => call('logs.open').catch((e) => toast(e.message)));
  $('report-make').addEventListener('click', () => startJob('report.make', '', 'تقرير للمساعدة', null));

  // at start: a Windows setting that can block ALYMAN itself (Smart App Control with an unsigned exe) is said on top
  setTimeout(async () => {
    try {
      const r = await call('pc.readiness');
      const row = r.rows.find((x) => x.key === 'appsign' && x.level === 'Warn');
      if (!row) return;
      $('sys-notice-text').textContent = row.detail;
      $('sys-notice').hidden = false;
    } catch (_) { /* the PC page shows it anyway */ }
  }, 6000);
  $('sys-notice-x').addEventListener('click', () => { $('sys-notice').hidden = true; });
  $('sys-notice-go').addEventListener('click', () => show('pc', 'ready'));

  // ---------- quick search: every page, tab, tool and common piece of work, by a few letters ----------
  const plain = (t) => t.toLowerCase().replace(/[\u064B-\u0652\u0640]/g, '').replace(/[أإآ]/g, 'ا').replace(/ة/g, 'ه').replace(/ى/g, 'ي');
  const words = (el) => [...el.childNodes].filter((n) => n.nodeType === 3 || n.nodeName === 'BDI').map((n) => n.textContent).join('').trim();
  function commands() {
    const pages = [...$('nav').querySelectorAll('[data-page]')], list = [];
    const press = (page, tab, id) => () => { show(page, tab); $(id).click(); };
    list.push({ ic: 'bolt', name: 'عرّف كل شي', note: 'الكمبيوتر وكل الجوالات', more: 'drivers تعريف تعاريف driver', run: press('home', null, 'all-run') });
    for (const t of tools.tools) if (t.present) list.push({ ic: 'play', name: 'افتح ' + t.name, note: 'أدواتي', more: 'open', run: () => launchTool(t) });
    for (const p of pages) list.push({ ic: p.querySelector('use').getAttribute('href').slice(3), name: words(p), note: 'صفحة', more: p.dataset.page, run: () => show(p.dataset.page) });
    for (const t of document.querySelectorAll('.tabs [data-tab]')) {
      const page = t.closest('.tabs').dataset.tabs, from = pages.find((p) => p.dataset.page === page);
      list.push({ ic: from.querySelector('use').getAttribute('href').slice(3), name: words(t), note: words(from), more: t.dataset.tab, run: () => show(page, t.dataset.tab) });
    }
    list.push(
      { ic: 'pc', name: 'افحص تعاريف الكمبيوتر', note: 'شو في أحدث', more: 'update driver scan تحديث', run: press('pc', 'pcd', 'pcd-scan') },
      { ic: 'shield', name: 'افحص تعاريف الجوال', note: 'صحّة التعاريف', more: 'scan health', run: press('drivers', 'scan', 'drv-run') },
      { ic: 'phone', name: 'نظّف التعاريف المتضاربة', note: 'فحص بس، وإنت بتختار', more: 'clean تنظيف', run: press('drivers', 'clean', 'cln-scan') },
      { ic: 'copy', name: 'انسخ المحل هلّق', note: 'نسخة المحل', more: 'backup نسخ احتياطي', run: () => show('backup') },
      { ic: 'book', name: 'تقرير زبائن للطباعة', note: 'سجل الزبائن', more: 'print report طباعه', run: () => show('jobs') },
      { ic: 'gear', name: 'افحص التحديثات', note: 'الإعدادات', more: 'update نسخه جديده', run: press('about', null, 'upd-check') },
      { ic: 'gear', name: 'تقرير للمساعدة', note: 'الإعدادات', more: 'support help log سجل', run: press('about', null, 'report-make') },
      { ic: 'sun', name: 'بدّل الوضع الفاتح والداكن', note: 'الشكل', more: 'theme dark light', run: () => $('theme').click() });
    return list;
  }
  let found = [], at = 0;
  function pick(n) {
    const rows = $('cmd-list').querySelectorAll('button');
    if (!rows.length) return;
    at = (n + rows.length) % rows.length;
    rows.forEach((b, i) => b.setAttribute('aria-selected', i === at));
    rows[at].scrollIntoView({ block: 'nearest' });
  }
  function search() {
    const ask = plain($('cmd-q').value).split(/\s+/).filter(Boolean);
    const rank = (c) => (plain(c.name).startsWith(ask[0] || '') ? 0 : ask.every((w) => plain(c.name).includes(w)) ? 1 : 2);
    found = commands().filter((c) => { const all = plain(c.name + ' ' + c.note + ' ' + c.more); return ask.every((w) => all.includes(w)); });
    if (ask.length) found = found.map((c, i) => [rank(c), i, c]).sort((a, b) => a[0] - b[0] || a[1] - b[1]).map((x) => x[2]);
    fill($('cmd-list'), found.length ? found.map((c, i) => h('button', { type: 'button', role: 'option', on: { click: () => run(c), mousemove: () => { if (at !== i) pick(i); } } },
      icon(c.ic), h('span', { dir: 'auto' }, c.name), h('small', null, c.note))) : h('p', null, 'ما لقيت شي بهالاسم'));
    pick(0);
  }
  function run(c) { $('cmd').close(); c.run(); }
  function openFind() { if ($('cmd').open) return; $('cmd-q').value = ''; $('cmd').showModal(); search(); $('cmd-q').focus(); }
  $('find').addEventListener('click', openFind);
  $('cmd-q').addEventListener('input', search);
  $('cmd').addEventListener('click', (e) => { if (e.target === $('cmd')) $('cmd').close(); });        // beside the box
  $('cmd').addEventListener('keydown', (e) => {
    if (e.key === 'ArrowDown') pick(at + 1);
    else if (e.key === 'ArrowUp') pick(at - 1);
    else if (e.key === 'Enter' && found[at]) run(found[at]);
    else return;
    e.preventDefault();
  });
  document.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && !e.altKey && e.code === 'KeyK') { e.preventDefault(); openFind(); }        // the key, whatever the keyboard's language
  });

  // ---------- preview data (only when opened outside the exe) ----------
  const Mock = {
    tools: { quiet: false, running: [], tools: [
      { id: 't1', name: 'Chimera Tool', path: 'C:\\Chimera\\ChimeraTool.exe', families: ['Samsung', 'Qualcomm'], present: true },
      { id: 't2', name: 'UnlockTool', path: 'C:\\UnlockTool\\UnlockTool.exe', families: ['All'], present: true },
      { id: 't3', name: 'Pandora', path: 'D:\\Pandora\\Pandora.exe', families: ['MediaTek'], present: false }],
      families: [{ key: 'Samsung', word: 'سامسونج' }, { key: 'MediaTek', word: 'ميدياتك' }, { key: 'Qualcomm', word: 'كوالكوم' }, { key: 'Unisoc', word: 'يونيسوك / SPD' },
        { key: 'Huawei', word: 'هواوي / هونر' }, { key: 'Apple', word: 'آيفون' }, { key: 'Adb', word: 'ADB / Fastboot (كل الماركات)' }, { key: 'All', word: 'كل الجوالات' }] },
    usb: [
      { instanceId: 'USB\\VID_04E8&PID_6860\\R58M12ABCDE', name: 'SAMSUNG Mobile USB Modem', errorCode: 0, comPort: 'COM7', driverOk: true, model: 'SM-A546E',
        phone: { brand: 'Samsung', mode: 'MTP/ADB', family: 'Samsung', service: false, hintAr: '' } },
      { instanceId: 'USB\\VID_0E8D&PID_0003\\5&1', name: 'MediaTek USB Port', errorCode: 28, comPort: '', driverOk: false,
        phone: { brand: 'MediaTek', mode: 'BROM', family: 'MediaTek', service: true, hintAr: 'ثبّت تعريف MediaTek VCOM ثم أعد وصل الجوال وهو مطفأ مع الضغط على زرّي الصوت' } },
      { instanceId: 'USB\\VID_05C6&PID_9008\\6&2', name: 'Qualcomm HS-USB QDLoader 9008 (COM5)', errorCode: 0, comPort: 'COM5', driverOk: true,
        phone: { brand: 'Qualcomm', mode: 'EDL 9008', family: 'Qualcomm', service: true, hintAr: 'الجوال بوضع EDL وجاهز للتفليش' } },
      { instanceId: 'USB\\VID_046D&PID_C52B\\7&3', name: 'USB Receiver', errorCode: 0, comPort: '', driverOk: true, phone: null },
      { instanceId: 'USB\\VID_04E8&PID_6861\\R5CX30ABCDE', name: 'SAMSUNG Mobile USB Composite Device', errorCode: 0, comPort: '', driverOk: true, model: 'SM-S948B',
        phone: { brand: 'Samsung', mode: 'MTP / ADB / Modem', family: 'Samsung', service: false, hintAr: '' } },
    ],
    guard: [
      { key: 'USB\\VID_05C6&PID_9008', label: 'Qualcomm EDL 9008', state: 'replaced', instanceId: 'USB\\VID_05C6&PID_9008\\6&2',
        kept: 'Qualcomm HS-USB QDLoader 9008', keptProvider: 'Qualcomm Incorporated', keptVersion: '2.1.4.0', now: 'QUSB_BULK', nowProvider: 'Microsoft' },
      { key: 'USB\\VID_04E8&PID_6860&MI_01', label: 'SM-A546E · Samsung MTP / ADB / Modem', state: 'protected', instanceId: 'USB\\VID_04E8&PID_6860&MI_01\\7&1',
        kept: 'SAMSUNG Mobile USB Modem', keptProvider: 'SAMSUNG Electronics Co., Ltd.', keptVersion: '2.17.16.0', now: 'SAMSUNG Mobile USB Modem', nowProvider: 'SAMSUNG Electronics Co., Ltd.' },
      { key: 'USB\\VID_0E8D&PID_2000', label: 'MediaTek Preloader', state: 'absent', instanceId: '',
        kept: 'MediaTek PreLoader USB VCOM (Android)', keptProvider: 'MediaTek Inc.', keptVersion: '3.0.1504.0', now: '', nowProvider: '' },
    ],
    weekly: location.hash === '#backup' ? { disk: 'TOSHIBA \u200E(E:)\u200E', on: true, at: new Date(Date.now() - 3 * 864e5).toISOString(), files: 1284, bytes: 913000000, problem: '', there: true, folder: 'E:\\ALYMAN-Backup_SHOP', root: 'E:\\' } : null,
    backup: () => ({ size: 921000000, choice: Mock.weekly,
      state: !Mock.weekly ? { level: 'None', title: 'بيانات المحل ما إلها نسخة', words: 'سجل الزبائن والخزنة موجودين على قرص واحد بس. وصّل هارد خارجي أو فلاشة واختارها مرة وحدة، والباقي بيصير لحاله كل أسبوع', running: false }
        : !Mock.weekly.on ? { level: 'Off', title: 'النسخة الأسبوعية مطفية', words: 'آخر نسخة من 3 أيام. ما رح تنعمل نسخة لحالها لحتى تشغّلها', running: false }
          : Mock.weekly.at ? { level: 'Good', title: 'بيانات المحل محميّة', words: 'آخر نسخة من 3 أيام · 1284 ملف (870 MB). كل ملف انقرا من القرص وطلع سليم', running: false }
            : { level: 'Warn', title: 'النسخة الأولى لسّا ما خلصت', words: 'بتنعمل لحالها بعد شوي، أو اكبس «انسخ هلّق»', running: false },
      targets: [{ root: 'D:\\', name: 'هارد \u200E(D:)\u200E', kind: 'disk', freeBytes: 210e9, format: 'NTFS', sameDisk: true }, { root: 'E:\\', name: 'TOSHIBA \u200E(E:)\u200E', kind: 'disk', freeBytes: 640e9, format: 'exFAT', sameDisk: false },
        { root: 'F:\\', name: 'KINGSTON \u200E(F:)\u200E', kind: 'usb', freeBytes: 6e8, format: 'FAT32', sameDisk: false }],
      copies: Mock.weekly && Mock.weekly.at ? [{ folder: 'E:\\ALYMAN-Backup_SHOP', machine: 'SHOP', finished: Mock.weekly.at, files: 1284, bytes: 913000000, mine: true, weekly: true },
        { folder: 'E:\\ALYMAN-Backup_SHOP-OLD', machine: 'SHOP-OLD', finished: '2026-11-20T10:00:00Z', files: 1102, bytes: 804000000, mine: false, weekly: false }] : [] }),
    link: { on: false, open: false, why: '', seen: null, last: null, count: 0, claude: true, file: 'C:\\ALYMAN\\Claude\\ALYMAN.mcpb' },
    upd: { version: '11.1.1', exe: 'C:\\ALYMAN\\ALYMAN.exe', enabled: true, lastCheck: null, lastResult: 'لم يُفحص بعد', ready: null, logs: 'C:\\ALYMAN\\logs' },
    look: { todo: [{ name: 'MediaTek BROM', phone: true }, { name: 'PCI Simple Communications Controller', phone: false }, { name: 'Realtek PCIe GbE Family Controller', phone: false }],
      ready: 47, all: 62, last: null },
    fakeAll(id) {
      const names = ['نظرة سريعة', 'الجوالات الموصولة', 'أوضاع كل الجوالات', 'قطع الكمبيوتر', 'التأكد'];
      const keys = ['look', 'phones', 'modes', 'pc', 'check'], says = ['3 بلا تعريف', 'تعرّف 1 من 1', 'جاهز 62 من 62 (انضاف هلّق 15)', 'أخدت تعريفها 2', 'كل شي معرّف'];
      const at = (n, detail) => names.map((title, i) => ({ key: keys[i], title, state: i < n ? 'Done' : i === n ? 'Running' : 'Waiting', detail: i < n ? says[i] : i === n ? detail || '' : '' }));
      let n = 0;
      const next = (ms, ev, data) => { n += ms; setTimeout(() => receive({ ev, data: Object.assign({ id }, data) }), n); };
      next(50, 'jobsteps', { steps: at(0) }); next(500, 'job', { kind: 'Info', text: '71 جهاز بالكمبيوتر، بلا تعريف شغّال 3 (منها جوالات 1)' });
      next(300, 'jobsteps', { steps: at(1, 'عم عرّف 1…') }); next(600, 'job', { kind: 'Ok', text: 'MediaTek BROM: انربط تعريفه من الخزنة' });
      for (let i = 1; i <= 4; i++) next(500, 'jobsteps', { steps: at(2, i * 15 + ' من 62') });
      next(300, 'jobsteps', { steps: at(3, 'عم دوّر على تعريف 2…') }); next(800, 'job', { kind: 'Ok', text: 'Realtek PCIe GbE Family Controller: انثبّت تعريفه من مكتبة مايكروسوفت' });
      next(700, 'jobsteps', { steps: at(4) }); next(400, 'jobsteps', { steps: at(5) });
      n += 50; setTimeout(() => { Mock.look = { todo: [], ready: 62, all: 62, last: { at: new Date().toISOString(), restart: false, online: true } }; }, n);
      next(50, 'jobdone', { ok: true, restartNeeded: false, links: [] });
    },
    fakeJob(id) {
      const lines = [['Head', 'تثبيت تعريف MediaTek'], ['Progress', 'MediaTek\\cdc-acm.inf'], ['Progress', 'MediaTek\\usb2ser_Win764.inf'], ['Ok', 'ثُبّت 2 · فشل 0']];
      lines.forEach(([kind, text], n) => setTimeout(() => receive({ ev: 'job', data: { id, kind, text } }), 300 * (n + 1)));
      setTimeout(() => receive({ ev: 'jobdone', data: { id, ok: false, restartNeeded: false,
        links: [{ kind: 'folder', target: 'D:\\ALYMAN\\Drivers\\MediaTek', label: 'افتح مجلد التعريف' }, { kind: 'url', target: 'https://example.invalid', label: 'صفحة تنزيل التعريف' }] } }), 1600);
    },
    async handle(id, cmd, args) {
      await new Promise((r) => setTimeout(r, 350));
      const ok = (data) => ({ id, ok: true, data });
      switch (cmd) {
        case 'app.info': return ok({ version: '11.0.1', machine: 'معاينة', os: 'Microsoft Windows NT 10.0.26100.0', station: 'C:\\ALYMAN\\' });
        case 'phone.list': return ok({ adbFound: true, fastboot: ['7a1b2c3d'], adb: [
          { serial: 'R58M12ABCDE', state: 'Device', model: 'SM A515F', product: 'a51nsxx', deviceName: 'a51', transportId: '3', usable: true },
          { serial: 'HJK9X21', state: 'Unauthorized', model: '', product: '', deviceName: '', transportId: '4', usable: false }] });
        case 'phone.read': return ok({ serial: args.serial, brand: 'samsung', model: 'SM-A515F', marketName: 'Galaxy A51', device: 'a51',
          android: '13', sdk: '33', build: 'TP1A.220624.014.A515FXXU8HWD1', securityPatch: '2023-04-01', platform: 'exynos9611', chip: 'exynos9611',
          vendor: 'Exynos', region: 'TUR', fingerprint: 'samsung/a51nsxx/a51:13/TP1A.220624.014/A515FXXU8HWD1:user/release-keys',
          lock: 'Locked', imei: '490154203237518', imeiValid: true, rooted: false, batteryPercent: 77, name: 'samsung SM-A515F' });
        case 'fastboot.read': return ok({ serial: args.serial, product: 'lavender', lock: 'Unlocked', slot: 'a', antiRollback: '4', secure: 'yes' });
        case 'drivers.health': return ok([
          { key: 'samsung', title: 'سامسونج', description: 'تعريف Samsung USB لأوضاع ADB و Download', ok: true, infoOnly: false, detail: 'ssudmdm.inf · الإصدار 2.19' },
          { key: 'mtk', title: 'ميدياتك', description: 'MediaTek VCOM / Preloader / BROM', ok: false, infoOnly: false, detail: 'غير مثبّت: ثبّت MediaTek VCOM driver' },
          { key: 'qc', title: 'كوالكوم', description: 'Qualcomm HS-USB QDLoader 9008', ok: true, infoOnly: false, detail: 'qcser.inf' },
          { key: 'spd', title: 'يونيسوك', description: 'SPRD / Unisoc U2S Diag', ok: false, infoOnly: false, detail: 'غير مثبّت' },
          { key: 'adb', title: 'ADB', description: 'تعريف Android ADB Interface', ok: true, infoOnly: false, detail: '' },
          { key: 'mtp', title: 'MTP (نقل الملفات)', description: 'تعريف ويندوز الأصلي', ok: false, infoOnly: false, detail: 'في فلتر غريب على فئة MTP' },
          { key: 'usbdk', title: 'UsbDk', description: 'مطلوب لبعض أدوات التفليش فقط', ok: false, infoOnly: true, detail: 'غير مثبّت (اختياري)' }]
          .map((r) => Object.assign(r, { install: r.ok ? null : r.key === 'usbdk' || r.key === 'mtp' ? null : r.key === 'samsung' ? 'Winget' : 'InfFolder' })));
        case 'pc.info': return ok({ links: [{ label: 'تعريف كرت الشاشة AMD', url: 'https://www.amd.com/en/support/download/drivers.html' }, { label: 'دعم Gigabyte (اللوحة الأم)', url: 'https://www.gigabyte.com/Support' }], advice: ['اللوحة الأم: gigabyte.com ← ابحث عن B450M DS3H', 'الشيبست: amd.com ← Chipset drivers حسب السوكيت',
            'كرت الشاشة Radeon RX 580 Series: من فئة Polaris/Vega، استعمل فرع Adrenalin الخاص بها فقط', 'البيوس F62: لا تحدّثه بدون سبب واضح'],
          info: { machine: 'ALYMAN-PC', os: 'Microsoft Windows 11 Pro (build 26100)', boardVendor: 'Gigabyte Technology Co., Ltd.', boardModel: 'B450M DS3H-CF',
            bios: 'F62', cpu: 'AMD Ryzen 5 3600 6-Core Processor', ramGb: 15.9, hasBattery: false,
            gpus: [{ name: 'Radeon RX 580 Series', driverVersion: '31.0.21921.1000' }],
            disks: [{ name: 'Samsung SSD 870 EVO 500GB', mediaType: 'SSD', sizeGb: 500, health: 'Healthy', healthy: true, temperatureC: 34, wearPercent: 2, powerOnHours: 5210 },
              { name: 'ST1000DM010-2EP102', mediaType: 'HDD', sizeGb: 1000, health: 'Warning', healthy: false, temperatureC: 41, wearPercent: null, powerOnHours: 31877 }] } });
        case 'modes.status': return ok([
          { pack: 'mtk', packName: 'MediaTek', label: 'Preloader', hardwareId: 'USB\\VID_0E8D&PID_2000', ready: true },
          { pack: 'mtk', packName: 'MediaTek', label: 'BROM', hardwareId: 'USB\\VID_0E8D&PID_0003', ready: true },
          { pack: 'qc', packName: 'Qualcomm', label: 'EDL 9008', hardwareId: 'USB\\VID_05C6&PID_9008', ready: false },
          { pack: 'qc', packName: 'Qualcomm', label: 'Diag 9091', hardwareId: 'USB\\VID_05C6&PID_9091', ready: true },
          { pack: 'spd', packName: 'Unisoc / SPD', label: 'Download', hardwareId: 'USB\\VID_1782&PID_4D00', ready: true },
          { pack: 'apple', packName: 'Apple (iPhone / iPad)', label: 'DFU', hardwareId: 'USB\\VID_05AC&PID_1227', ready: true },
          { pack: 'apple', packName: 'Apple (iPhone / iPad)', label: 'Recovery', hardwareId: 'USB\\VID_05AC&PID_1281', ready: false },
          { pack: 'rk', packName: 'Rockchip (تابلت وبوكس)', label: 'RK3588', hardwareId: 'USB\\VID_2207&PID_350B', ready: true },
          { pack: 'rk', packName: 'Rockchip (تابلت وبوكس)', label: 'RK3566 / RK3568', hardwareId: 'USB\\VID_2207&PID_350A', ready: true }]);
        case 'pc.problems': return ok([
          { name: 'Qualcomm HS-USB QDLoader 9008', instanceId: 'USB\\VID_05C6&PID_9008\\5&1', code: 48, meaning: 'ويندوز منع تشغيل التعريف', fix: '', phone: { brand: 'Qualcomm', mode: 'EDL 9008' }, minor: null, maker: 'Qualcomm',
            blocked: { title: 'ويندوز منع تعريف «Qualcomm HS-USB QDLoader 9008» (من Qualcomm Incorporated · v2.1.1.2 · qcusbser.sys · oem23.inf)', why: '«سلامة الذاكرة» (Memory integrity) مفعّلة، وهالتعريف مبني بطريقة قديمة ما بتتوافق معها',
              steps: ['اكبس «دوّر على بديل موقّع»: اليمان بيدوّر بالخزنة ومكتبة مايكروسوفت وويندوز أبديت على نسخة أحدث موقّعة بتقبلها هالويندوز', 'أو نزّل أحدث تعريف من موقع Qualcomm Incorporated الرسمي، وحطه بخزنة اليمان', 'إذا هالجهاز مش لازم لشغلك (متل واجهة إنترنت الجوال)، تجاهله: باقي الأجهزة ما بتتأثر'],
              lastResort: 'أمان ويندوز ← أمان الجهاز ← عزل النواة ← أطفئ «سلامة الذاكرة» ← أعد التشغيل. ولما تخلص شغلك، رجّعها', lastResortCost: 'الإطفاء بيخفّف حماية قلب ويندوز من البرامج الضارة. لا تتركها مطفية، ولا تطفيها إذا في بديل موقّع' } },
          { name: 'High Definition Audio Controller', instanceId: 'PCI\\VEN_1002&DEV_AAF0&SUBSYS_AAF01462&REV_00\\4&280B1369&0&0109', code: 10, meaning: 'الجهاز لا يقلع', fix: '', phone: null, maker: 'Advanced Micro Devices, Inc. [AMD/ATI]',
            minor: 'صوت HDMI / DisplayPort تبع كرت الشاشة، مش صوت السماعات. بيشتغل لما تثبّت تعريف كرت الشاشة الكامل من موقع الشركة (AMD Adrenalin أو NVIDIA). إذا ما بتطلّع صوت من الشاشة نفسها، تجاهله' },{ name: 'MT65xx Preloader', instanceId: 'USB\\VID_0E8D&PID_2000\\5&1', code: 28, meaning: 'لا يوجد تعريف',
          fix: 'ثبّت تعريف الشركة من صفحة «تعاريف الجوال»', phone: { brand: 'MediaTek', mode: 'Preloader' }, maker: 'MediaTek Inc. · MT65xx Preloader' },
          { name: 'PCI Simple Communications Controller', instanceId: 'PCI\\VEN_8086&DEV_A0E8\\3&1', code: 28, meaning: 'لا يوجد تعريف', fix: '', phone: null, maker: null }]);
        case 'job.start':
          Mock.jobs = (Mock.jobs || 0) + 1;
          if (args.task === 'all.drivers') Mock.fakeAll(Mock.jobs); else Mock.fakeJob(Mock.jobs);
          return ok({ id: Mock.jobs });
        case 'all.look': return ok(Mock.look);
        case 'job.stop': case 'shell.open': case 'app.restart': case 'logs.open': case 'vault.inbox': case 'needs.forget': return ok({});
        case 'pcdrivers.list': return ok({ scanned: true, left: ['PCI Encryption/Decryption Controller (PCI\\VEN_1022&DEV_15DF&SUBSYS_15DF1022&REV_00)'], rows: [
          { id: 'u1', title: 'Realtek - Net - 10.68.815.2023', cls: 'الشبكة', manufacturer: 'Realtek', device: 'Realtek PCIe GbE Family Controller', currentVersion: '10.38.1118.2019', currentDate: '2019-11-18T00:00:00', newVersion: '10.68.815.2023', newDate: '2023-08-15T00:00:00', bytes: 2210000, advice: 'Recommended', why: 'أحدث من المثبّت', source: 'WindowsUpdate' },
          { id: 'u2', title: 'Advanced Micro Devices, Inc. - System - 3.0.1.0', cls: 'النظام والشيبست', manufacturer: 'AMD', device: 'AMD SMBus', currentVersion: '', currentDate: null, newVersion: '3.0.1.0', newDate: '2022-05-02T00:00:00', bytes: 120000, advice: 'Recommended', why: 'الجهاز ما عليه تعريف', source: 'Catalog' },
          { id: 'u3', title: 'Advanced Micro Devices, Inc. - Display - 31.0.21921.1000', cls: 'كرت الشاشة', manufacturer: 'AMD', device: 'Radeon RX 580 Series', currentVersion: '10.0.19041.1', currentDate: '2006-06-21T00:00:00', newVersion: '31.0.21921.1000', newDate: '2024-03-20T00:00:00', bytes: 512000000, advice: 'Recommended', why: 'كرت الشاشة شغّال بتعريف ويندوز العام: بلا تسريع. هاد تعريف الشركة', source: 'Catalog' },
          { id: 'u6', title: 'Realtek Memory Card Reader Driver', cls: 'أخرى', manufacturer: 'Dell', device: 'PCI Device', currentVersion: '', currentDate: null, newVersion: '10.0.22000.31274, A06', newDate: '2024-11-20T00:00:00', bytes: 6400000, advice: 'Recommended', why: 'الجهاز ما عليه تعريف', source: 'Maker' },
          { id: 'u5', title: 'Prolific - Ports - 3.8.43.0', cls: 'منافذ COM', manufacturer: 'Prolific', device: 'Prolific USB-to-Serial Comm Port (COM5)', currentVersion: '3.3.2.102', currentDate: '2008-09-24T00:00:00', newVersion: '3.8.43.0', newDate: '2024-05-29T00:00:00', bytes: 98000, advice: 'Risky', why: 'محوّل USB-COM من Prolific: التعريف الجديد بيوقّف القطع التقليد. إذا الكابل أو البوكس شغّال معك، اتركه', source: 'Catalog' },
          { id: 'u4', title: 'Gigabyte - Firmware - 1.0.0.62', cls: 'فيرموير / بيوس', manufacturer: 'Gigabyte', device: 'System Firmware', currentVersion: '1.0.0.61', currentDate: '2022-01-01T00:00:00', newVersion: '1.0.0.62', newDate: '2024-01-01T00:00:00', bytes: 16000000, advice: 'Risky', why: 'تحديث فيرموير: بيكتب على العتاد نفسه، وانقطاع الكهربا أثناءه ممكن يعطّل الجهاز. لا تثبّته إلا لسبب واضح' }] });
        case 'vault.list': return ok([
          { name: 'SP Flash Tool MTK', signature: 'Vendor', words: 'موقّع', ids: 9, files: 14, addedAt: '2026-12-05T21:10:00', sample: 'USB\\VID_0E8D&PID_0003' },
          { name: 'Huawei Kirin Testpoint', signature: 'NotSigned', words: 'غير موقّع (بيحتاج وضع الاختبار)', ids: 2, files: 5, addedAt: '2026-12-06T10:02:00', sample: 'USB\\VID_12D1&PID_3609' },
          { name: 'Qualcomm QDLoader', signature: 'Whql', words: 'موقّع من مايكروسوفت', ids: 31, files: 22, addedAt: '2026-12-04T16:45:00', sample: 'USB\\VID_05C6&PID_9008' }]);
        case 'needs.list': return ok([
          { id: 'USB\\VID_1782&PID_4D00\\7&2', name: 'SPRD U2S Diag', mode: 'Diag', state: 'ما في تعريف', at: '2026-12-06T11:20:00',
            hw: ['USB\\VID_1782&PID_4D00&REV_0100', 'USB\\VID_1782&PID_4D00'], maker: 'Spreadtrum Communications Inc.',
            catalog: 'https://www.catalog.update.microsoft.com/Search.aspx?q=USB%5CVID_1782%26PID_4D00' }]);
        case 'update.status': return ok(Mock.upd);
        case 'link.status': return ok(Mock.link);
        case 'link.set': Mock.link = Object.assign({}, Mock.link, { on: !!args.on, open: !!args.on, seen: null }); return ok(Mock.link);
        case 'link.install': Mock.link = Object.assign({}, Mock.link, { on: true, open: true });
          if (Mock.link.claude) setTimeout(() => { Mock.link = Object.assign({}, Mock.link, { seen: new Date().toISOString() }); }, 2500);
          return ok({ given: Mock.link.claude, app: Mock.link.claude, status: Mock.link });
        case 'update.check':
          await new Promise((r) => setTimeout(r, 900));
          Mock.upd = Object.assign({}, Mock.upd, { lastCheck: new Date().toISOString(), lastResult: 'عندك آخر نسخة' });
          return ok(Mock.upd);
        case 'clean.scan': return ok([
          { id: 'b1', kind: 'Broken', title: 'حزمة معطوبة: Microsoft · wpdmtp.inf · v5.2.5326.4762', detail: 'ناقصها WpdUsb.sys: بتخرّب كل جهاز بتنركّب عليه. بعد إزالتها بيرجع ويندوز لتعريفه الأصلي', target: 'oem41.inf' },
          { id: 'd1', kind: 'Old', title: 'نسخة قديمة: MediaTek Inc. · cdc-acm.inf · v1.1123.0', detail: '2015-11-23. الأحدث بيغطّي كل أجهزتها: MediaTek Inc. · cdc-acm.inf · v3.0.1504.0', target: 'oem17.inf' },
          { id: 'd2', kind: 'Old', title: 'نسخة قديمة: Qualcomm Incorporated · qcser.inf · v2.1.1.2', detail: '2014-04-10. الأحدث بيغطّي كل أجهزتها: Qualcomm Incorporated · qcser.inf · v2.1.2.2', target: 'oem23.inf' },
          { id: 'g1', kind: 'Ghost', title: 'جهاز شبح: Ports (COM)', detail: 'USB\\VID_0E8D&PID_2000\\5&1A2B&0&3', target: '' }]);
        case 'pc.readiness': return ok({ name: 'ويندوز 11 (build 26300.7309)', rows: [
          { key: 'insider', title: 'نسخة ويندوز', level: 'Warn', detail: 'ويندوز 11 (build 26300.7309): نسخة تجريبية Insider، قناة Dev', fix: 'النسخ التجريبية بتتغيّر كل كم أسبوع وبتكسر تعاريف التفليش. ارجع لنسخة عادية: الإعدادات ← Windows Update ← Windows Insider Program' },
          { key: 'hvci', title: 'سلامة الذاكرة (Memory integrity)', level: 'Warn', detail: 'مفعّلة: بتمنع تحميل تعاريف التفليش القديمة', fix: 'فقط إذا تعريف انرفض: أمان ويندوز ← أمان الجهاز ← عزل النواة ← أطفئ سلامة الذاكرة ← أعد التشغيل' },
          { key: 'sac', title: 'التحكم الذكي بالتطبيقات (Smart App Control)', level: 'Info', detail: 'بوضع التقييم: ممكن يتفعّل لحاله', fix: 'إذا انمنعت أداة تفليش، أطفئه من أمان ويندوز' },
          { key: 'appsign', title: 'توقيع ALYMAN', level: 'Warn', detail: 'ALYMAN.exe مو موقّع رقمياً، و Smart App Control بوضع التقييم: ممكن يمنعه هو كمان', fix: 'إذا انمنع ALYMAN أو أداة تفليش: أمان ويندوز ← التحكم بالتطبيقات والمتصفح ← Smart App Control ← مطفأ. قرارك إنت، وبعد الإطفاء ممكن ما يرجع إلا بتنصيب ويندوز من جديد' },
          { key: 'secureboot', title: 'الإقلاع الآمن (Secure Boot)', level: 'Ok', detail: 'مفعّل', fix: 'وضع الاختبار للتعاريف غير الموقّعة بيحتاج إطفاءه من البيوس' }] });
        case 'page.ready': return ok({ autoHeal: null, job: null });
        case 'settings.set': return ok({});
        case 'tools.list': return ok(Mock.tools);
        case 'programs.state': return ok({ words: location.hash === '#programs-had' ? 'برامج كانت عندك قبل الفورمات وناقصة هلّق: Samsung Smart Switch، WinRAR، Google Chrome، AnyDesk' : '' });
        case 'programs.forget': case 'programs.list': {
          const had = location.hash.startsWith('#programs') && cmd !== 'programs.forget', p = (id, name, use, group, state, version, more) => Object.assign({ id, name, use, group, page: 'https://example.invalid/' + id, usual: group === 'Base', state, version: version || '', had: false, chosen: group === 'Base' && state !== 'Here' }, more);
          const was = had ? { had: true, chosen: true } : {};
          return ok({ rows: [p('vc2005', 'Visual C++ 2005', 'لأدوات التفليش القديمة', 'Base', 'Missing'), p('vc2013', 'Visual C++ 2013', 'لبرامج الفلاش والبوكسات', 'Base', 'Here', '12.0.40664.0'),
            p('vc2015', 'Visual C++ 2015 وما بعده', 'أغلب البرامج الجديدة ما بتفتح بدونه', 'Base', 'Old', '14.0.24215.1'), p('net35', '.NET Framework 3.5', 'أدوات قديمة بتطلبه أول ما تفتح، وبيجي من ويندوز نفسه', 'Base', 'Missing'),
            p('net10', '.NET Desktop 10', 'بس إذا برنامج طلبه بالاسم', 'Base', 'Missing', '', { usual: false, chosen: false }),
            p('smartswitch', 'Samsung Smart Switch', 'نقل بيانات سامسونج، ومعه تعريفه', 'Phone', 'Missing', '', was), p('hisuite', 'Huawei HiSuite', 'نسخ وتحديث هواوي، ومعه تعريفه', 'Phone', 'Missing'), p('itunes', 'iTunes', 'آيفون: سوفت وير ونسخ، ومعه تعريف آبل', 'Phone', 'Here', '12.13.12.3'),
            p('7zip', '7-Zip', 'فك ضغط ملفات السوفت وير', 'General', 'Here', '26.06'), p('winrar', 'WinRAR', 'فك ضغط ملفات السوفت وير', 'General', 'Missing', '', was), p('chrome', 'Google Chrome', 'متصفح', 'General', 'Missing', '', was),
            p('anydesk', 'AnyDesk', 'تحكّم عن بعد', 'Remote', 'Missing', '', was), p('teamviewer', 'TeamViewer', 'تحكّم عن بعد', 'Remote', 'Missing')],
            others: had ? [{ name: 'Chimera Tool', version: '40.12.1510', site: 'https://chimera.example/', host: 'chimera.example', shopTool: true }, { name: 'Pandora Tool', version: '8.1', site: '', host: '', shopTool: true }, { name: 'Photo Editor', version: '3.2', site: '', host: '', shopTool: false }] : [],
            gone: had ? [{ name: 'UnlockTool', path: 'C:\\UnlockTool\\UnlockTool.exe' }] : [] });
        }
        case 'policy.state': return ok({ words: location.hash === '#policy-on' ? 'ويندوز وقّف تعريفين من النوع القديم: MediaTek Inc.، Spreadtrum' : '' });
        case 'drivers.policy': {
          const on = location.hash === '#policy-on', here = on || location.hash === '#policy-watch', stop = on ? 'ما بيشتغل' : here ? 'رح يوقف' : 'بيوقف على ويندوز 11';
          const d = (published, provider, version, cls, files, signer, fate, word, more) => Object.assign({ published, provider, version, cls, phone: true, loose: false, files, signer, name: provider || files[0], risk: fate === 'WillStop' || fate === 'Stopped', recorded: false, fate, word, replacement: '', covered: 0, missing: [], missingCount: 0 }, more);
          return ok({ windows: here ? 'ويندوز 11 (build 26200.7019)' : 'ويندوز 10 (build 19044.7943)', mode: on ? 'Enforced' : here ? 'Evaluation' : 'NotHere', page: 'https://support.microsoft.com/', open: 1,
            title: on ? 'مفعّلة: ويندوز عم يوقّف التعاريف القديمة' : here ? 'وضع التقييم: ويندوز عم يراقب وما عم يوقّف' : 'ما بتنطبق على هالويندوز',
            words: on ? 'أي تعريف قديم مش على لائحة مايكروسوفت ما عاد يشتغل. الحل الصح تعريف أحدث موقّع من مايكروسوفت، مش إطفاء الحماية'
              : here ? 'بلّشت 2026/12/11. بتتفعّل بعد 30 يوم على الأقل و250 ساعة شغل و3 إقلاعات بلا ولا تعريف مخالف، يعني مو قبل 2027/01/10. وكل ما اشتغل تعريف مخالف بيرجع عدّاد الساعات والإقلاعات من الصفر'
              : 'السياسة بتوصل بس لويندوز 11 (24H2 وأحدث). هون كل التعاريف بتضل تشتغل، والنتيجة تحت توقّع: شو بيصير فيهن إذا نقلت لويندوز 11',
            list: { version: '10.29480.0.0', day: here ? '' : '2026-12-29', own: here },
            drivers: [
              d('oem17.inf', 'MediaTek Inc.', '3.0.1512.0', 'Ports (COM)', ['usb2ser.sys'], 'MediaTek Inc.', on ? 'Stopped' : 'WillStop', on ? 'وقّفه ويندوز' : stop, { missing: ['MediaTek BROM', 'MediaTek Preloader'], missingCount: 2, recorded: here }),
              d('oem31.inf', 'Spreadtrum', '4.20.42.134', 'Ports (COM)', ['sprdvcom.sys'], 'Spreadtrum Communications Inc.', 'WillStop', stop, { replacement: 'oem44.inf (UNISOC 4.20.48.1)', covered: 3 }),
              d('BoxDongle', 'Example Dongle Ltd.', '', 'برنامج', ['boxdongle.sys'], 'Example Dongle Ltd.', 'WillStop', stop, { phone: false, loose: true }),
              d('oem12.inf', 'libusb-win32', '1.2.6.0', 'libusb-win32', ['libusb0.sys'], 'Travis Lee Robinson', 'Listed', 'قديم، وعلى لائحة السماح'),
              d('oem23.inf', 'Qualcomm Incorporated', '2.1.2.2', 'Ports (COM)', ['qcusbser.sys'], 'Microsoft Windows Hardware Compatibility Publisher', 'Microsoft', 'موقّع من مايكروسوفت'),
              d('oem9.inf', 'Xiaomi', '1.0.0.0', 'Android ADB', ['WinUSB.sys'], 'Xiaomi Inc.', 'Windows', 'بيستعمل تعريف ويندوز')] }); }
        case 'jobs.list': return ok({ count: 3, notice: location.hash === '#notice' ? 'سجل الزبائن كان معطوب (متل انقطاع الكهربا)، ورجّعت آخر نسخة سليمة منه. المعطوب محفوظ: visits-damaged-20261225.json' : null, visits: [
          { id: 'v1', start: '2026-12-19T15:42:00', device: 'Samsung SM-A546E', modes: ['MTP / ADB / Modem', 'Download (Odin)'], done: ['فتح Chimera Tool'], open: true, customer: '', work: '', price: '' },
          { id: 'v2', start: '2026-12-19T13:10:00', device: 'Xiaomi', modes: ['MTP / ADB', 'EDL 9008'], done: ['إصلاح تعريف ✔', 'فتح UnlockTool'], open: false, customer: 'أبو محمد', work: 'سوفت + فك حساب', price: '400 TL' },
          { id: 'v3', start: '2026-12-18T18:05:00', device: 'MediaTek', modes: ['BROM'], done: ['إصلاح تعريف ✖'], open: false, customer: '', work: '', price: '' }] });
        case 'jobs.report': return ok({ file: 'zabaen-20261213-20261219.html', count: 3 });
        case 'jobs.export': return ok({ file: 'zabaen-20261213-20261219.csv', count: 3 });
        case 'tools.launch': Mock.tools.quiet = true; Mock.tools.running = ['Chimera Tool']; return ok(Mock.tools);
        case 'tools.found': return ok({ programs: ['agha-cash', 'DFTPRO', 'Pandora Tool Ultra', 'Phoenix_Service_Tool_v10.9.3', 'PMT_0.7.9_x64-setup', 'SamFw Tool', 'Samsung Tool PRO', 'Tr Tools PRO V2', 'WhatsApp_Tool_Fix_Band',
          'AnyDesk', 'Google Chrome', 'TFT MTK Module', 'UMT', 'VLC media player'].map((name) => ({ name, path: 'C:\\Program Files (x86)\\' + name + '\\' + name + '.exe' })) });
        case 'tools.pick': return ok({ path: 'C:\\Tools\\Pandora\\Pandora.exe', name: 'Pandora' });
        case 'repair.list': return ok([
          { key: 'mtpfix', title: 'إصلاح MTP الجذري', description: 'لما الجوال ما بيبين بنقل الملفات أو بترجع العلامة الصفراء: يفحص السبب الحقيقي ويصلحه، مع نسخة احتياطية من الريجستري', needsRestart: false, warning: 'سيعدّل فلاتر الريجستري ويزيل حزمة MTP تبع سامسونج إذا كانت هي السبب، مع نسخة احتياطية من الاثنين' },
          { key: 'fixnow', title: 'إصلاح مشاكل الجوالات الشائعة', description: 'إطفاء توفير الطاقة على منافذ USB، تشغيل خدمات الجوالات، ومسح مداخل الجوالات العالقة', needsRestart: false, warning: '' },
          { key: 'sysrepair', title: 'إصلاح ملفات ويندوز', description: 'DISM ثم SFC ثم فحص القرص (قراءة فقط). قد يأخذ حتى ساعة', needsRestart: false, warning: '' },
          { key: 'wureset', title: 'تصفير ويندوز أبديت', description: 'يوقف خدمات التحديث ويعيد بناء مجلّدَي التحديث', needsRestart: true, warning: 'سيتم إيقاف خدمات التحديث مؤقتاً' },
          { key: 'netreset', title: 'إصلاح الشبكة', description: 'مسح كاش DNS وتصفير Winsock و TCP/IP والبروكسي', needsRestart: true, warning: 'قد ينقطع الإنترنت لحظات' },
          { key: 'timesync', title: 'ضبط الوقت والتاريخ', description: 'مزامنة الساعة من الإنترنت. تراخيص أدوات التفليش تفشل إذا الوقت منحرف', needsRestart: false, warning: '' },
          { key: 'spooler', title: 'تصفير طابور الطباعة', description: 'مسح أوامر الطباعة العالقة وإعادة تشغيل الخدمة', needsRestart: false, warning: '' }]);
        case 'phone.reboot': return ok({ ok: true, lines: [] });
        case 'report.phone': return ok({ path: 'D:\\ALYMAN\\Reports\\Report_2026-12-03_SM-A515F.html', folder: 'D:\\ALYMAN\\Reports' });
        case 'backup.state': return ok(Mock.backup().state);
        case 'backup.status': return ok(Mock.backup());
        case 'backup.set': Mock.weekly.on = !!args.on; return ok(Mock.backup());
        case 'backup.choose': Mock.weekly = { disk: 'TOSHIBA \u200E(E:)\u200E', on: true, at: null, files: 0, bytes: 0, problem: '', there: true, folder: 'E:\\ALYMAN-Backup_SHOP', root: 'E:\\' }; return ok(Mock.backup());
        case 'kit.targets': return ok({ need: 3650000000, margin: 536870912, perFile: 32768, targets: [
          { root: 'D:\\', label: 'DATA', kind: 'disk', freeBytes: 88000000000, format: 'NTFS', sameDisk: true },
          { root: 'E:\\', label: 'SEAGATE', kind: 'disk', freeBytes: 657200000000, format: 'NTFS', sameDisk: false },
          { root: 'F:\\', label: 'KINGSTON', kind: 'usb', freeBytes: 1900000000, format: 'FAT32', sameDisk: false }],
          kits: [{ folder: 'E:\\ALYMAN-Kit_SHOP-OLD_2026-12-27_2140', machine: 'SHOP-OLD', created: '2026-12-27T21:40:00', files: 14382, bytes: 31400000000, complete: true, here: true },
            { folder: 'F:\\ALYMAN-Kit_SHOP-OLD_2026-12-10_1430', machine: 'SHOP-OLD', created: '2026-12-10T14:30:00', files: 0, bytes: 0, complete: false, here: true }] });
        case 'format.contents': return new Promise((res) => setTimeout(() => res(ok([
          { id: 'k1', kind: 'desktop', name: 'Desktop', user: 'Shop', mine: true, path: 'C:\\Users\\Shop\\Desktop', files: 412, bytes: 5300000000, cloud: 0 },
          { id: 'k2', kind: 'documents', name: 'Documents', user: 'Shop', mine: true, path: 'C:\\Users\\Shop\\Documents', files: 1290, bytes: 2100000000, cloud: 37 },
          { id: 'k3', kind: 'downloads', name: 'Downloads', user: 'Shop', mine: true, path: 'C:\\Users\\Shop\\Downloads', files: 873, bytes: 61800000000, cloud: 0 },
          { id: 'k4', kind: 'home', name: 'OneDrive', user: 'Shop', mine: true, path: 'C:\\Users\\Shop\\OneDrive', files: 64, bytes: 310000000, cloud: 220 },
          { id: 'k6', kind: 'desktop', name: 'Desktop', user: 'Public', mine: false, path: 'C:\\Users\\Public\\Desktop', files: 4, bytes: 9000, cloud: 0 },
          { id: 'k5', kind: 'root', name: 'Firmware', user: '', mine: false, path: 'C:\\Firmware', files: 96, bytes: 44700000000, cloud: 0 }])), 500));
        case 'format.check': return ok({ media: 'https://www.microsoft.com/software-download/windows11', cpus: 'https://learn.microsoft.com/',
          verdict: { level: 'Warn', text: 'لا تفرمت لسّا: في شغلة لازم تنحل قبل' },
          rows: [
            { key: 'cpu', title: 'المعالج', level: 'Ok', detail: 'Intel(R) Core(TM) i5-10400 CPU @ 2.90GHz: مدعوم بويندوز 11', fix: '' },
            { key: 'tpm', title: 'شريحة الأمان TPM 2.0', level: 'Warn', detail: 'مطفية أو مو موجودة', fix: 'ادخل البيوس وشغّلها: Intel اسمها PTT، و AMD اسمها fTPM. احفظ، أقلع ويندوز، وارجع افحص هون' },
            { key: 'uefi', title: 'وضع الإقلاع', level: 'Ok', detail: 'UEFI', fix: '' },
            { key: 'licence', title: 'رخصة Windows 11 Pro', level: 'Info', detail: 'رخصة ويندوز الحالي (LTSC) ما بتفعّل Windows 11 Pro', fix: 'جهّز مفتاح Windows 10/11 Pro أصلي قبل الفورمات (بيتفعّل فيه ويندوز 11 برو). من متجر مايكروسوفت أو بيّاع موثوق' }],
          disks: [{ number: 0, name: 'KINGSTON SA400S37480G', bytes: 480103981056, external: false, windows: true }, { number: 1, name: 'ST1000DM010', bytes: 1000204886016, external: false, windows: false }],
          map: [{ disk: 0, partition: 1, bytes: 104857600, letter: '', what: 'إقلاع (EFI)', wipe: true }, { disk: 0, partition: 2, bytes: 16777216, letter: '', what: 'محجوز (MSR)', wipe: true },
            { disk: 0, partition: 3, bytes: 214748364800, letter: 'C:', what: 'ويندوز الحالي', wipe: true }, { disk: 0, partition: 4, bytes: 264000000000, letter: 'D:', what: 'ملفات', wipe: false },
            { disk: 1, partition: 1, bytes: 1000204886016, letter: 'E:', what: 'ملفات', wipe: false }],
          steps: [{ when: 'قبل الفورمات', steps: ['حلّ كل سطر أحمر بالفحص، واقرأ الأصفر', 'اعمل الحقيبة على هارد أو فلاشة، واستنّى لتشوف «صار فيك تفرمت»'] },
            { when: 'وقت الفورمات', steps: ['اطفي الكمبيوتر، وشلح الحقيبة وكل هارد تاني بتقدر تشلحه', 'اختار Windows 11 Pro، وبعدها «Custom»'] },
            { when: 'بعد الفورمات', steps: ['وصّل الحقيبة، افتح مجلدها، شغّل ALYMAN.exe واكبس «ركّب المحل»'] }] });
        case 'netstick.targets': return ok({ need: 1100000000, packages: 85, targets: [
          { root: 'E:\\', label: 'ALYMAN', kind: 'usb', freeBytes: 12400000000, made: '2026-12-25T21:10:00', packages: 85, needs: 1 },
          { root: 'F:\\', label: 'KINGSTON', kind: 'usb', freeBytes: 30900000000, made: null, packages: 0, needs: 0 },
          { root: 'G:\\', label: '', kind: 'usb', freeBytes: 210000000, made: null, packages: 0, needs: 0 }] });
        case 'kit.status': return ok({ machine: 'SHOP-OLD', windows: 'Windows 10 22H2 (build 19045)', created: '2026-12-09T20:15:00', appVersion: '11.10.0', vaultPackages: 7, drivers: true, tools: 14, needsRestore: true });
        case 'backup.list': return ok([{ name: 'ALYMAN-PC_2026-12-01_18-40', created: '2026-12-01T18:40:00', infCount: 47, bytes: 912000000 }]);
        case 'phone.shell': return ok({ code: 0, timedOut: false, lines: ['SM-A515F'] });
        case 'phone.shot': return ok({ path: 'D:\\ALYMAN\\Screenshots\\Screen_2026-12-02.png', folder: 'D:\\ALYMAN\\Screenshots',
          image: 'data:image/svg+xml;base64,' + btoa('<svg xmlns="http://www.w3.org/2000/svg" width="270" height="560"><rect width="270" height="560" rx="18" fill="#0f8b80"/><text x="135" y="290" font-size="22" fill="#fff" text-anchor="middle" font-family="sans-serif">Screen</text></svg>') });
        case 'usb.scan': return ok(Mock.usb);
        case 'guard.list': return ok(Mock.guard);
        case 'security.review': return ok({ days: 90,
          status: { available: true, antivirusOn: true, realTimeOn: true, tamperProtected: true, signaturesUpdated: '2026-12-16T09:12:00' },
          infected: 0,
          detections: [
            { name: 'Virus:Win32/Floxif.H', severity: 'خطير', status: 'انتظّف (انصلح الملف)', at: '2026-12-17T10:05:00', active: false, times: 52, fileCount: 20,
              files: ['C:\\Users\\ALYMAN\\AppData\\Local\\PMT\\tools\\adb\\AdbWinApi.dll', 'C:\\Users\\ALYMAN\\AppData\\Local\\PMT\\tools\\adb\\adb.exe'], present: [],
              kind: 'Danger', title: 'فيروس بيعدي ملفات البرامج (Floxif)', advice: 'هاد الفيروس بيلزق حاله بملفات البرامج (exe و dll) يلي بتشتغل، فممكن يكون عدّى أدوات تانية. اعمل فحص «Microsoft Defender Offline» (بيفحص قبل ما يقلع ويندوز)، بعدين فحص كامل. احذف مجلد الأداة يلي إجا منها ونزّلها من موقعها الرسمي. ولا تنسخ أدوات لفلاشة أو لحقيبة النقل قبل ما يتنضّف الكمبيوتر.' },
            { name: 'HackTool:Win32/Crack', severity: 'عالي', status: 'بالحجر الصحي', at: '2026-12-15T18:40:00', times: 1, fileCount: 1, files: ['C:\\ALYMAN\\Tools\\UnlockTool\\Loader.exe'], present: [], active: false,
              kind: 'ShopTool', title: 'أداة اختراق أو كراك (HackTool)', advice: 'هيك بيسمّي Defender أغلب أدوات التفليش وفك القفل والكراكات. إذا إنت حاططها ومن مصدر موثوق، عادي. إذا كانت كراك، انتبه: الكراكات أكتر شي بيجي معه فيروسات.' },
            { name: 'Trojan:Win32/Wacatac.B!ml', severity: 'خطير', status: 'انحذف', at: '2026-12-15T18:41:00', times: 1, fileCount: 1, files: ['C:\\Users\\shop\\Downloads\\flash_tool_v9.exe'], present: [], active: false,
              kind: 'Suspect', title: 'مشكوك فيه: كشف آلي (Trojan !ml)', advice: 'Defender ما لقى بصمة فيروس معروف، بس الملف تصرّفه مريب (هاد كتير بيصير مع أدوات التفليش المضغوطة). إذا الملف أداة محل نزّلتها من موقعها الرسمي، غالباً إنذار كاذب. إذا ما بتعرف مصدره، احذفه.' }],
          remote: [{ product: 'Chrome Remote Desktop', service: 'Chrome Remote Desktop Service', running: true, startsWithWindows: true }],
          exclusions: [{ value: 'C:\\', kind: 'path', risky: true, why: 'استثناء واسع كتير: بيخفي عن Defender أشياء أكتر بكتير من أداة وحدة، والبرامج الضارة بتضيف هيك استثناءات لتتخبّى. إذا مو إنت ضفته، شيله من «أمان ويندوز».' },
            { value: 'C:\\ALYMAN\\Tools', kind: 'path', risky: false, why: 'استثناء محدود. إذا إنت ضفته لأداة محل، عادي.' }] });
        case 'phone.details': return new Promise((res) => setTimeout(() => res(ok({ instanceId: args.instanceId, rows: [
          { group: 'phone', label: 'الشركة', value: 'samsung' }, { group: 'phone', label: 'الموديل', value: 'SM-S948B' },
          { group: 'phone', label: 'اسم الجوال', value: 'Galaxy S26 Ultra' }, { group: 'phone', label: 'الرقم التسلسلي', value: 'R5CX30ABCDE' },
          { group: 'phone', label: 'IMEI', value: '350000000000000' }, { group: 'phone', label: 'البطارية', value: '76%' },
          { group: 'system', label: 'أندرويد', value: '17' }, { group: 'system', label: 'نسخة النظام', value: 'S948BXXU1AZA1' },
          { group: 'system', label: 'تاريخ بناء النظام', value: 'كانون الثاني 2026' }, { group: 'system', label: 'ترقيات أندرويد الكبيرة', value: 'ولا وحدة (نفس نسخة الشراء)' },
          { group: 'system', label: 'المنطقة (CSC)', value: 'TUR' },
          { group: 'security', label: 'Binary (البت): أقل نسخة بتقدر تفلّشها', value: '1' }, { group: 'security', label: 'المستخدم الحالي', value: 'المالك' },
          { group: 'storage', label: 'التخزين: Internal storage', value: 'الكل \u2066512 GB\u2069 · الفاضي \u2066401 GB\u2069' }],
          notes: ['رقعة الأمان (Security Patch) بالتاريخ الدقيق ما بيبعتها الجوال بـ MTP. بتطلع من «بطاقة الجوال» إذا «تصحيح USB» مفعّل'] })), 900));
        case 'phone.identify': return new Promise((res) => setTimeout(() => res(ok({ instanceId: args.instanceId, model: 'SM-S948B',
          extra: 'النظام S948BXXU1AZA1 · المنطقة TUR', source: 'modem', note: '' })), 900));
        case 'guard.forget': case 'guard.accept': return ok({});
        default: return { id, ok: false, error: 'أمر غير معروف' };
      }
    },
  };

  // ---------- silent update ----------
  onEvent('update', (u) => {
    $('update-text').textContent = 'تحديث جديد ' + u.version + ' جاهز، وسيعمل تلقائياً عند فتح البرنامج المرة القادمة';
    $('update').hidden = false;
    if (loaded.about) loadAbout();
  });
  $('update-restart').addEventListener('click', () => call('app.restart').catch((e) => toast(e.message)));

  // ---------- start ----------
  $('preview').hidden = !preview;
  infoReady = call('app.info').then((i) => {
    info = i;
    $('ver').textContent = i.version ? 'v' + i.version : '';
    $('machine').textContent = i.machine || '';
  }).catch(() => { /* info is cosmetic */ });
  drawAll();
  call('usb.scan').then(renderUsb).catch((e) => toast(e.message));
  checkKit();
  setTimeout(countToday, 900);
  if (location.hash === '#phone') show('phone');
  if (location.hash === '#drivers') { show('drivers'); runDrivers(); }
  if (location.hash === '#pc') show('pc');
  if (location.hash === '#format') show('setup', 'format');
  if (location.hash === '#pcdrivers') { show('pc', 'pcd'); loadPcDrivers(); }
  if (location.hash.startsWith('#policy') && location.hash !== '#policy-on') { show('pc', 'ready'); loadPolicy(); }
  if (location.hash.startsWith('#programs')) show('setup', 'programs');
  if (location.hash === '#all') setTimeout(() => $('all-run').click(), 900);
  if (location.hash === '#find') setTimeout(openFind, 600);
  if (location.hash === '#about') show('about');
  if (location.hash === '#backup' || location.hash === '#backup-none') show('backup');
  if (location.hash === '#update') setTimeout(() => receive({ ev: 'update', data: { version: '11.1.0', notes: '' } }), 600);
  if (location.hash === '#watch') {
    setTimeout(() => receive({ ev: 'usb', data: Mock.usb.concat([{ instanceId: 'USB\\VID_04E8&PID_685D\\9', name: 'SAMSUNG Mobile USB Modem', errorCode: 0, comPort: 'COM9', driverOk: true,
      phone: { brand: 'Samsung', mode: 'Download', label: 'Samsung Download', family: 'Samsung', service: true, hintAr: 'الجوال بوضع التحميل وجاهز لـ Odin' } }]) }), 1200);
  }
  if (location.hash === '#autoheal') {
    setTimeout(() => receive({ ev: 'usb', data: Mock.usb.concat([{ instanceId: 'USB\\VID_05C6&PID_9008\\8&9', name: 'QHSUSB_BULK', errorCode: 28, comPort: '', driverOk: false, model: '',
      phone: { brand: 'Qualcomm', mode: 'EDL 9008', label: 'Qualcomm EDL 9008', family: 'Qualcomm', service: true, hintAr: 'وضع التفليش الطارئ' } }]) }), 1200);
  }
  if (preview) {
    setTimeout(() => receive({ ev: 'link', data: { failed: location.hash === '#cable' ? 1 : 0, links: [
      { instanceId: Mock.usb[0].instanceId, level: 'warn', chip: 'USB 1.1 · بطيئة', advice: 'الوصلة بطيئة. غالباً الكابل للشحن بس أو تعبان، أو المنفذ ضعيف: بدّل الكابل بكابل بيانات أصلي. جرّب منفذ خلفي مباشر بالكمبيوتر.' },
      { instanceId: Mock.usb[1].instanceId, level: 'info', chip: 'USB 2.0 · عبر Hub', advice: 'إذا صار تقطيع أو ما تعرّف، وصّله بمنفذ خلفي مباشر بالكمبيوتر.' },
      { instanceId: Mock.usb[2].instanceId, level: 'ok', chip: 'USB 2.0', advice: '' }] } }), 700);
  }
  if (preview) {
    setTimeout(() => receive({ ev: 'ident', data: [
      { instanceId: Mock.usb[0].instanceId, model: 'SM-A546E', extra: '', source: 'usb', note: '' },
      { instanceId: Mock.usb[1].instanceId, model: '', extra: '', source: '', note: 'هالوضع بيعطي رقم الشريحة بس، مش اسم الجوال. شوف الموديل على ملصق الجوال أو بعلبته' },
      { instanceId: Mock.usb[2].instanceId, model: '', extra: '', source: '', note: 'وضع EDL بيعطي رقم الشريحة بس، مش اسم الجوال' }] }), 800);
  }
  if (location.hash === '#ident') {
    setTimeout(() => receive({ ev: 'usb', data: [
      { instanceId: 'USB\\VID_04E8&PID_6860\\R5CX30ABCDE', name: 'SAMSUNG Mobile USB Composite Device', errorCode: 0, comPort: '', driverOk: true, model: '',
        phone: { brand: 'Samsung', mode: 'MTP / ADB / Modem', label: 'Samsung MTP / ADB / Modem', family: 'Samsung', service: false, hintAr: '' } },
      { instanceId: 'USB\\VID_04E8&PID_685D\\R5CX30XYZ', name: 'SAMSUNG Mobile USB Modem (COM9)', errorCode: 0, comPort: 'COM9', driverOk: true, model: '',
        phone: { brand: 'Samsung', mode: 'Download (Odin)', label: 'Samsung Download (Odin)', family: 'Samsung', service: true, hintAr: 'جاهز لـ Odin' } }] }), 1000);
    setTimeout(() => receive({ ev: 'ident', data: [
      { instanceId: 'USB\\VID_04E8&PID_6860\\R5CX30ABCDE', model: '', extra: '', source: '', note: 'سامسونج ما بتبعت موديلها لحالها وهي مقفولة. اكبس «اقرأ الموديل»: البرنامج بيسأل منفذ المودم تبع الجوال سؤال قراءة بس' },
      { instanceId: 'USB\\VID_04E8&PID_685D\\R5CX30XYZ', model: 'SM-S948B', extra: 'النظام S948BXXU1AZA1 · المنطقة EUX', source: 'download', note: '' }] }), 1300);
  }
  if (preview) {
    setTimeout(() => receive({ ev: 'cards', data: [
      { key: 'USB\\VID_04E8&PID_6860', ids: [Mock.usb[0].instanceId], title: 'SM-A546E', model: 'SM-A546E', mode: 'Samsung MTP / ADB / Modem', family: 'Samsung', level: 'Attention', rule: 'cable',
        sentence: 'USB 1.1 · بطيئة: الوصلة بطيئة. غالباً الكابل للشحن بس أو تعبان: بدّل الكابل بكابل بيانات أصلي', action: '', arg: '', label: '' },
      { key: 'USB\\VID_04E8&PID_6861', ids: [Mock.usb[4].instanceId], title: 'SM-S948B', model: 'SM-S948B', mode: 'Samsung MTP / ADB / Modem', family: 'Samsung', level: 'Ready', rule: 'samsung-usb',
        sentence: 'موصول والتعريف شغّال، بس ADB مو ظاهر. إذا بدك ADB أو الأداة ما عم تشوفه، جرّب الخطوات تحت', action: '', arg: '', label: '',
        helpTitle: 'سامسونج: افحص Auto Blocker وتصحيح USB', help: ['افتح قفل الجوال (صاحبه بيفتحه)، واختار «نقل الملفات» من إشعار USB', 'الإعدادات ← الأمان والخصوصية ← Auto Blocker (الحظر التلقائي) ← إطفاء. وإذا «أقصى القيود» (Maximum restrictions) شغّالة، اطفيها كمان'] },
      { key: 'USB\\VID_0E8D&PID_0003', ids: [Mock.usb[1].instanceId], title: 'MediaTek BROM', model: '', mode: 'MediaTek BROM', family: 'MediaTek', level: 'Problem', rule: 'driver',
        sentence: 'ناقصه تعريف', action: 'heal', arg: 'USB\\VID_0E8D&PID_0003\\5&1', label: 'ركّب التعريف' },
      { key: 'USB\\VID_05C6&PID_9008', ids: [Mock.usb[2].instanceId], title: 'Qualcomm EDL 9008', model: '', mode: 'Qualcomm EDL 9008', family: 'Qualcomm', level: 'Ready', rule: 'flash',
        sentence: 'جاهز بوضع Qualcomm EDL 9008: افتح أداة التفليش (وضع التفليش الطارئ)', action: '', arg: '', label: '' }] }), 900);
  }
  if (location.hash === '#guard') setTimeout(() => receive({ ev: 'guard', data: [Mock.guard[0]] }), 1200);
  if (location.hash === '#tools') { show('phone'); setTimeout(() => readCard('R58M12ABCDE'), 500); }
  if (location.hash === '#install') { show('drivers'); runDrivers().then(() => startInstall('mtk', 'ميدياتك')); }

  // everything above listens now: the program sends the last state of the devices, and the job that runs, if any
  call('page.ready').then((r) => {
    if (r.autoHeal === null || r.autoHeal === undefined) call('settings.set', { autoHeal }).catch(() => {});      // chosen before the program kept it
    else setAutoHeal(r.autoHeal, false);
    if (r.job && !(jobId > r.job.id)) openJob(r.job);      // a newer one may have started while this answer was on its way
  }).catch((e) => toast(e.message)).finally(() => {
    const waiting = early; early = null;
    for (const [ev, d] of waiting) listeners[ev](d);
  });
}());
