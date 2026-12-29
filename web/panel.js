'use strict';
// TADATV paneli. Butun degerler /events akisindan gelir; panel kendi olcum uydurmaz.
const $ = id => document.getElementById(id), F = 'Bahnschrift,"DIN Alternate","Segoe UI",sans-serif';
let S = null, scale = 1, dpr = 1, tuneTx = false, fine = false;
const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
const clamp = (v, a, b) => Math.max(a, Math.min(b, v)), tr = (v, d) => v == null ? '—' : v.toFixed(d).replace('.', ',').replace('-', '−');

// ---------- sunucu ----------
const hold = {};                                     // kullanicinin az once degistirdigi ayarlar
const cfg = k => hold[k] && performance.now() < hold[k].t ? hold[k].v : S ? S.cfg[k] : undefined;
async function cmd(o) {
  try {
    const r = await (await fetch('/cmd', { method: 'POST', headers: { 'X-Panel': '1' }, body: JSON.stringify(o) })).json();
    if (!r.ok && !r.code) say(r.err, 'e'); return r;
  } catch { say('Program yanıt vermiyor. Yeniden başlatın.', 'e'); return { ok: false }; }
}
const queue = {}; let qT = 0;
function set(k, v) {
  hold[k] = { v, t: performance.now() + 1500 }; queue[k] = v; redrawAll();
  if (!qT) qT = setTimeout(async () => { qT = 0; const q = { ...queue }; for (const x in queue) delete queue[x]; const r = await cmd({ cmd: 'set', v: q }); if (!r.ok) for (const x in q) delete hold[x]; }, 70);
}
let sayUntil = 0, lastLog = 0;
function say(t, c = '') { $('tapeText').textContent = t; $('tape').className = 'tape ' + c; $('tape').title = t; sayUntil = performance.now() + 6000; }

let es; function connect() {
  es = new EventSource('/events');
  es.onmessage = e => { const first = !S; S = JSON.parse(e.data); update(); if (first) redrawAll(); };
  es.onerror = () => { say('Program bağlantısı koptu.', 'e'); if (S) { S = null; } };
}
addEventListener('pagehide', () => navigator.sendBeacon('/bye'));

// ---------- cizim yardimcilari ----------
const surfaces = [];
function surface(c, draw) { const s = { c, w: +c.dataset.w, h: +c.dataset.h, g: c.getContext('2d'), draw }; surfaces.push(s); return s; }
function fit() {
  scale = Math.min(innerWidth / 1600, innerHeight / 960); dpr = devicePixelRatio || 1;
  $('rack').style.transform = `translate(${(innerWidth - 1600 * scale) / 2}px,${(innerHeight - 960 * scale) / 2}px) scale(${scale})`;
  for (const s of surfaces) { const k = Math.min(3, Math.max(1, scale * dpr)); s.k = k; s.c.width = Math.round(s.w * k); s.c.height = Math.round(s.h * k); s.c.style.width = s.w + 'px'; s.c.style.height = s.h + 'px'; s.face = null; }
  redrawAll();
}
function paint(s) { const g = s.g; g.setTransform(s.k, 0, 0, s.k, 0, 0); g.clearRect(0, 0, s.w, s.h); s.draw(g, s); }
function redrawAll() { for (const s of surfaces) paint(s); }
const rr = (g, x, y, w, h, r) => { g.beginPath(); g.roundRect(x, y, w, h, r); };
function text(g, t, x, y, px, col, w = 400, al = 'center') { g.font = `${w} ${px}px ${F}`; g.fillStyle = col; g.textAlign = al; g.textBaseline = 'middle'; g.fillText(t, x, y); }
function screw(g, x, y, a) { const q = g.createRadialGradient(x - 1, y - 1, 0, x, y, 5); q.addColorStop(0, '#d9d4c8'); q.addColorStop(1, '#5a564e'); g.fillStyle = q; g.beginPath(); g.arc(x, y, 4.2, 0, 7); g.fill(); g.strokeStyle = '#1c1a17'; g.lineWidth = 1.1; g.beginPath(); g.moveTo(x - 3 * Math.cos(a), y - 3 * Math.sin(a)); g.lineTo(x + 3 * Math.cos(a), y + 3 * Math.sin(a)); g.stroke(); }

// ---------- ibreli gosterge ----------
const gauges = [];
const vuPos = v => { const p = [[-20, 0], [-10, .2], [-7, .3], [-5, .4], [-3, .52], [0, .72], [3, 1]]; if (v <= -20) return Math.max(-.03, (v + 20) * .004); for (let i = 1; i < p.length; i++) if (v <= p[i][0]) return p[i - 1][1] + (v - p[i - 1][0]) / (p[i][0] - p[i - 1][0]) * (p[i][1] - p[i - 1][1]); return 1.03; };
const logPos = v => v <= 0 ? 0 : v < 1 ? v * .12 : .12 + Math.log10(v) / 2 * .88;
function gauge(parent, o) {
  const c = document.createElement('canvas'), small = parent === 'txGauges'; c.dataset.w = small ? 128 : 144; c.dataset.h = small ? 156 : 176; c.setAttribute('role', 'img'); $(parent).append(c);
  const G = { ...o, ftxt: o.txt || (v => tr(v, o.d) + o.u), txt: '—', lab: '—', x: o.rest || 0, to: o.rest || 0, v: 0, on: false, live: false, last: -9, key: '' };
  G.s = surface(c, g => drawGauge(g, G)); G.c = c; gauges.push(G); return G;
}
function drawFace(G) {
  const s = G.s, cv = document.createElement('canvas'); cv.width = s.c.width; cv.height = s.c.height; const g = cv.getContext('2d'); g.scale(s.k, s.k);
  const W = s.w, H = s.h, m = 8, wh = H * .60, sc = G.scale();
  let q = g.createLinearGradient(0, 0, W * .5, H); q.addColorStop(0, '#4b403a'); q.addColorStop(.18, '#221b18'); q.addColorStop(1, '#0f0c0b'); g.fillStyle = q; rr(g, 1, 1, W - 2, H - 2, 11); g.fill(); g.strokeStyle = '#ffffff24'; g.lineWidth = 1; rr(g, 2, 2, W - 4, H - 4, 10); g.stroke();
  // kadran kagidi
  g.save(); rr(g, m, m, W - 2 * m, wh, 6); g.clip(); q = g.createRadialGradient(W / 2, wh * .95, 5, W / 2, wh * .7, W * .72);
  if (G.on) { q.addColorStop(0, '#fff3cd'); q.addColorStop(.6, '#f6e4b2'); q.addColorStop(1, '#d9bd7e'); } else { q.addColorStop(0, '#cbbf9f'); q.addColorStop(1, '#a29572'); } g.fillStyle = q; g.fillRect(0, 0, W, H);
  const cx = W / 2, A = G.A = .86, R = G.R = (W / 2 - m - 7) / Math.sin(A), cy = G.cy = m + 13 + R;
  const ang = p => -Math.PI / 2 + (p - .5) * 2 * A, at = (p, r) => [cx + Math.cos(ang(p)) * r, cy + Math.sin(ang(p)) * r];
  for (const z of sc.zones || []) { g.strokeStyle = z[2]; g.lineWidth = 6; g.beginPath(); g.arc(cx, cy, R - 4, ang(sc.pos(z[0])), ang(sc.pos(z[1]))); g.stroke(); }
  g.strokeStyle = '#2a211a'; g.lineWidth = 1.2; g.beginPath(); g.arc(cx, cy, R - 8, ang(0), ang(1)); g.stroke();
  for (const v of sc.minor || []) { const p = sc.pos(v), a = at(p, R - 8), b = at(p, R - 2.5); g.lineWidth = .9; g.beginPath(); g.moveTo(...a); g.lineTo(...b); g.stroke(); }
  const px = W > 135 ? 12.5 : 11.5;
  for (const v of sc.major) { const p = sc.pos(v), a = at(p, R - 8), b = at(p, R + .5), t = at(p, R - 18); g.lineWidth = 1.7; g.beginPath(); g.moveTo(...a); g.lineTo(...b); g.stroke(); text(g, (sc.sign && v > 0 ? '+' : '') + String(v).replace('-', '−'), t[0], t[1], px, '#2a211a', 600); }
  text(g, sc.unit, cx, cy - R * .40, 13.5, '#2a211a', 600); g.restore();
  // alt bakalit ve etiket
  g.strokeStyle = '#000'; g.lineWidth = 2; rr(g, m, m, W - 2 * m, wh, 6); g.stroke();
  text(g, G.title, W / 2, H * .765, G.title.length > 14 && W < 135 ? 11 : 12.5, '#f0e7cf', 600); screw(g, 13, H - 13, .7); screw(g, W - 13, H - 13, 2.1);
  return cv;
}
function drawGauge(g, G) {
  const s = G.s; if (!s.k) return; if (!s.face) s.face = drawFace(G); g.save(); g.setTransform(1, 0, 0, 1, 0, 0); g.drawImage(s.face, 0, 0); g.restore();
  const W = s.w, H = s.h, m = 8, wh = H * .60, a = -Math.PI / 2 + (clamp(G.x, -.04, 1.04) - .5) * 2 * G.A, cx = W / 2, cy = G.cy, L = G.R - 3;
  g.save(); rr(g, m, m, W - 2 * m, wh, 6); g.clip();
  g.strokeStyle = '#0003'; g.lineWidth = 2.6; g.beginPath(); g.moveTo(cx + 3, cy + 4); g.lineTo(cx + 3 + Math.cos(a) * L, cy + 4 + Math.sin(a) * L); g.stroke();
  g.strokeStyle = G.red ? '#a51d12' : '#17110d'; g.lineWidth = 1.7; g.beginPath(); g.moveTo(cx, cy); g.lineTo(cx + Math.cos(a) * L, cy + Math.sin(a) * L); g.stroke();
  const q = g.createLinearGradient(0, m, W * .55, wh); q.addColorStop(0, '#ffffff66'); q.addColorStop(.38, '#ffffff10'); q.addColorStop(.4, '#fff0'); g.fillStyle = q; g.fillRect(0, 0, W, H); g.restore();
  g.save(); rr(g, m, m, W - 2 * m, wh, 6); g.clip(); g.fillStyle = '#17110f'; g.beginPath(); g.arc(cx, cy + 9, 17, Math.PI, 0); g.lineTo(cx + 17, H); g.lineTo(cx - 17, H); g.fill(); g.restore();
  text(g, G.txt, cx, H - 19, 15, G.on && G.live ? '#ffc661' : '#8b7f6b', 600);
}
const lin = (a, b) => v => (v - a) / (b - a), range = (a, b, st) => { const r = []; for (let v = a; v <= b + 1e-9; v += st) r.push(Math.round(v * 1000) / 1000); return r; };
const GR = '#5c8a3e', AM = '#d79a21', RD = '#b3261e';
const vuScale = { unit: 'VU', pos: vuPos, major: [-20, -10, -5, 0, 3], minor: [-7, -3, -2, -1, 1, 2], zones: [[0, 3, RD]] };
let dfR = 10, tsR = 3000;
const rx = f => () => S && S.rx.on ? f(S.rx) : null, tx = f => () => S && S.tx.state > 0 ? f(S.tx) : null;
[
  { title: 'SİNYAL', scale: () => ({ unit: 'dBFS', pos: lin(-60, 0), major: range(-60, 0, 20), minor: range(-60, 0, 5), zones: [[-6, 0, RD]] }), get: rx(r => r.pow), d: 1, u: ' dB' },
  { title: 'C / N', scale: () => ({ unit: 'dB', pos: lin(0, 25), major: range(0, 25, 5), minor: range(0, 25, 1), zones: [[0, 3, RD], [3, 6, AM], [6, 25, GR]] }), get: rx(r => r.sig ? r.cn : null), d: 1, u: ' dB' },
  { title: 'MER', scale: () => { const t = S && S.rx.thr != null ? clamp(Math.round(S.rx.thr * 2) / 2, 0, 24) : null; return { unit: 'dB', pos: lin(0, 25), major: range(0, 25, 5), minor: range(0, 25, 1), zones: t == null ? [] : [[0, t, RD], [t, t + 1.5, AM], [t + 1.5, 25, GR]] }; }, fkey: () => S && S.rx.thr != null ? Math.round(S.rx.thr * 2) : 'x', get: rx(r => r.mer), d: 1, u: ' dB' },
  { title: 'ÇÖZME MARJI', scale: () => ({ unit: 'dB', sign: 1, pos: lin(-5, 15), major: range(-5, 15, 5), minor: range(-5, 15, 1), zones: [[-5, 0, RD], [0, 2, AM], [2, 15, GR]] }), get: rx(r => r.mer != null && r.thr != null ? r.mer - r.thr : null), d: 1, u: ' dB' },
  { title: 'SES', scale: () => vuScale, get: rx(r => r.ts || r.nb && !S.cfg.demo && !S.scan.on ? r.vu + 18 : null), txt: v => tr(clamp(v, -40, 9), 0) + ' VU' },
  { title: 'FREKANS KAYMASI', scale: () => ({ unit: 'kHz', sign: 1, pos: lin(-dfR, dfR), major: range(-dfR, dfR, dfR / 2), minor: range(-dfR, dfR, dfR / 10), zones: [[-dfR * .1, dfR * .1, GR]] }), fkey: () => dfR, rest: .5, get: rx(r => { if (r.df == null) return null; const k = r.df / 1000, a = Math.abs(k); for (const x of [2, 10, 50, 200]) if (a < x * .92) { if (x > dfR || a < dfR * .15) dfR = x; break; } return k; }), d: 2, u: ' kHz' },
  { title: 'FAZ HATASI', scale: () => ({ unit: '° RMS', pos: lin(0, 45), major: range(0, 45, 15), minor: range(0, 45, 3), zones: [[0, 15, GR], [15, 28, AM], [28, 45, RD]] }), get: rx(r => r.pe), d: 1, u: '°' },
  { title: 'TAŞIYICI FAZI', scale: () => ({ unit: 'derece', sign: 1, pos: lin(-45, 45), major: [-45, -20, 0, 20, 45], minor: range(-45, 45, 5), zones: [[-10, 10, GR]] }), rest: .5, get: rx(r => r.ph), d: 1, u: '°' },
  { title: 'TS HIZI', scale: () => ({ unit: 'kb/s', pos: lin(0, tsR), major: range(0, tsR, tsR / (tsR % 3 ? 2 : 3)), minor: range(0, tsR, tsR / 10) }), fkey: () => tsR, get: rx(r => { for (const x of [100, 400, 1000, 3000, 6000]) if (r.kbps < x * .95) { tsR = x; break; } return r.ts ? r.kbps : null; }), d: 0, u: ' kb/s' },
  { title: 'TS HATASI', scale: () => ({ unit: 'hata/s', pos: logPos, major: [0, 1, 10, 100], minor: [2, 3, 5, 20, 30, 50], zones: [[0, 1, GR], [1, 10, AM], [10, 100, RD]] }), get: rx(r => r.ts ? r.err_s : null), txt: v => tr(v, 0) + ' /s' },
].forEach(o => gauge('rxGauges', o));
[
  { title: 'TX SEVİYESİ', scale: () => ({ unit: 'dB', pos: lin(-60, 0), major: range(-60, 0, 20), minor: range(-60, 0, 5), zones: [[-10, 0, RD]] }), get: tx(() => -cfg('txAtt')), txt: v => { const w = S.cfg.txW * 10 ** (v / 10); return S.cfg.txW > 0 ? '≈ ' + (w < 1 ? tr(w * 1000, 0) + ' mW' : tr(w, 1) + ' W') : tr(v, 1) + ' dB'; } },
  { title: 'MODÜLATÖR', scale: () => ({ unit: 'dBFS', pos: lin(-30, 0), major: range(-30, 0, 10), minor: range(-30, 0, 2), zones: [[-1, 0, RD]] }), get: tx(t => t.modp), d: 1, u: ' dB' },
  { title: "BEACON'A GÖRE", scale: () => ({ unit: 'dB', sign: 1, pos: lin(-15, 5), major: range(-15, 5, 5), minor: range(-15, 5, 1), zones: [[-15, -1, GR], [-1, 5, RD]] }), get: () => S && S.rx.on ? S.tx.rel : null, idle: () => S && S.rx.on && !S.tx.ref && (!S.rx.nb || S.tx.state === 2) ? 'REF YOK' : '—', d: 1, u: ' dB' },
  { title: 'TS DOLULUĞU', scale: () => ({ unit: '%', pos: lin(0, 100), major: range(0, 100, 25), minor: range(0, 100, 5), zones: [[95, 100, RD]] }), get: tx(t => t.cap ? t.kbps * (1 - t.nul / 100) / t.cap * 100 : null), d: 0, u: ' %' },
  { title: 'MİKROFON', scale: () => vuScale, get: tx(t => t.vu > -89 ? t.vu + 18 : null), txt: v => tr(clamp(v, -40, 9), 0) + ' VU' },
  { title: 'SICAKLIK', scale: () => ({ unit: '°C', pos: lin(0, 100), major: range(0, 100, 25), minor: range(0, 100, 5), zones: [[75, 100, RD]] }), get: rx(r => r.temp), d: 0, u: ' °C' },
  { title: 'YAYIN SÜRESİ', scale: () => { const m = S ? S.cfg.txMax : 10; return { unit: 'dakika', pos: lin(0, m), major: range(0, m, m / 5), minor: range(0, m, m / 20), zones: [[m * .8, m, RD]] }; }, fkey: () => S && S.cfg.txMax, get: tx(t => t.state === 2 ? t.sec / 60 : null), txt: v => Math.floor(v) + ':' + String(Math.round(v * 60) % 60).padStart(2, '0') },
].forEach(o => gauge('txGauges', o));

function aim() {
  for (const G of gauges) {
    const v = G.get(), on = !!(S && S.rx.on) || !!(S && S.tx.state), k = String(G.fkey ? G.fkey() : ''); if (on !== G.on || k !== G.key) { G.on = on; G.key = k; G.s.face = null; G.last = -9; }
    G.live = v != null; G.to = v == null ? (G.rest || 0) - (G.rest ? 0 : .02) : clamp(G.scale().pos(v), -.03, 1.03);
    const t = v == null ? (G.idle ? G.idle() : '—') : G.ftxt(v); if (t !== G.lab) { G.lab = G.txt = t; G.last = -9; G.c.setAttribute('aria-label', G.title + ': ' + t); }
  }
}

// ---------- topuzlar ----------
function knobBody(g, x, y, r, a) {
  g.save(); g.shadowColor = '#000b'; g.shadowBlur = 7; g.shadowOffsetY = 4; g.fillStyle = '#16110f'; g.beginPath(); for (let i = 0; i <= 72; i++) { const t = i / 72 * 2 * Math.PI + a, q = r * (i % 6 < 3 ? 1 : .955); g.lineTo(x + Math.cos(t) * q, y + Math.sin(t) * q); } g.fill(); g.restore();
  let q = g.createRadialGradient(x - r * .3, y - r * .4, 1, x, y, r * .86); q.addColorStop(0, '#6b5d54'); q.addColorStop(.5, '#2d2521'); q.addColorStop(1, '#171210'); g.fillStyle = q; g.beginPath(); g.arc(x, y, r * .82, 0, 7); g.fill();
  q = g.createLinearGradient(x - r, y - r, x + r, y + r); q.addColorStop(0, '#e9e5da'); q.addColorStop(.5, '#8f8a7f'); q.addColorStop(1, '#d3cec2'); g.fillStyle = q; g.beginPath(); g.arc(x, y, r * .42, 0, 7); g.fill();
  g.strokeStyle = '#f7efd9'; g.lineWidth = Math.max(2, r * .07); g.beginPath(); g.moveTo(x + Math.cos(a) * r * .5, y + Math.sin(a) * r * .5); g.lineTo(x + Math.cos(a) * r * .93, y + Math.sin(a) * r * .93); g.stroke();
}
function input(c, o) {                                // surukle, tekerlek, klavye
  c.tabIndex = 0; c.setAttribute('role', 'slider'); c.setAttribute('aria-label', o.name); let d = null;
  c.addEventListener('pointerdown', e => { c.setPointerCapture(e.pointerId); d = { y: e.clientY, x: e.clientX, m: false, a: 0 }; e.preventDefault(); c.focus({ preventScroll: true }); });
  c.addEventListener('pointermove', e => { if (!d) return; const m = (d.y - e.clientY + e.clientX - d.x) / scale; d.y = e.clientY; d.x = e.clientX; d.a += m; if (Math.abs(d.a) > (o.px || 8)) { const n = Math.trunc(d.a / (o.px || 8)); d.a -= n * (o.px || 8); d.m = true; o.step(n); } });
  c.addEventListener('pointerup', e => { if (d && !d.m && o.click) { const b = c.getBoundingClientRect(); o.click((e.clientX - b.left) / scale, (e.clientY - b.top) / scale); } d = null; });
  c.addEventListener('pointercancel', () => d = null);
  c.addEventListener('wheel', e => { e.preventDefault(); o.step(e.deltaY < 0 ? 1 : -1); }, { passive: false });
  c.addEventListener('keydown', e => { const k = { ArrowUp: 1, ArrowRight: 1, ArrowDown: -1, ArrowLeft: -1, PageUp: 5, PageDown: -5 }[e.key]; if (k) { e.preventDefault(); o.step(k); } });
}
function aria(c, v) { c.setAttribute('aria-valuetext', v); }
function rotary(id, name, key, opts, conv = x => x) {
  const c = $(id), sp = 2.35, get = () => opts().findIndex(o => o[0] == cfg(key));
  const pos = (i, n) => -Math.PI / 2 + (n > 1 ? (i / (n - 1) - .5) * 2 * Math.min(sp, .42 * (n - 1)) : 0);
  const s = surface(c, g => {
    const L = opts(), n = L.length, i = get(), x = s.w / 2, y = s.h * .57, r = Math.min(s.w * .235, s.h * .27);
    L.forEach((o, k) => { const a = pos(k, n); g.strokeStyle = '#e9dfc6'; g.lineWidth = 1.6; g.beginPath(); g.moveTo(x + Math.cos(a) * (r + 4), y + Math.sin(a) * (r + 4)); g.lineTo(x + Math.cos(a) * (r + 9), y + Math.sin(a) * (r + 9)); g.stroke(); const co = Math.cos(a), px = n > 8 ? 12 : 13; g.shadowColor = '#000c'; g.shadowBlur = 2; text(g, o[1], x + co * (r + 13), y + Math.sin(a) * (r + 17), px, k === i ? '#ffd37d' : '#f0e7cf', k === i ? 700 : 400, co > .25 ? 'left' : co < -.25 ? 'right' : 'center'); g.shadowBlur = 0; });
    knobBody(g, x, y, r, i < 0 ? Math.PI / 2 : pos(i, n)); if (i >= 0) aria(c, L[i][1]);
  });
  const go = i => { const L = opts(); set(key, conv(L[clamp(i, 0, L.length - 1)][0])); };
  input(c, { name, px: 16, step: n => go(Math.max(0, get()) + Math.sign(n)), click: (px, py) => { const L = opts(), x = s.w / 2, y = s.h * .57; if (Math.hypot(px - x, py - y) < s.h * .2) return go((get() + 1) % L.length); const a = Math.atan2(py - y, px - x); let b = 0, bd = 9; L.forEach((o, k) => { let d = Math.abs(pos(k, L.length) - a); d = Math.min(d, 2 * Math.PI - d); if (d < bd) { bd = d; b = k; } }); go(b); } });
}
function knob(id, name, key, a, b, st, marks, fmt, inv) {
  const c = $(id), A0 = -Math.PI * 1.25, A1 = Math.PI * .25, f = v => { let p = (v - a) / (b - a); if (inv) p = 1 - p; return A0 + p * (A1 - A0); };
  const s = surface(c, g => {
    const x = s.w / 2, y = s.h * .54, r = Math.min(s.w, s.h) * .29, v = cfg(key) ?? a;
    for (let i = 0; i <= 20; i++) { const t = A0 + i / 20 * (A1 - A0); g.strokeStyle = '#e9dfc6'; g.lineWidth = i % 5 ? .9 : 1.7; g.beginPath(); g.moveTo(x + Math.cos(t) * (r + 4), y + Math.sin(t) * (r + 4)); g.lineTo(x + Math.cos(t) * (r + (i % 5 ? 7 : 9)), y + Math.sin(t) * (r + (i % 5 ? 7 : 9))); g.stroke(); }
    g.shadowColor = '#000c'; g.shadowBlur = 2; for (const m of marks) { const t = f(m), co = Math.cos(t); text(g, String(inv ? -m : m).replace('-', '−'), x + co * (r + 12), y + Math.sin(t) * (r + 16), 12, '#f0e7cf', 400, co > .25 ? 'left' : co < -.25 ? 'right' : 'center'); } g.shadowBlur = 0;
    knobBody(g, x, y, r, f(v)); if (fmt) { g.shadowColor = '#000'; g.shadowBlur = 3; text(g, fmt(v), x, s.h - 11, 13.5, '#ffd37d', 600); g.shadowBlur = 0; } aria(c, fmt ? fmt(v) : String(v));
  });
  input(c, { name, px: 5, step: n => set(key, clamp(Math.round(((cfg(key) ?? a) + (inv ? -n : n) * st) / st) * st, a, b)) });
}
const SR = [1500, 1000, 500, 333, 250, 125, 66, 33].reverse();
rotary('rSr', 'Alıcı sembol hızı', 'rxSr', () => SR.map(x => [x, String(x)]));
rotary('rTsr', 'Verici sembol hızı', 'txSr', () => SR.filter(x => x > 33).map(x => [x, String(x)]));
rotary('rMod', 'Modülasyon', 'txMod', () => ['QPSK', '8PSK', '16APSK', '32APSK'].map(x => [x, x]));
rotary('rFec', 'FEC', 'txFec', () => (S ? S.tx.fecs : ['3/4']).map(x => [x, x]));
rotary('rSrc', 'Yayın kaynağı', 'txSrc', () => [['test', 'TEST'], ['cam', 'KAMERA'], ['screen', 'EKRAN'], ['file', 'DOSYA'], ['obs', 'OBS']]);
knob('kGain', 'RF kazancı', 'rxGain', 0, 73, 1, [0, 20, 40, 60], v => tr(v, 0) + ' dB');
knob('kPwr', 'Verici gücü', 'txAtt', 0, 60, .5, [0, 15, 30, 45, 60], v => tr(-v, 1) + ' dB', true);
knob('kVol', 'Ses', 'vol', 0, 100, 2, [], null);

// ---------- bant plani ----------
// Dar bant: AMSAT-DL (iki yanda ve ortada beacon'lar). Genis bant: AMSAT-DL / BATC surum 3, 6 Subat 2021.
const SHIFT = 8089.5, LO = 10489.4, HI = 10499.6, GAP = 10490.25, YEL = '#e6c04a', GRN = '#6fae7c', BLU = '#6c9fc4', ORG = '#d98a5a', PUR = '#a98cc4', RED = '#ff6a54';
const NB = [
  [10489.500, 10489.505, YEL, 'ALT BEACON', '', 'CW beacon 10489,500 ve koruma bandı. Yayın yapılmaz.'],
  [10489.505, 10489.540, GRN, 'CW', 'CW', 'Yalnız CW.'],
  [10489.540, 10489.580, BLU, 'SAYISAL 500 Hz', 'DAR', 'Sayısal kipler, en çok 500 Hz.'],
  [10489.580, 10489.650, BLU, 'SAYISAL 2700 Hz', 'SAYI', 'Sayısal kipler, en çok 2700 Hz.'],
  [10489.650, 10489.745, ORG, 'SSB', 'SSB', 'Yalnız SSB, en çok 2700 Hz.'],
  [10489.745, 10489.755, YEL, 'ORTA BEACON', '', '400 bit/s BPSK beacon 10489,750 ve koruma bandı. Yayın yapılmaz.'],
  [10489.755, 10489.850, ORG, 'SSB', 'SSB', 'Yalnız SSB, en çok 2700 Hz.'],
  [10489.850, 10489.8575, '#cdbd8c', 'BÜLTEN', '', 'Yayın (bülten) frekansı 10489,855.'],
  [10489.8575, 10489.865, RED, 'ACİL', '', 'Uluslararası acil durum frekansı 10489,860. Dinleyin, boş tutun.'],
  [10489.865, 10489.990, PUR, 'KARIŞIK KİPLER VE YARIŞMA', 'KARIŞIK', 'Bütün kipler, en çok 2700 Hz; özel amaçlı kullanım ve yarışmalar.'],
  [10489.990, 10489.997, YEL, 'VERİ BEACON', '', 'Çoklu ortam beacon 10489,9935, 8APSK 7200 bit/s. Yayın yapılmaz.'],
  [10489.997, 10490.000, YEL, 'ÜST BEACON', '', 'CW beacon 10490,000. Bunun üstünde yayın yapılmaz.']];
const WB = [
  [10490.5, 10492.45, YEL, 'BEACON', 'BEACON', 'Görüntülü beacon 10491,500, 1500 kS, FEC 4/5. Yayın yapılmaz.'],
  [10492.45, 10494, GRN, 'DENEYSEL VE DATV', 'DENEYSEL', 'Geniş ve dar DATV; deneysel kiplerin yeri de burası.'],
  [10494, 10497, GRN, 'GENİŞ VE DAR DATV', 'DATV', 'Bütün hızlar; 1500 kS buraya. Ara sıra bakım yayını olur, öncelik onundur.'],
  [10497, 10499.5, BLU, 'DAR DATV  ≤ 333 kS', 'DAR DATV', '333 kS ve altı önce burayı kullanır.']];
const seq = (a, st, n) => Array.from({ length: n }, (_, i) => Math.round((a + i * st) * 1000) / 1000);
const CH = [[1000, seq(10493.25, 1.5, 3), 'geniş'], [333, seq(10492.75, .5, 14), 'dar'], [125, seq(10492.75, .25, 27), 'çok dar']];
const segOf = f => (f < GAP ? NB : WB).find(s => f >= s[0] - 1e-7 && f < s[1] + 1e-7), isNb = f => f < GAP;
const modeOf = f => f < 10489.54 || f >= 10489.9965 ? 'CW' : f >= 10489.745 && f < 10489.755 || f >= 10489.99 ? 'PSK' : 'USB', fq = f => tr(f, isNb(f) ? 4 : 3);

// ---------- akort ----------
const fkey = () => tuneTx ? 'txFreq' : 'rxFreq', skey = () => tuneTx ? 'txSr' : 'rxSr';
function tuneTo(f, sr) {
  const p = tuneTx || !isNb(f) ? 1e3 : 1e4; f = clamp(Math.round(f * p) / p, LO, HI); if (tuneTx) f = clamp(f, 10492.6, 10499.4);
  if (sr && !isNb(f) && !tuneTx) set('rxSr', clamp(sr, 25, 2000)); else if (!tuneTx && Math.abs(f - 10491.5) < .01 && cfg('rxSr') !== 1500) set('rxSr', 1500);
  set(fkey(), f); if (cfg('link') && !(S && S.tx.state === 2)) { if (tuneTx) hold.rxFreq = { v: f, t: performance.now() + 1500 }; else if (f > 10492.45 && f < 10499.45) hold.txFreq = { v: f, t: performance.now() + 1500 }; }
  if (!pieces().some(q => f >= q[0] && f <= q[1])) look('all');
}
function stepFreq(n) {
  const f = cfg(fkey()) ?? 10491.5; if (!tuneTx && isNb(f)) { const g = Math.round((f + n * (fine ? .0001 : .001)) * 1e4) / 1e4; return tuneTo(g > 10490.0005 ? 10491.5 : Math.max(g, 10489.5)); }
  if (fine) return tuneTo(f + n * .005); let g = Math.round(f * 4) + n; if (!tuneTx) { if (g / 4 < 10492.75 && n < 0) return tuneTo(f > 10491.6 ? 10491.5 : 10490); if (g / 4 < 10492.75) g = 10492.75 * 4; } tuneTo(clamp(g / 4, 10492.75, 10499.25));
}
let tuneA = 0; const sTune = surface($('kTune'), g => { const x = 66, y = 62, r = 52; g.fillStyle = '#0005'; g.beginPath(); g.arc(x, y, r + 7, 0, 7); g.fill(); knobBody(g, x, y, r, tuneA); g.fillStyle = '#0009'; g.beginPath(); g.arc(x + Math.cos(tuneA + .9) * r * .62, y + Math.sin(tuneA + .9) * r * .62, 7, 0, 7); g.fill(); });
input($('kTune'), { name: 'Akort', px: 9, step: n => { tuneA += n * (fine ? .12 : .35); stepFreq(n); } });

// Skala parcalari: [alt MHz, ust MHz, sol x, sag x]. TUM BAND'da dar bant buyutulmus durur, yoksa 51 noktaya sigardi
const DW = 1056, DH = 168, VIEWS = { all: [[10489.488, 10490.012, 0, 330], [10490.38, 10499.62, 342, DW]], nb: [[10489.488, 10490.012, 0, DW]], wb: [[10490.38, 10499.62, 0, DW]] };
let view = 'all'; const pieces = () => VIEWS[view], fx = (q, f) => q[2] + (f - q[0]) / (q[1] - q[0]) * (q[3] - q[2]), xf = (q, x) => q[0] + (x - q[2]) / (q[3] - q[2]) * (q[1] - q[0]), pieceAt = x => pieces().find(q => x >= q[2] - 6 && x <= q[3] + 6) || pieces()[0];
function look(v) { view = v; for (const b of document.querySelectorAll('.keys [data-view]')) { b.classList.toggle('on', b.dataset.view === v); b.setAttribute('aria-pressed', b.dataset.view === v); } paint(sDial); }

// Butun bandin spektrum bellegi, 500 Hz araliklarla
const G0 = 10489.35, GN = 20600, mem = new Float32Array(GN).fill(-1), age = new Float32Array(GN); let specKey = '', specLast = '';
function spectrum() {
  if (!S || !S.spec) return; const k = [S.cfg.demo, S.cfg.rxGain, S.cfg.rxDev, S.cfg.lnbLo, S.cfg.lnbCorr].join(); if (k !== specKey) { specKey = k; mem.fill(-1); } if (S.scan.on && S.spec.d === specLast) return; specLast = S.spec.d;
  const b = atob(S.spec.d), n = b.length, w = S.spec.s, a = S.spec.c - w / 2, e = S.scan.on ? .1 : .04, now = performance.now(), i0 = Math.max(0, Math.ceil((a + w * e - G0) * 2000)), i1 = Math.min(GN - 1, Math.floor((a + w * (1 - e) - G0) * 2000));
  for (let i = i0; i <= i1; i++) { let p = (G0 + i / 2000 - a) / w * n - .5; if (n > 1000 && Math.abs(p - n / 2) < 4) p = n / 2 - 6; const j = clamp(Math.floor(p), 0, n - 2), v = b.charCodeAt(j) * (1 - p + j) + b.charCodeAt(j + 1) * (p - j); mem[i] = Math.max(0, v / 6 - 1); age[i] = now; }
}

const TOP = 27, BOT = DH - 27;
function dialPiece(g, q) {
  const [a, b, x0, x1] = q, nb = b < GAP, X = f => fx(q, f), zoom = pieces().length < 2, now = performance.now(); g.save(); g.beginPath(); g.rect(x0, 0, x1 - x0, DH); g.clip(); g.fillStyle = '#0b1410'; g.fillRect(x0, TOP, x1 - x0, BOT - TOP);
  // bolumler
  const segs = nb ? NB : WB, wide = s => X(s[1]) - X(s[0]), fits = (t, w, px) => { g.font = `600 ${px}px ${F}`; return g.measureText(t).width < w - 3; };
  for (const s of segs) { g.fillStyle = s[2] + '26'; g.fillRect(X(s[0]), TOP, Math.max(1, wide(s) - 1), BOT - TOP); g.fillStyle = s[2]; g.fillRect(X(s[0]), TOP, Math.max(1, wide(s) - 1), 2.5); const t = [s[3], s[4]].find(t => t && fits(t, wide(s), 11.5)); if (t) text(g, t, (X(s[0]) + X(s[1])) / 2, TOP + 11, 11.5, s[2], 600); }
  // tavsiye edilen kanallar: 1 MS, 333 kS, 125 kS siralari
  const cur = cfg('rxFreq'), sr = cfg('rxSr'); let y0 = TOP + 19;
  if (!nb) {
    const box = (f, w, y, c) => { const h = w * .6 / 1000; g.fillStyle = c; g.fillRect(X(f - h), y, Math.max(2, X(f + h) - X(f - h) - 1), 5); }; box(10491.5, 1500, y0, YEL + (Math.abs(cur - 10491.5) < .01 ? '' : '90'));
    CH.forEach(([w, l], r) => { for (const f of l) { const on = Math.abs(f - cur) < .001 && (r ? r > 1 ? sr < 200 : sr >= 200 && sr <= 510 : sr > 510); box(f, w, y0 + r * 7, on ? '#ffd37d' : f > 10497 ? BLU + '90' : GRN + '90'); } }); y0 += 21;
  } else for (const [f, c, t] of [[10489.5, YEL, ''], [10489.75, YEL, ''], [10489.855, '#cdbd8c', 'BÜLTEN'], [10489.86, RED, 'ACİL'], [10489.9935, YEL, ''], [10490, YEL, '']]) { g.strokeStyle = c + 'b0'; g.lineWidth = 1; g.setLineDash([3, 3]); g.beginPath(); g.moveTo(X(f), TOP + 3); g.lineTo(X(f), BOT); g.stroke(); g.setLineDash([]); if (t && !zoom && c === RED) text(g, t, X(f) + 3, TOP + 24, 11, c, 600, 'left'); }
  // izgara, tarama penceresi, secili kanal
  g.strokeStyle = '#4ad07a1c'; g.lineWidth = 1; g.beginPath(); for (let i = 1; i < 5; i++) { const y = y0 + (BOT - y0) * i / 5; g.moveTo(x0, y); g.lineTo(x1, y); } g.stroke();
  if (S && S.scan.on && S.spec) { const h = S.spec.s * .4; g.fillStyle = '#7dffa61c'; g.fillRect(X(S.spec.c - h), TOP, X(S.spec.c + h) - X(S.spec.c - h), BOT - TOP); }
  const band = (f, lo, hi, col) => { g.fillStyle = col; g.fillRect(X(f + lo), TOP, Math.max(1.5, X(f + hi) - X(f + lo)), BOT - TOP); }, half = (s, al) => cfg(s) * (1 + cfg(al)) / 2000, showTx = S && (S.tx.state || !cfg('link') || tuneTx);
  if (S && !S.scan.on) { if (isNb(cur)) modeOf(cur) === 'USB' ? band(cur, .0002, .0029, '#ff5a4550') : band(cur, -.0004, .0004, '#ff5a4550'); else { const h = half('rxSr', 'rxAlpha'); band(cur, -h, h, '#ff5a4526'); } } if (showTx) { const h = half('txSr', 'txAlpha'); band(cfg('txFreq'), -h, h, '#ffc04524'); }
  // depolu fosfor: alicinin su an gordugu pencere parlak, eski bolumler soluk
  const Y = v => BOT - 3 - clamp(v / (nb ? 34 : 22), 0, 1) * (BOT - y0 - 6), val = []; for (let x = x0; x < x1; x++) { const i0 = clamp(Math.floor((xf(q, x) - G0) * 2000), 0, GN - 1), i1 = clamp(Math.floor((xf(q, x + 1) - G0) * 2000), i0, GN - 1); let s = 0, m = 0, k = 0; for (let i = i0; i <= i1; i++) if (mem[i] >= 0) { s += mem[i]; m = Math.max(m, mem[i]); k++; } val.push([k ? nb ? m : s / k : -1, now - age[i0] > 700]); }
  for (const old of [true, false]) { g.beginPath(); let run = false; val.forEach(([v, o], i) => { if (v < 0 || o !== old) { run = false; return; } run ? g.lineTo(x0 + i, Y(v)) : g.moveTo(x0 + i, Y(v)); run = true; }); g.strokeStyle = old ? S && S.scan.on ? '#4ad07aa0' : '#4ad07a60' : '#7dffa6'; g.lineWidth = 1.4; g.shadowColor = old ? '#0000' : '#3dff7c'; g.shadowBlur = old ? 0 : 7; g.stroke(); g.shadowBlur = 0; }
  if (S) for (const f of S.scan.list) if (!!f[3] === nb) { const x = X(f[0]); g.fillStyle = '#ffd37d'; g.beginPath(); g.moveTo(x - 4, y0 - 1); g.lineTo(x + 4, y0 - 1); g.lineTo(x, y0 + 6); g.fill(); }
  // olcekler: ustte alis, altta veris
  const ink = '#2a1b08', mhz = (f, d) => f.toFixed(d).replace('.', ','), tick = (f, h, up) => { g.fillStyle = ink; g.fillRect(X(f) - .6, up ? TOP - h : BOT, 1.3, h); };
  if (nb) { const st = zoom ? .05 : .1, n = Math.round(.5 / st), mi = zoom ? .005 : .01; for (let i = 0; i <= Math.round(.5 / mi); i++) { const h = i % 5 ? 4 : 7; tick(10489.5 + i * mi, h, 1); tick(10489.5 + i * mi, h, 0); } for (let i = 0; i <= n; i++) { const f = 10489.5 + i * st, x = X(f), al = i ? i === n ? 'right' : 'center' : 'left', dx = i ? i === n ? 5 : 0 : -5, full = zoom || !i || i === n; text(g, full ? mhz(f, zoom ? 2 : 1) : ',' + mhz(f, 1).slice(-1), x + dx, 9, 13, ink, 700, al); text(g, full ? mhz(f - SHIFT, zoom ? 2 : 1) : ',' + mhz(f - SHIFT, 1).slice(-1), x + dx, DH - 9, 13, ink, 700, al); } }
  else { for (let i = 0; i <= 36; i++) { const f = 10490.5 + i / 4, h = i % 4 === 2 ? 8 : 5; tick(f, h, 1); tick(f, i % 4 ? 5 : 8, 0); } for (let f = 10491; f <= 10499; f++) text(g, String(f), X(f), 9, 13, ink, 700); for (let v = 2401; v <= 2410; v++) { const x = X(v + SHIFT); if (x > x0 + 44 && x < x1 - 30) text(g, String(v), x, DH - 9, 13, ink, 700); } text(g, 'ALIŞ', x0 + 3, 9, 11.5, '#6d1a10', 700, 'left'); text(g, 'VERİŞ', x0 + 3, DH - 9, 11.5, '#6d1a10', 700, 'left'); }
  const ptr = (f, c, w) => { if (f < a || f > b) return; const x = X(f); g.fillStyle = '#0005'; g.fillRect(x + 2, 0, w, DH); g.fillStyle = c; g.fillRect(x - w / 2, 0, w, DH); }; if (showTx) ptr(cfg('txFreq'), '#ffb02e', 2.4); if (S && !S.scan.on) ptr(cur, '#e0281a', nb ? 2.4 : 3);
  g.restore();
}
function near(q, x) { let b = null, d = 9; if (S) for (const f of S.scan.list) if (f[0] >= q[0] && f[0] <= q[1]) { const e = Math.abs(fx(q, f[0]) - x), m = f[3] ? 7 : Math.max(7, (fx(q, f[0] + f[1] / 2000) - fx(q, f[0]))); if (e < m && (!b || e < d)) { b = f; d = e; } } return b; }
const sDial = surface($('dial'), g => {
  const lit = S && (S.rx.on || S.tx.state); let q = g.createLinearGradient(0, 0, 0, DH); q.addColorStop(0, lit ? '#ffe2a0' : '#8c7d5c'); q.addColorStop(.19, lit ? '#f3c264' : '#7c6e50'); q.addColorStop(1, lit ? '#eab552' : '#75684b'); g.fillStyle = q; g.fillRect(0, 0, DW, DH);
  for (const p of pieces()) dialPiece(g, p); if (pieces().length > 1) { const a = pieces()[0][3], b = pieces()[1][2]; q = g.createLinearGradient(a, 0, b, 0); q.addColorStop(0, '#15110f'); q.addColorStop(.5, '#4b403a'); q.addColorStop(1, '#15110f'); g.fillStyle = q; g.fillRect(a, 0, b - a, DH); }
  if (S && !S.rx.on && !S.rx.want) { const p = pieces()[pieces().length - 1]; text(g, 'SPEKTRUM İÇİN ALICIYI AÇIN', (p[2] + p[3]) / 2, BOT - 24, 14, '#7dffa690', 400); }
  q = g.createLinearGradient(0, 0, 0, DH); q.addColorStop(0, '#ffffff36'); q.addColorStop(.3, '#ffffff08'); q.addColorStop(.31, '#fff0'); g.fillStyle = q; g.fillRect(0, 0, DW, DH);
});
input($('dial'), { name: 'Frekans kadranı', px: 14, step: stepFreq, click: x => {
  const q = pieceAt(x), f = xf(q, x), hit = !tuneTx && near(q, x); if (hit) return tuneTo(hit[0], hit[3] ? 0 : hit[1]); if (isNb(f) && !tuneTx) { const m = [10489.5, 10489.75, 10489.855, 10489.86, 10489.9935, 10490].find(z => Math.abs(fx(q, z) - x) < 4); return tuneTo(m || Math.round(clamp(f, 10489.5, 10490) * (fine ? 1e4 : 1e3)) / (fine ? 1e4 : 1e3)); }
  if (fine) tuneTo(f); else if (f < 10492.4 && !tuneTx) tuneTo(10491.5); else tuneTo(clamp(Math.round(f * 4) / 4, 10492.75, 10499.25)); } });
for (const b of document.querySelectorAll('.keys [data-view]')) b.onclick = () => look(b.dataset.view);

// ---------- band tarama ve bulunan yayinlar ----------
$('btnSweep').onclick = async () => { const on = !(S && S.scan.on), r = await cmd({ cmd: 'scan', on }); if (r.ok && on) { mem.fill(-1); look('all'); } };
let foundKey = '';
function found() {
  const c = S.scan, r = S.rx, vis = c.on || r.nb && r.want; $('found').hidden = !vis; cls('btnSweep', 'on', c.on); if (!vis) return; const nb = c.list.filter(f => f[3]), wb = c.list.filter(f => !f[3]);
  $('fHead').textContent = c.on ? r.on ? `TARANIYOR  ${c.i + 1}/${c.n || 1}` : r.err || 'ALICI AÇILIYOR…' : `${fq(cfg('rxFreq'))}  ${modeOf(cfg('rxFreq'))}${S.cfg.demo ? '  (DENEMEDE SES YOK)' : ''}`; $('fNote').textContent = c.lnb != null && c.sweeps > 2 && Math.abs(c.lnb) >= 12 ? `LNB ${c.lnb > 0 ? '+' : '−'}${Math.abs(Math.round(c.lnb))} kHz` : c.sweeps ? `${c.list.length} YAYIN` : '';
  const k = JSON.stringify(c.list) + c.sweeps + c.on + cfg('rxFreq'); if (k === foundKey) return; foundKey = k; const wait = c.on && !c.sweeps ? 'Aranıyor…' : null;
  const fill = (id, l, none) => { if (!l.length) { const p = document.createElement('p'); p.textContent = none; return $(id).replaceChildren(p); } const top = $(id).scrollTop; $(id).replaceChildren(...l.map(f => { const b = document.createElement('button'), s = segOf(f[0]); for (const t of [fq(f[0]), f[3] ? s ? s[2] === YEL ? s[3] : s[3].split(' ')[0] : modeOf(f[0]) : Math.abs(f[0] - 10491.5) < .06 && f[1] === 1500 ? 'BEACON' : f[1] + ' kS', tr(f[2], 0) + ' dB']) { const e = document.createElement('span'); e.textContent = t; b.append(e); } b.classList.toggle('cur', !c.on && Math.abs(f[0] - cfg('rxFreq')) < 2e-4); b.onclick = () => tuneTo(f[0], f[3] ? 0 : f[1]); return b; })); $(id).scrollTop = top; };
  fill('fNb', nb, wait || (!c.sweeps ? 'Yayınları listelemek için TARA tuşuna basın.' : wb.length ? 'Yayın görülmedi. Bu transponder dikey polarizasyondadır: LNB 13 V ile beslenmeli.' : 'Yayın görülmedi.')); fill('fWb', wb, wait || (!c.sweeps ? '' : nb.length ? 'Yayın görülmedi. Bu transponder yatay polarizasyondadır: LNB 18 V ile beslenmeli.' : 'Yayın görülmedi. Kazancı ve anteni denetleyin.'));
}

// ---------- bant plani karti ----------
$('btnPlan').onclick = () => {
  const go = (f, sr) => { $('card').close(); if (tuneTx && isNb(f)) tuneTx = false; tuneTo(f, sr); }, el = (t, h, c) => { const e = document.createElement(t); if (h != null) e.innerHTML = h; if (c) e.className = c; return e; };
  const table = (l, d) => { const t = el('table', '<tr><th>Alış MHz</th><th>Veriş MHz</th><th>Kullanım</th></tr>'); for (const s of l) { const beacon = s[2] === YEL, u = beacon ? '—' : `${tr(s[0] - SHIFT, d)} – ${tr(s[1] - SHIFT, d)}`, r = el('tr', `<td><i style="background:${s[2]}"></i>${tr(s[0], d)} – ${tr(s[1], d)}</td><td>${u}</td><td><b>${s[3]}</b> <small>${s[5]}</small></td>`); r.dataset.f = 1; r.onclick = () => go({ 'ALT BEACON': 10489.5, 'ORTA BEACON': 10489.75, 'VERİ BEACON': 10489.9935, 'ÜST BEACON': 10490, 'BÜLTEN': 10489.855, 'ACİL': 10489.86, 'BEACON': 10491.5 }[s[3]] || (isNb(s[0]) ? s[0] + .001 : s[0] < 10493 ? 10493.25 : s[0] < 10495 ? 10494.75 : 10497.25)); t.append(r); } return t; };
  const A = el('div', '<h4>Dar bant transponderi</h4><p>Alış 10489,500 – 10490,000, dikey polarizasyon (LNB 13 V). Veriş 2400,000 – 2400,500, sağ dairesel. Bu program burada yalnız dinler.</p>'), B = el('div', '<h4>Geniş bant transponderi (DATV)</h4><p>Alış 10490,500 – 10499,500, yatay polarizasyon (LNB 18 V). Veriş 2401,000 – 2410,000, sağ dairesel.</p>');
  A.append(table(NB, 4), el('p', '<br>Hiçbir yayın beacon\'dan güçlü olamaz. FM ve 2,7 kHz\'den geniş kip kullanılmaz. Alt beacon\'ın altında, üst beacon\'ın üstünde yayın yapılmaz.')); B.append(table(WB, 3));
  for (const [w, l, n, t] of [[1000, CH[0][1], 'Geniş', '1000 ve 1500 kS (1500 kS son ikisine)'], [333, CH[1][1], 'Dar', '333 ve 250 kS; ilk dokuzunda 500 kS de olur'], [125, CH[2][1], 'Çok dar', '125, 66 ve 33 kS']]) { B.append(el('p', `<b>${n} kanallar</b> &nbsp;${t}`)); B.lastChild.style.margin = '10px 0 0'; const c = el('div', null, 'chips'); for (const f of l) { const b = el('button', tr(f, 2)); b.title = 'Veriş ' + tr(f - SHIFT, 2); b.onclick = () => go(f, w); c.append(b); } B.append(c); }
  B.append(el('ul', '<li>QPSK yayın beacon\'dan en az 1 dB zayıf olmalı.</li><li>10 dakikadan uzun yayın yapılmaz; önce bakın, sonra yayına geçin.</li><li>333 kS ve altı önce 10497 MHz\'in üstünü kullanır.</li><li>Düzenli çevrimler 10499,25 MHz\'te, 333 kS ile yapılır.</li><li>10494 – 10497 MHz ara sıra bakım yayınına ayrılır.</li>')); $('plans').replaceChildren(A, B); $('plans').append(el('small', 'Kaynak: AMSAT-DL dar bant planı; AMSAT-DL / BATC geniş bant planı sürüm 3, 6 Şubat 2021. Bir satıra ya da kanala basınca alıcı oraya gider.')); $('card').showModal(); $('card').scrollTop = 0;
};
// ---------- faz osiloskobu ----------
const scopeBuf = document.createElement('canvas'); scopeBuf.width = scopeBuf.height = 500; const sb = scopeBuf.getContext('2d');
function scopeData() {
  sb.globalCompositeOperation = 'source-over'; sb.fillStyle = 'rgba(4,16,9,.38)'; sb.fillRect(0, 0, 500, 500); if (!S || !S.con) return;
  const b = atob(S.con); sb.globalCompositeOperation = 'lighter'; sb.fillStyle = S.rx.lock ? 'rgba(120,255,160,.75)' : 'rgba(120,255,160,.35)'; for (let i = 0; i < b.length; i += 2) { const x = 250 + (b.charCodeAt(i) - 128) / 60 * 140, y = 250 - (b.charCodeAt(i + 1) - 128) / 60 * 140; sb.beginPath(); sb.arc(x, y, 3.4, 0, 7); sb.fill(); }
}
const sScope = surface($('scope'), g => {
  const c = 125, r = 108; let q = g.createLinearGradient(0, 0, 250, 250); q.addColorStop(0, '#8f8a80'); q.addColorStop(.5, '#3b3732'); q.addColorStop(1, '#a29c90'); g.fillStyle = q; g.beginPath(); g.arc(c, c, 123, 0, 7); g.fill(); g.fillStyle = '#0c0a09'; g.beginPath(); g.arc(c, c, 114, 0, 7); g.fill();
  g.save(); g.beginPath(); g.arc(c, c, r, 0, 7); g.clip(); g.fillStyle = '#04100a'; g.fillRect(0, 0, 250, 250); g.drawImage(scopeBuf, c - r, c - r, 2 * r, 2 * r); g.strokeStyle = '#7dffa638'; g.lineWidth = 1; g.beginPath(); for (const k of [-.75, -.5, -.25, 0, .25, .5, .75]) { g.moveTo(c + k * r, 0); g.lineTo(c + k * r, 250); g.moveTo(0, c + k * r); g.lineTo(250, c + k * r); } g.stroke();
  g.strokeStyle = '#7dffa680'; for (let i = 0; i < 24; i++) { const a = i * Math.PI / 12, k = i % 3 ? .95 : .9; g.beginPath(); g.moveTo(c + Math.cos(a) * r * k, c + Math.sin(a) * r * k); g.lineTo(c + Math.cos(a) * r, c + Math.sin(a) * r); g.stroke(); }
  for (const d of [0, 90, 180, 270]) text(g, d + '°', c + Math.cos(d * Math.PI / 180) * r * .8, c - Math.sin(d * Math.PI / 180) * r * .8 - (d % 180 ? 0 : 8), 12, '#a9ffc4', 600);
  q = g.createRadialGradient(c - 38, c - 50, 4, c, c, r); q.addColorStop(0, '#ffffff2e'); q.addColorStop(.45, '#ffffff05'); q.addColorStop(1, '#0009'); g.fillStyle = q; g.fillRect(0, 0, 250, 250); g.restore();
});
const sClock = surface($('clock'), g => {
  const c = 61, d = new Date(), s = d.getUTCSeconds(), m = d.getUTCMinutes() + s / 60, h = d.getUTCHours() + m / 60; g.fillStyle = '#15110f'; g.beginPath(); g.arc(c, c, 59, 0, 7); g.fill(); g.strokeStyle = '#a39e93'; g.lineWidth = 2; g.stroke(); const q = g.createRadialGradient(c - 10, c - 14, 4, c, c, 52); q.addColorStop(0, '#fbf0cf'); q.addColorStop(1, '#dfcb96'); g.fillStyle = q; g.beginPath(); g.arc(c, c, 52, 0, 7); g.fill();
  for (let i = 0; i < 60; i++) { const a = i * Math.PI / 30, k = i % 5 ? 49 : 45; g.strokeStyle = '#2a211a'; g.lineWidth = i % 5 ? .8 : 2; g.beginPath(); g.moveTo(c + Math.cos(a) * k, c + Math.sin(a) * k); g.lineTo(c + Math.cos(a) * 51, c + Math.sin(a) * 51); g.stroke(); } for (const [t, a] of [['12', -90], ['3', 0], ['6', 90], ['9', 180]]) text(g, t, c + Math.cos(a * Math.PI / 180) * 36, c + Math.sin(a * Math.PI / 180) * 36, 14, '#2a211a', 700);
  const hand = (v, l, w, col) => { const a = v * 2 * Math.PI - Math.PI / 2; g.strokeStyle = col; g.lineWidth = w; g.lineCap = 'round'; g.beginPath(); g.moveTo(c - Math.cos(a) * 7, c - Math.sin(a) * 7); g.lineTo(c + Math.cos(a) * l, c + Math.sin(a) * l); g.stroke(); g.lineCap = 'butt'; }; hand(h / 12, 27, 4, '#1d1612'); hand(m / 60, 42, 2.8, '#1d1612'); hand(s / 60, 45, 1.2, '#b3261e');
});

// ---------- dugmeler ----------
const sw = (id, on) => $(id).setAttribute('aria-checked', !!on), cls = (id, c, on) => $(id).classList.toggle(c, !!on);
$('swRx').onclick = () => cmd({ cmd: 'rx', on: !(S && S.rx.want) });
$('swDemo').onclick = async () => { const live = S.cfg.demo; const r = await cmd({ cmd: 'set', v: { demo: !live } }); if (r.ok) { mem.fill(-1); foundKey = ''; say(live ? 'CANLI: gerçek donanım kullanılacak.' : 'DENEME: göstergeler yapay sinyali ölçer, RF yok.', 'w'); } };
$('swSel').onclick = () => { tuneTx = !tuneTx; update(); redrawAll(); };
$('swLink').onclick = () => set('link', !cfg('link'));
$('btnFine').onclick = () => { fine = !fine; cls('btnFine', 'on', fine); };
$('btnBeacon').onclick = () => { tuneTx = false; tuneTo(10491.5); };
$('btnRec').onclick = () => cmd({ cmd: 'rec', on: !S.rx.rec });
$('btnFull').onclick = $('tube').ondblclick = () => document.fullscreenElement ? document.exitFullscreen() : $('tube').requestFullscreen();
$('swStby').onclick = () => cmd({ cmd: 'standby', on: !S.tx.state });
$('swArm').onclick = () => cmd({ cmd: 'arm', on: !S.tx.armed });
$('ptt').onclick = async () => {
  if (S.tx.state === 2) return cmd({ cmd: 'ptt', on: false }); $('ptt').disabled = true; const r = await cmd({ cmd: 'ptt', on: true }); $('ptt').disabled = false;
  if (r.code) { $('askT').textContent = r.code === 'busy' ? 'KANAL DOLU' : r.code === 'noref' ? 'BEACON ÖLÇÜLMEDİ' : 'KANAL GÖRÜNMÜYOR'; $('askP').textContent = r.err; $('ask').showModal(); $('askNo').focus(); }
};
$('askNo').onclick = () => $('ask').close(); $('askYes').onclick = () => { $('ask').close(); cmd({ cmd: 'ptt', on: true, force: true }); }; $('askMon').onclick = () => open('https://eshail.batc.org.uk/wb/', '_blank', 'noopener');

// ---------- servis kapagi ----------
const fields = [...document.querySelectorAll('[data-k]')];
function fill() { for (const e of fields) { const v = S.cfg[e.dataset.k]; if (e.type === 'checkbox') e.checked = v; else { if (e.tagName === 'SELECT' && ![...e.options].some(o => o.value === String(v))) e.add(new Option(v === '' ? 'Seçilmedi' : String(v), v)); e.value = v; } } }
function opts(sel, list, none) { sel.replaceChildren(new Option(none, ''), ...(list || []).map(x => new Option(x[0], x[1]))); }
async function scan() {
  $('scanMsg').textContent = 'Aygıtlar taranıyor…'; let d; try { d = await (await fetch('/devices')).json(); } catch { $('scanMsg').textContent = 'Tarama başarısız.'; return; }
  opts($('selCam'), d.av && d.av.video, 'Seçilmedi'); opts($('selMic'), d.av && d.av.audio, 'Sessiz'); opts($('selRx'), d.rx, 'Kendiliğinden (Pluto / RTL-SDR)'); opts($('selTx'), d.tx, 'Kendiliğinden (Pluto)'); fill();
  $('inFf').placeholder = d.ffExe || 'bulunamadı';
  $('scanMsg').textContent = d.rtl ? 'Radyo listesi güncellendi.' : 'rtlsdr.dll yok: RTL-SDR kullanılamaz, PlutoSDR çalışır.';
}
function openService(focus) { if (!S) return; fill(); $('service').showModal(); scan(); if (focus) document.querySelector(`[data-k=${focus}]`).focus(); }
$('btnService').onclick = () => openService(); $('callPlate').onclick = () => openService('call'); $('btnScan').onclick = scan;
$('btnCal').onclick = async () => { const r = await cmd({ cmd: 'cal' }); $('scanMsg').textContent = r.ok ? 'LNB düzeltmesi kaydedildi.' : r.err; if (r.ok) setTimeout(fill, 400); };
for (const e of fields) e.addEventListener('change', async () => { const n = e.type === 'number' || e.dataset.k === 'txAlpha', r = await cmd({ cmd: 'set', v: { [e.dataset.k]: e.type === 'checkbox' ? e.checked : n ? Number(e.value) : e.value } }); if (!r.ok) { $('scanMsg').textContent = r.err; setTimeout(fill, 300); } });

// ---------- ekranlar ve ses ----------
for (const [id, u] of [['rxImg', '/rx.mjpg'], ['txImg', '/tx.mjpg']]) { const e = $(id); e.onerror = () => setTimeout(() => e.src = u + '?' + Date.now(), 1500); e.src = u; }
const snow = $('snow').getContext('2d'), sd = snow.createImageData(220, 124); let snowT = 0;
function drawSnow(t) { if (t - snowT < (calm ? 1000 : 60)) return; snowT = t; const p = new Uint32Array(sd.data.buffer), lit = S && S.rx.on; for (let i = 0; i < p.length; i++) { const v = lit ? Math.random() * 150 | 0 : 6; p[i] = 0xff000000 | v << 16 | v << 8 | v; } snow.putImageData(sd, 0, 0); }
let ac, gain, tNext = 0, audioOn = false;
async function audio() {
  if (audioOn) return; audioOn = true; try {
    ac = ac || new AudioContext({ sampleRate: 48000 }); gain = gain || ac.createGain(); gain.connect(ac.destination); await ac.resume(); const rd = (await fetch('/rx.pcm')).body.getReader(); let rest = new Uint8Array(0);
    for (;;) { const { done, value } = await rd.read(); if (done) break; const b = new Uint8Array(rest.length + value.length); b.set(rest); b.set(value, rest.length); const n = b.length >> 2; rest = b.slice(n * 4); if (!n) continue; const a = new Int16Array(b.buffer, 0, n * 2), k = ac.createBuffer(2, n, 48000), l = k.getChannelData(0), r = k.getChannelData(1); for (let i = 0; i < n; i++) { l[i] = a[2 * i] / 32768; r[i] = a[2 * i + 1] / 32768; } const s = ac.createBufferSource(); s.buffer = k; s.connect(gain); if (tNext < ac.currentTime + .02) tNext = ac.currentTime + .2; if (tNext > ac.currentTime + 1.2) continue; s.start(tNext); tNext += n / 48000; }
  } catch { } audioOn = false; setTimeout(audio, 1500);
}
addEventListener('pointerdown', () => { if (!audioOn) audio(); else if (ac && ac.state !== 'running') ac.resume(); });

// ---------- durum -> panel ----------
function update() {
  if (!S) return; const r = S.rx, t = S.tx; sw('swRx', r.want); sw('swDemo', !S.cfg.demo); sw('swSel', !tuneTx); sw('swLink', cfg('link')); sw('swStby', t.state > 0); sw('swArm', t.armed);
  cls('lSig', 'on', r.sig); cls('lLock', 'on', r.lock); cls('lTs', 'on', r.video && r.ts); cls('lDemo', 'on', S.cfg.demo); cls('btnRec', 'on', r.rec); cls('onair', 'on', t.state === 2); $('onair').firstChild.textContent = t.state === 2 && S.cfg.demo ? 'DENEME' : 'YAYINDA';
  cls('ptt', 'on', t.state === 2); cls('ptt', 'ready', t.state === 1 && t.armed && !t.block); $('ptt').setAttribute('aria-pressed', t.state === 2); $('ptt').firstChild.textContent = t.state === 2 ? 'KES' : 'YAYIN';
  $('call').textContent = S.cfg.call || 'GİRİN'; const vis = r.on && r.video && r.ts; $('rxImg').style.visibility = vis ? 'visible' : 'hidden'; $('osd').textContent = vis ? '' : !r.want || S.scan.on || r.nb ? '' : r.err ? r.err : !r.on ? 'ALICI AÇILIYOR…' : !r.sig ? 'SİNYAL YOK' : !r.lock ? 'KİLİT BEKLENİYOR' : !r.ts ? 'VERİ BEKLENİYOR' : 'GÖRÜNTÜ ÇÖZÜLÜYOR'; $('osd').style.fontSize = r.err && !r.on ? '17px' : '';
  $('svc').textContent = r.ts && r.svc ? r.svc : S.scan.on ? 'TARAMA' : r.on ? fq(cfg('rxFreq')) : 'ALICI KAPALI'; $('svcInfo').textContent = r.rec ? `Kayıt ${tr(r.recMb, 1)} MB` : S.scan.on || r.nb && r.on ? (segOf(cfg('rxFreq')) && !S.scan.on ? modeOf(cfg('rxFreq')) + '  •  ' + segOf(cfg('rxFreq'))[3] : 'Listeden yayın seçin') : [r.prov, r.vc, r.ac].filter(Boolean).join('  •  '); $('modcod').textContent = r.mc ? 'DVB-S2  ' + r.mc + (r.it ? '  LDPC ' + tr(r.it, 1) : '') : 'FAZ OSİLOSKOBU';
  $('txImg').style.visibility = t.state && t.video ? 'visible' : 'hidden'; $('txOsd').textContent = t.state && t.video ? '' : t.state ? (S.cfg.txSrc === 'obs' ? 'OBS BEKLENİYOR' : 'KODLAYICI BAŞLIYOR') : 'HAZIRLIK KAPALI'; $('txInfo').textContent = t.info || 'YAYIN MONİTÖRÜ'; $('plan').textContent = t.block || t.warn; $('plan').style.color = t.block ? '#ff9d8c' : '';
  const f = cfg(fkey()), s = f.toFixed(isNb(f) ? 4 : 3); if ($('nixie').dataset.v !== s) { $('nixie').dataset.v = s; $('nixie').replaceChildren(...[...s].map(c => { const e = document.createElement('span'); e.textContent = c === '.' ? ',' : c; if (c === '.') e.className = 'dot'; return e; })); } $('nixCap').textContent = tuneTx ? 'VERİŞ KANALI MHz' : 'ALIŞ MHz'; $('nixUp').textContent = 'uplink ' + tr(cfg('txFreq') - SHIFT, 3);
  if (gain) gain.gain.value = (cfg('vol') / 100) ** 2; const L = S.log[S.log.length - 1]; if (L && (L[0] !== lastLog && performance.now() > sayUntil || L[0] !== lastLog && L[1] > 0)) { lastLog = L[0]; $('tapeText').textContent = L[2] + '  ' + L[3]; $('tape').title = L[3]; $('tape').className = 'tape ' + ['', 'w', 'e'][L[1]]; }
  const ck = JSON.stringify(S.cfg) + S.tx.fecs + S.rx.on + S.tx.state; if (ck !== update.k) { update.k = ck; redrawAll(); }
  found(); spectrum(); scopeData(); aim(); paint(sDial); paint(sScope);
}
let t0 = 0, sec = -1;
function frame(t) {
  const dt = Math.min(1, (t - t0) / 1000), nst = Math.max(1, Math.ceil(dt / .01)), h = dt / nst; t0 = t;
  for (const G of gauges) { for (let i = 0; i < nst; i++) { const a = 110 * (G.to - G.x) - 15 * G.v; G.v += a * h; G.x += G.v * h; } if (Math.abs(G.x - G.last) > .0008) { G.last = G.x; paint(G.s); } }
  const s = new Date().getUTCSeconds(); if (s !== sec) { sec = s; paint(sClock); } if (!S || !(S.rx.on && S.rx.video && S.rx.ts)) drawSnow(t); requestAnimationFrame(frame);
}
addEventListener('resize', fit); look('all'); fit(); connect(); requestAnimationFrame(frame);
