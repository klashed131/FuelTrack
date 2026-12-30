// v0.17.22: Tarahum AI live voice call - talk, it answers at once; interrupt it any time; any language.
// Used full screen by the portal (in a frame) and the iPhone app (in a web view). (c) 2026 Faraz Moula. All rights reserved.
'use strict';
(() => {
  const $ = (s) => document.querySelector(s);
  const P = Object.fromEntries(new URLSearchParams(location.hash.slice(1)));
  history.replaceState(null, '', location.pathname);
  let LANG_PICK = ''; try { localStorage.removeItem('taiLiveLang'); } catch { }   // v0.17.38: always auto           // the one-minute ticket is not kept in the address
  const AR = P.lang === 'ar';
  const T = (en, ar) => (AR ? ar : en);
  const VOICES = [
    ['Umbriel', 'Easy-going, calm', 'm'], ['Sulafat', 'Warm', 'f'], ['Achird', 'Friendly', 'm'], ['Vindemiatrix', 'Gentle', 'f'],
    ['Achernar', 'Soft', 'f'], ['Callirrhoe', 'Easy-going', 'f'], ['Algieba', 'Smooth', 'm'], ['Despina', 'Smooth', 'f'],
    ['Schedar', 'Even', 'm'], ['Zubenelgenubi', 'Casual', 'm'], ['Sadaltager', 'Knowledgeable', 'm'], ['Charon', 'Deep, informative', 'm'],
    ['Rasalgethi', 'Informative', 'm'], ['Gacrux', 'Mature', 'f'], ['Iapetus', 'Clear', 'm'], ['Erinome', 'Clear', 'f'],
    ['Kore', 'Firm', 'f'], ['Orus', 'Firm', 'm'], ['Aoede', 'Breezy', 'f'], ['Leda', 'Youthful', 'f'],
    ['Zephyr', 'Bright', 'f'], ['Puck', 'Upbeat', 'm'], ['Laomedeia', 'Upbeat', 'f'], ['Sadachbia', 'Lively', 'm'],
  ];
  const root = $('.lv');
  let ws = null, ctx = null, micStream = null, worklet = null, micSrc = null, outGain = null, analyser = null;
  let playHead = 0, sources = [], muted = false, closed = false, ready = false;
  let youText = '', aiText = '', aiTurnOpen = false;
  const turns = [];
  let openAfter = null;

  function host(msg) {
    try {
      if (window.TAI && window.TAI.postMessage) window.TAI.postMessage(JSON.stringify(msg));
      else if (window.parent !== window) window.parent.postMessage({ tai: msg }, location.origin);
    } catch { }
  }
  function setState(kind, text) {
    $('#lvState').textContent = text;
    $('#lvDot').className = 'lv-dot ' + (kind === 'err' ? 'err' : kind === 'speaking' ? 'talk' : kind === 'listening' ? 'on' : '');
    root.classList.toggle('connecting', kind === 'connecting');
    root.classList.toggle('listening', kind === 'listening');
    root.classList.toggle('speaking', kind === 'speaking');
  }
  const capYou = () => { $('#lvYou').textContent = youText; };
  const capAi = () => { $('#lvAi').textContent = aiText; };

  // ---------------------------------------------------------------- sound
  const WORKLET = `
  class Mic extends AudioWorkletProcessor {
    constructor() { super(); this.ratio = sampleRate / 16000; this.acc = 0; this.buf = new Int16Array(640); this.n = 0; this.sum = 0; this.cnt = 0; }
    process(inputs) {
      const ch = inputs[0] && inputs[0][0]; if (!ch) return true;
      for (let i = 0; i < ch.length; i++) {
        this.sum += ch[i]; this.cnt++; this.acc += 1;
        if (this.acc >= this.ratio) {
          this.acc -= this.ratio;
          const v = Math.max(-1, Math.min(1, this.sum / this.cnt)); this.sum = 0; this.cnt = 0;
          this.buf[this.n++] = v < 0 ? v * 0x8000 : v * 0x7fff;
          if (this.n === this.buf.length) { this.port.postMessage(this.buf.buffer.slice(0)); this.n = 0; }
        }
      }
      return true;
    }
  }
  registerProcessor('tai-mic', Mic);`;

  function b64(buf) {
    const u = new Uint8Array(buf); let s = '';
    for (let i = 0; i < u.length; i += 0x8000) s += String.fromCharCode.apply(null, u.subarray(i, i + 0x8000));
    return btoa(s);
  }
  function micLevel(buf) {
    const a = new Int16Array(buf); let m = 0;
    for (let i = 0; i < a.length; i += 4) { const v = Math.abs(a[i]); if (v > m) m = v; }
    return Math.min(1, m / 9000);
  }

  // v0.17.34 (28 Dec 2026, "doesn't respond when asked"): on iPhones the microphone gave silence when the sound was started
  // before the microphone. Now the microphone opens first; if it still sends only silence for a few seconds, the older
  // recorder is used instead; and the screen says when no sound comes from the microphone at all.
  let micFrames = 0, micLoud = 0, micPeak = 0, lastFrameAt = 0;
  // ---------------------------------------------------------------- v0.17.59 (asked 30 Dec 2026): focus on the person
  // From the first words the call learns the voice of the person talking to it (how loud it is at the phone, and its pitch)
  // and from then on only that voice is passed on: quieter voices further away, background talk and noise are sent as
  // silence. While Tarahum AI is talking, only a clear, close voice can stop it (its own voice from the speaker cannot).
  const F = { group: false, floor: 300, me: 0, meN: 0, pitch: 0, pitchN: 0, open: 0, run: 0, prev: null };
  function rms(a) { let s = 0; for (let i = 0; i < a.length; i++) s += a[i] * a[i]; return Math.sqrt(s / a.length); }
  function pitchOf(a) {   // fundamental frequency of a voiced 40 ms frame at 16 kHz (0 when not clear)
    let best = 0, bestLag = 0, e0 = 0;
    for (let i = 0; i < a.length; i++) e0 += a[i] * a[i];
    if (!e0) return 0;
    for (let lag = 40; lag <= 228; lag++) {   // 400 Hz .. 70 Hz
      let c = 0; for (let i = 0; i + lag < a.length; i++) c += a[i] * a[i + lag];
      if (c > best) { best = c; bestLag = lag; }
    }
    return best / e0 > 0.45 && bestLag ? 16000 / bestLag : 0;
  }
  function focus(frame) {
    const r = rms(frame);
    // the background level follows the quiet moments
    F.floor = r < F.floor ? F.floor * 0.9 + r * 0.1 : F.floor * 0.998 + r * 0.002;
    const speaking = sources.length > 0;
    let pass;
    if (F.group) {   // everyone in the room: only noise is held back
      pass = r > Math.max(F.floor * 2.5, 400);
    } else if (!F.meN) {
      // not learned yet: the first clear speech is the person
      pass = r > Math.max(F.floor * 3, 500);
      if (pass && !speaking) { F.me = r; F.meN = 1; }   // never learned from Tarahum AI's own voice
    } else {
      const gate = Math.max(F.floor * 2.5, F.me * (speaking ? 0.55 : 0.33));
      pass = r > gate;
      if (pass && F.pitchN > 15 && r < F.me * 0.9) {   // a voice clearly higher or lower than the person's, and not close: not them
        const p = pitchOf(frame);
        if (p && Math.abs(p - F.pitch) / F.pitch > 0.4) pass = false;
      }
    }
    if (pass && !F.group && !speaking && F.meN) {   // the person's voice is learned only in "only me" mode, never while Tarahum AI talks
      if (F.meN < 2000) { F.meN++; F.me = F.me + (r - F.me) / Math.min(F.meN, 60); }
      if (r > F.me * 0.6) { const p = pitchOf(frame); if (p) { F.pitchN++; F.pitch = F.pitch ? F.pitch + (p - F.pitch) / Math.min(F.pitchN, 80) : p; } }
    }
    // while Tarahum AI talks, a voice must hold for a quarter of a second before it counts (a cough or a bang does not)
    F.run = pass ? F.run + 1 : 0;
    if (speaking && F.run < 6) pass = false;
    if (pass) F.open = 8; else if (F.open > 0) F.open--;   // keep 320 ms after the last word, so word endings are not cut
    const out = F.open > 0 ? frame : new Int16Array(frame.length);
    if (F.open === 8 && F.prev && F.run === 1) { const both = new Int16Array(frame.length * 2); both.set(F.prev); both.set(frame, frame.length); F.prev = frame; return both; }   // the start of a word
    F.prev = frame;
    return out;
  }
  function sendPcm(buf) {
    micFrames++; lastFrameAt = Date.now(); const lv = micLevel(buf); if (lv > 0.02) micLoud++; micPeak = Math.max(micPeak, lv);
    if (muted || !ready || !ws || ws.readyState !== 1) return;
    if (!sources.length) setLvl(lv);
    // v0.17.37: 120 ms per message (was 40 ms) - fewer, larger messages keep the phone and the line smooth
    pend.push(focus(new Int16Array(buf)));
    if (pend.length < 3) return;
    const all = new Int16Array(pend.reduce((a, x) => a + x.length, 0)); let o = 0; for (const x of pend) { all.set(x, o); o += x.length; } pend = [];
    ws.send(JSON.stringify({ realtimeInput: { audio: { data: b64(all.buffer), mimeType: 'audio/pcm;rate=16000' } } }));
  }
  let pend = [];
  function useScriptProcessor() {
    try { worklet?.disconnect(); } catch { }
    const sp = ctx.createScriptProcessor(4096, 1, 1), ratio = ctx.sampleRate / 16000;
    let acc = 0, sum = 0, cnt = 0, out = new Int16Array(640), n = 0;
    sp.onaudioprocess = (ev) => {
      const ch = ev.inputBuffer.getChannelData(0);
      for (let i = 0; i < ch.length; i++) {
        sum += ch[i]; cnt++; acc += 1;
        if (acc >= ratio) { acc -= ratio; const v = Math.max(-1, Math.min(1, sum / cnt)); sum = 0; cnt = 0; out[n++] = v < 0 ? v * 0x8000 : v * 0x7fff; if (n === out.length) { sendPcm(out.buffer.slice(0)); n = 0; } }
      }
    };
    micSrc.connect(sp); const z = ctx.createGain(); z.gain.value = 0; sp.connect(z); z.connect(ctx.destination);
  }
  async function startAudio() {
    if (!micStream) {
      try { micStream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 } }); }
      catch (e) {
        // v0.17.58: say exactly why the microphone could not be used
        const n = (e && e.name) || '';
        const msg = !window.isSecureContext ? T('The microphone works only on https://tarahumdrive.com – open the portal from that address.', 'الميكروفون يعمل فقط على https://tarahumdrive.com – افتح البوابة من هذا العنوان.')
          : n === 'NotFoundError' || n === 'OverconstrainedError' ? T('No microphone found on this computer. Connect a headset or microphone, then tap to try again.', 'لا يوجد ميكروفون في هذا الجهاز. وصّل سماعة أو ميكروفون ثم اضغط للمحاولة مجدداً.')
          : n === 'NotReadableError' || n === 'AbortError' ? T('Another program (Teams, Zoom…) is using the microphone. Close it, then tap to try again.', 'برنامج آخر (Teams أو Zoom…) يستخدم الميكروفون. أغلقه ثم اضغط للمحاولة مجدداً.')
          : T('The browser blocked the microphone. Click the lock icon next to the address, set Microphone to Allow, reload, then tap to try again.', 'المتصفح منع الميكروفون. اضغط رمز القفل بجانب العنوان واختر السماح للميكروفون ثم أعد التحميل واضغط للمحاولة.');
        setState('', msg); $('#lvStart').hidden = false; return false;
      }
    }
    ctx = ctx || new (window.AudioContext || window.webkitAudioContext)({ latencyHint: 'interactive' });
    if (ctx.state === 'suspended') { try { await ctx.resume(); } catch { } }
    if (ctx.state !== 'running') { $('#lvStart').hidden = false; return false; }
    outGain = ctx.createGain(); analyser = ctx.createAnalyser(); analyser.fftSize = 256;
    outGain.connect(analyser); analyser.connect(ctx.destination);
    micSrc = ctx.createMediaStreamSource(micStream);
    let okWorklet = false;
    try {
      const url = URL.createObjectURL(new Blob([WORKLET], { type: 'application/javascript' }));
      await ctx.audioWorklet.addModule(url);
      worklet = new AudioWorkletNode(ctx, 'tai-mic');
      worklet.port.onmessage = (e) => sendPcm(e.data);
      micSrc.connect(worklet);
      const mute = ctx.createGain(); mute.gain.value = 0; worklet.connect(mute); mute.connect(ctx.destination);   // keeps the worklet running
      okWorklet = true;
    } catch { useScriptProcessor(); }
    if (okWorklet) setTimeout(() => { if (!closed && (micFrames === 0 || micPeak === 0)) { micFrames = 0; micPeak = 0; useScriptProcessor(); } }, 3500);
    setTimeout(() => { if (!closed && micPeak === 0) setState('', T('No sound from the microphone. Check that Tarahum Logistics may use the microphone (iPhone Settings), then end and start the call again.', 'لا يصل صوت من الميكروفون. تأكد من السماح لتطبيق تراحم باستخدام الميكروفون من إعدادات الآيفون، ثم أنهِ المكالمة وابدأها مجدداً.')); }, 9000);
    levelLoop();
    return true;
  }
  let lvlNow = 0;
  function setLvl(v) { lvlNow = Math.max(v, lvlNow * 0.85); }
  function levelLoop() {
    const data = new Uint8Array(analyser.frequencyBinCount);
    const tick = () => {
      if (closed) return;
      if (sources.length) { analyser.getByteTimeDomainData(data); let m = 0; for (const x of data) m = Math.max(m, Math.abs(x - 128)); setLvl(Math.min(1, m / 60)); }
      lvlNow *= 0.92;
      $('#lvOrb').style.setProperty('--lvl', lvlNow.toFixed(3));
      requestAnimationFrame(tick);
    };
    tick();
  }
  function play(b64data) {
    const bin = atob(b64data), n = bin.length >> 1;
    if (!n) return;
    const buf = ctx.createBuffer(1, n, 24000), ch = buf.getChannelData(0);
    for (let i = 0; i < n; i++) { let v = bin.charCodeAt(2 * i) | (bin.charCodeAt(2 * i + 1) << 8); if (v >= 0x8000) v -= 0x10000; ch[i] = v / 32768; }
    const s = ctx.createBufferSource(); s.buffer = buf; s.connect(outGain);
    const now = ctx.currentTime;
    // v0.17.37: a short cushion when speech starts (or the line stuttered), so the voice plays smoothly without gaps
    if (playHead < now + 0.02) playHead = now + (sources.length ? 0.06 : 0.16);
    s.start(playHead); playHead += buf.duration;
    sources.push(s);
    s.onended = () => { sources = sources.filter((x) => x !== s); if (!sources.length && ready) setState('listening', T('Listening…', 'أستمع…')); };
    setState('speaking', T('Speaking…', 'يتحدث…'));
  }
  function stopPlayback() {
    for (const s of sources) { try { s.stop(); } catch { } }
    sources = []; playHead = 0;
  }

  // ---------------------------------------------------------------- the call
  function connect() {
    if (!P.t) { setState('err', T('Open the call from Tarahum AI.', 'افتح المكالمة من تراحم AI.')); return; }
    setState('connecting', T('Connecting…', 'جارٍ الاتصال…'));
    ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/api/assistant/live?t=' + encodeURIComponent(P.t) + '&al=' + encodeURIComponent(LANG_PICK));
    ws.onmessage = (e) => onMsg(e.data);
    ws.onclose = () => { ready = false; if (!closed) { stopPlayback();
      // v0.17.37: the phone was locked or the app went to the background - reconnect by itself when it is opened again
      if (document.visibilityState !== 'visible') { lostHidden = true; setState('connecting', T('Paused – open the phone to carry on', 'متوقف – افتح الهاتف للمتابعة')); return; }
      setState('err', T('Call ended', 'انتهت المكالمة')); showRetry(); } };
    ws.onerror = () => { };
  }
  async function onMsg(raw) {
    let m; try { m = JSON.parse(typeof raw === 'string' ? raw : await raw.text()); } catch { return; }
    if (m.error) { setState('err', m.error); showRetry(m.error); return; }
    if (m.ready) {
      try { if (!(await startAudio())) return; } catch (e) { setState('err', T('Allow the microphone to talk to Tarahum AI.', 'اسمح باستخدام الميكروفون.')); return; }
      ready = true;
      setState('listening', T('Listening…', 'أستمع…'));
      // v0.17.28: if Google does not answer, say so instead of staying silent
      let heard = false; const firstAudio = () => { heard = true; };
      window.__taiHeard = firstAudio;
      setTimeout(() => { if (!heard && !closed) setState('connecting', T('Waiting for Tarahum AI…', 'بانتظار تراحم AI…')); }, 5000);
      setTimeout(() => { if (!heard && !closed) { setState('err', T('No answer from the voice service', 'لا رد من خدمة الصوت')); showRetry(T('Google Gemini Live did not answer. Tap Talk again; if it keeps happening, send the Problems page to Faraz.', 'لم ترد الخدمة. حاول مرة أخرى.')); } }, 15000);
      // it starts the talk with a short friendly hello in the person's language (no introduction)
      ws.send(JSON.stringify({ clientContent: { turns: [{ role: 'user', parts: [{ text: AR ? '(The call just opened. Greet me very briefly in UAE Arabic, like a friend, and wait.)' : '(The call just opened. Greet me very briefly and casually, by first name, and wait.)' }] }], turnComplete: true } }));
      return;
    }
    if (m.ui) { showUi(m.ui); return; }
    if ('sent' in m) { sheetNote(m.sent ? T(`Sent to ${m.sent}.`, `تم الإرسال إلى ${m.sent}.`) : (m.message || T('Not sent.', 'لم يُرسل.'))); return; }
    if (m.goAway) { setState('connecting', T('Reconnecting…', 'إعادة الاتصال…')); host({ type: 'retry', voice: P.voice, turns }); return; }
    const sc = m.serverContent;
    if (!sc) return;
    if (sc.interrupted) { stopPlayback(); endAiTurn(); setState('listening', T('Listening…', 'أستمع…')); }
    if (sc.inputTranscription && sc.inputTranscription.text) {
      if (aiTurnOpen && !sources.length) endAiTurn();   // v0.17.59: only Google's "interrupted" stops the voice, not every sound heard
      youText += sc.inputTranscription.text; capYou();
    }
    if (sc.outputTranscription && sc.outputTranscription.text) {
      if (!aiTurnOpen) { aiTurnOpen = true; aiText = ''; if (youText.trim()) turns.push({ role: 'me', text: youText.trim() }); }
      aiText += sc.outputTranscription.text; capAi();
    }
    for (const p of (sc.modelTurn && sc.modelTurn.parts) || []) {
      if (p.inlineData && /audio/.test(p.inlineData.mimeType || '')) { window.__taiHeard?.(); play(p.inlineData.data); }
    }
    if (sc.turnComplete) endAiTurn();
  }
  function endAiTurn() {
    if (aiTurnOpen && aiText.trim()) turns.push({ role: 'ai', text: aiText.trim() });
    aiTurnOpen = false; youText = ''; setTimeout(() => { if (!youText) capYou(); }, 0);
  }

  // ---------------------------------------------------------------- what it shows on the screen
  const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  function sheet(html) { const s = $('#lvSheet'); s.innerHTML = '<button class="x" aria-label="Close">✕</button>' + html; s.hidden = false; s.querySelector('.x').onclick = () => (s.hidden = true); return s; }
  function sheetNote(t) { const s = $('#lvSheet'); const n = document.createElement('div'); n.className = 'to'; n.textContent = t; s.appendChild(n); setTimeout(() => (s.hidden = true), 2500); }
  function showUi(u) {
    // v0.17.59: who the call listens to (said by the person: "focus on me" / "we are a group")
    if (u.listen) { F.group = u.listen === 'group'; setState(sources.length ? 'speaking' : 'listening', F.group ? T('Listening to everyone', 'أستمع للجميع') : T('Listening to you only', 'أستمع إليك فقط')); }
    // v0.17.60: a pop-up card with anything (weather, facts, steps, a small table, pictures from the web)
    if (u.card) {
      const c = u.card, cols = c.columns || [], rows = c.rows || [], imgs = c.images || [];
      turns.push({ role: 'ai', text: c.title });
      const s = sheet(`<h3 dir="auto">${c.icon ? `<span style="font-size:26px;margin-inline-end:6px">${esc(c.icon)}</span>` : ''}${esc(c.title)}</h3>
        ${c.big ? `<div dir="auto" style="font-size:34px;font-weight:800;margin:4px 0 8px">${esc(c.big)}</div>` : ''}
        ${imgs.length ? `<div style="display:grid;grid-template-columns:repeat(${imgs.length > 1 ? 2 : 1},1fr);gap:8px;margin-bottom:8px">${imgs.map((src, i) => `<img src="${esc(src)}" data-ci="${i}" referrerpolicy="no-referrer" style="width:100%;height:${imgs.length > 1 ? 130 : 220}px;object-fit:cover;border-radius:10px;background:#e2e8f0;cursor:zoom-in" onerror="this.remove()">`).join('')}</div>` : ''}
        ${(c.lines || []).length ? `<ul dir="auto" style="margin:4px 0 8px;padding-inline-start:18px;line-height:1.5">${c.lines.map((l) => `<li>${esc(l)}</li>`).join('')}</ul>` : ''}
        ${cols.length ? `<table><thead><tr>${cols.map((x) => `<th>${esc(x)}</th>`).join('')}</tr></thead><tbody>${rows.map((r) => `<tr>${cols.map((_, i) => `<td dir="auto">${esc((r || [])[i])}</td>`).join('')}</tr>`).join('')}</tbody></table>` : ''}`);
      s.querySelectorAll('img[data-ci]').forEach((im) => (im.onclick = () => {
        const big = document.createElement('div');
        big.style.cssText = 'position:fixed;inset:0;background:rgba(2,6,23,.92);z-index:99;display:flex;align-items:center;justify-content:center;padding:16px';
        big.innerHTML = `<img src="${esc(imgs[+im.dataset.ci])}" referrerpolicy="no-referrer" style="max-width:100%;max-height:88vh;border-radius:12px">`;
        big.onclick = () => big.remove(); document.body.appendChild(big);
      }));
    }
    // v0.17.59: photos from the system (items, odometer, fuel bills) - tap one to see it big
    if (u.photos) {
      const ph = u.photos.items || [];
      turns.push({ role: 'ai', text: `${u.photos.title} (${ph.length})` });
      const s = sheet(`<h3 dir="auto">${esc(T(u.photos.title, u.photos.title === 'Odometer photos' ? 'صور العداد' : u.photos.title === 'Fuel bills' ? 'فواتير الوقود' : 'الأغراض المستلمة'))}</h3>
        <div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(140px,1fr));gap:8px">${ph.map((x, i) => `<figure style="margin:0"><img src="${x.src}" data-i="${i}" style="width:100%;height:120px;object-fit:cover;border-radius:10px;cursor:zoom-in;background:#0f172a"><figcaption dir="auto" style="font-size:11.5px;color:#475569;margin-top:3px">${esc(x.caption)}</figcaption></figure>`).join('')}</div>`);
      s.querySelectorAll('img[data-i]').forEach((im) => (im.onclick = () => {
        const x = ph[+im.dataset.i]; const big = document.createElement('div');
        big.style.cssText = 'position:fixed;inset:0;background:rgba(2,6,23,.92);z-index:99;display:flex;flex-direction:column;align-items:center;justify-content:center;padding:16px';
        big.innerHTML = `<img src="${x.src}" style="max-width:100%;max-height:82vh;border-radius:12px"><div dir="auto" style="color:#e2e8f0;margin-top:10px;font-size:14px">${esc(x.caption)}</div>`;
        big.onclick = () => big.remove(); document.body.appendChild(big);
      }));
    }
    if (u.table) {
      const t = u.table, cols = t.columns || [], rows = t.rows || [];
      turns.push({ role: 'ai', text: t.title, table: t });
      sheet(`<h3 dir="auto">${esc(t.title)}</h3><div class="sub" dir="auto">${esc(t.subtitle || '')} · ${rows.length} ${T('rows', 'صف')}</div>
        <table><thead><tr>${cols.map((c) => `<th>${esc(c)}</th>`).join('')}</tr></thead>
        <tbody>${rows.slice(0, 200).map((r) => `<tr>${cols.map((_, i) => `<td dir="auto">${esc(r[i])}</td>`).join('')}</tr>`).join('')}</tbody></table>
        ${t.note ? `<div class="sub" style="margin-top:8px">${esc(t.note)}</div>` : ''}
        <div class="row"><span class="sub" style="margin:0">${T('PDF and Excel are in the chat after the call.', 'PDF و Excel في المحادثة بعد المكالمة.')}</span></div>`);
    }
    if (u.notify) {
      const d = u.notify;
      const s = sheet(`<h3>${T('Message draft', 'مسودة رسالة')}</h3><div class="to" dir="auto"><b>${T('To', 'إلى')}:</b> ${esc((d.to || []).map((x) => x.name).join(', '))}</div>
        <input id="nfT" dir="auto" value="${esc(d.title)}" style="width:100%;border:1px solid #e2e8f0;border-radius:10px;padding:9px;margin-bottom:6px;font:600 14px inherit">
        <textarea id="nfX" dir="auto">${esc(d.text)}</textarea>
        <div class="row"><button id="nfNo">${T('Cancel', 'إلغاء')}</button><button class="pri" id="nfGo">${T('Send', 'إرسال')}</button></div>`);
      s.querySelector('#nfNo').onclick = () => (s.hidden = true);
      s.querySelector('#nfGo').onclick = (e) => { e.currentTarget.disabled = true; ws && ws.send(JSON.stringify({ send: { to: (d.to || []).map((x) => x.id), title: s.querySelector('#nfT').value, text: s.querySelector('#nfX').value } })); };
    }
    if (u.screen) {
      const s = sheet(`<h3 dir="auto">${esc(u.screen.label)}</h3><div class="row"><button id="scNo">${T('Not now', 'ليس الآن')}</button><button class="pri" id="scGo">${T('Open', 'فتح')}</button></div>`);
      s.querySelector('#scNo').onclick = () => (s.hidden = true);
      s.querySelector('#scGo').onclick = () => { openAfter = u.screen.key; end(); };
    }
  }
  function showRetry(msg) {
    const s = sheet(`<h3>${T('The call stopped', 'توقفت المكالمة')}</h3><div class="sub">${esc(msg || '')}</div><div class="row"><button class="pri" id="lvRe">${T('Talk again', 'تحدث مرة أخرى')}</button></div>`);
    s.querySelector('#lvRe').onclick = () => host({ type: 'retry', voice: P.voice, turns });
  }
  // v0.17.37: the screen stays on during the call (the phone does not dim or lock while talking)
  let wake = null;
  async function keepAwake() {
    try { if ('wakeLock' in navigator && document.visibilityState === 'visible') { wake = await navigator.wakeLock.request('screen'); wake.addEventListener?.('release', () => { wake = null; }); } } catch { }
  }
  let lostHidden = false, hiddenAt = 0, retrying = false;
  // v0.17.59 (30 Dec 2026, "hangs after switching apps"): the phone stops the microphone and the sound of an app in the
  // background, so the call was half alive when you came back. Now a call away for more than 2 seconds is reopened fresh
  // (the conversation so far is kept), and a microphone that stops sending is noticed and the call reopened too.
  function reopen() {
    if (retrying || closed) return; retrying = true;
    setState('connecting', T('Reconnecting…', 'إعادة الاتصال…'));
    try { ws && ws.close(); } catch { }
    host({ type: 'retry', voice: P.voice, turns });
  }
  document.addEventListener('visibilitychange', () => {
    if (closed) return;
    if (document.visibilityState !== 'visible') { hiddenAt = Date.now(); return; }
    if (!wake) keepAwake();
    const away = hiddenAt ? Date.now() - hiddenAt : 0; hiddenAt = 0;
    const micDead = micStream && micStream.getAudioTracks().some((t) => t.readyState === 'ended');
    if (lostHidden || away > 2000 || micDead || (ws && ws.readyState > 1)) { lostHidden = false; reopen(); return; }
    if (ctx && ctx.state !== 'running') ctx.resume().catch(() => reopen());
  });
  setInterval(() => {   // watchdog: the microphone sends 25 times a second; silence from it for 4 s means the sound stopped
    if (closed || !ready || document.visibilityState !== 'visible' || !lastFrameAt) return;
    if (Date.now() - lastFrameAt > 4000 || (ctx && ctx.state === 'closed')) reopen();
    else if (ctx && ctx.state === 'suspended') ctx.resume().catch(() => { });
  }, 1500);
  keepAwake();
  function voices() {
    const s = sheet(`<h3>${T('Voice', 'الصوت')}</h3><div class="sub">${T('Natural voices. Changing the voice restarts the call.', 'أصوات طبيعية. تغيير الصوت يعيد بدء المكالمة.')}</div>
      <div class="voices">${VOICES.map(([n, l, g]) => `<button data-v="${n}" class="${n === P.voice ? 'sel' : ''}">${n}${n === 'Umbriel' ? ' ★' : ''}<small>${l} · ${g === 'm' ? T('male', 'رجل') : T('female', 'امرأة')}</small></button>`).join('')}</div>`);
    s.querySelectorAll('[data-v]').forEach((b) => (b.onclick = () => { if (b.dataset.v === P.voice) { s.hidden = true; return; } host({ type: 'retry', voice: b.dataset.v, turns }); }));
  }

  function end() {
    if (closed) return; closed = true; ready = false;
    endAiTurn();
    try { ws && ws.close(); } catch { }
    stopPlayback();
    try { micStream && micStream.getTracks().forEach((t) => t.stop()); } catch { }
    try { ctx && ctx.close(); } catch { }
    host({ type: 'close', turns, open: openAfter });
  }
  $('#lvEnd').onclick = end;
  $('#lvClose').onclick = end;
  $('#lvMute').onclick = (e) => {
    muted = !muted; e.currentTarget.classList.toggle('on', muted);
    e.currentTarget.querySelector('span').textContent = muted ? T('Unmute', 'تشغيل') : T('Mute', 'كتم');
    if (muted && ws && ws.readyState === 1) ws.send(JSON.stringify({ realtimeInput: { audioStreamEnd: true } }));
    setState(muted ? '' : 'listening', muted ? T('Microphone off', 'الميكروفون مغلق') : T('Listening…', 'أستمع…'));
  };
  $('#lvText').onclick = (e) => { const c = $('#lvCap'); c.classList.toggle('off'); e.currentTarget.classList.toggle('on', c.classList.contains('off')); };
  $('#lvVoice').onclick = voices;

  $('#lvGo').onclick = async () => { $('#lvStart').hidden = true; try { await ctx.resume(); } catch { } if (ws && ws.readyState === 1) onMsg(JSON.stringify({ ready: true })); };
  if (AR) { document.documentElement.lang = 'ar'; document.documentElement.dir = 'rtl'; }
  $('#lvStart').querySelector('button').textContent = T('Tap to start talking', 'اضغط لبدء الحديث');
  [['#lvVoice', 'Voice', 'الصوت'], ['#lvMute', 'Mute', 'كتم'], ['#lvText', 'Captions', 'النص'], ['#lvEnd', 'End', 'إنهاء']].forEach(([id, en, ar]) => ($(id).querySelector('span').textContent = T(en, ar)));
  window.addEventListener('pagehide', end);
  window.taiEnd = end;
  connect();
})();
