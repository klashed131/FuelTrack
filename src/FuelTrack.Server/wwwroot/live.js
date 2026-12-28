// v0.17.22: Tarahum AI live voice call - talk, it answers at once; interrupt it any time; any language.
// Used full screen by the portal (in a frame) and the iPhone app (in a web view). (c) 2026 Faraz Moula. All rights reserved.
'use strict';
(() => {
  const $ = (s) => document.querySelector(s);
  const P = Object.fromEntries(new URLSearchParams(location.hash.slice(1)));
  history.replaceState(null, '', location.pathname);
  let LANG_PICK = ''; try { LANG_PICK = localStorage.getItem('taiLiveLang') || ''; } catch { }           // the one-minute ticket is not kept in the address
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
  let micFrames = 0, micLoud = 0, micPeak = 0;
  function sendPcm(buf) {
    micFrames++; const lv = micLevel(buf); if (lv > 0.02) micLoud++; micPeak = Math.max(micPeak, lv);
    if (muted || !ready || !ws || ws.readyState !== 1) return;
    if (!sources.length) setLvl(lv);
    // v0.17.37: 120 ms per message (was 40 ms) - fewer, larger messages keep the phone and the line smooth
    pend.push(new Int16Array(buf));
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
      catch (e) { setState('', T('Allow the microphone for Tarahum AI, then tap to try again.', 'اسمح لتراحم AI باستخدام الميكروفون ثم اضغط للمحاولة مجدداً.')); $('#lvStart').hidden = false; return false; }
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
      if (aiTurnOpen) endAiTurn();
      if (!youText) stopPlayback();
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
  let lostHidden = false;
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState !== 'visible' || closed) return;
    if (!wake) keepAwake();
    if (lostHidden || (ws && ws.readyState > 1)) { lostHidden = false; setState('connecting', T('Reconnecting…', 'إعادة الاتصال…')); host({ type: 'retry', voice: P.voice, turns }); }
    else if (ctx && ctx.state !== 'running') ctx.resume().catch(() => { });
  });
  keepAwake();
  // v0.17.37: the language Tarahum AI answers in (Auto = the language you speak)
  const LANGS = [['', 'Auto', 'تلقائي'], ['en', 'English', 'English'], ['ar', 'العربية', 'العربية'], ['ur', 'اردو', 'اردو'], ['fa', 'فارسی', 'فارسی'], ['bal', 'بلوچی', 'بلوچی'], ['hi', 'हिन्दी', 'हिन्दी'], ['ps', 'پښتو', 'پښتو']];
  function langs() {
    const s = sheet(`<h3>${T('Answer in', 'لغة الرد')}</h3><div class="sub">${T('Auto answers in the language you speak. Changing it restarts the call.', 'تلقائي يرد بلغتك. التغيير يعيد بدء المكالمة.')}</div>
      <div class="voices">${LANGS.map(([k, en, ar]) => `<button data-al="${k}" class="${k === LANG_PICK ? 'sel' : ''}">${P.lang === 'ar' ? ar : en}</button>`).join('')}</div>`);
    s.querySelectorAll('[data-al]').forEach((b) => (b.onclick = () => { const k = b.dataset.al; if (k === LANG_PICK) { s.hidden = true; return; } try { localStorage.setItem('taiLiveLang', k); } catch { } host({ type: 'retry', voice: P.voice, turns }); }));
  }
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
  $('#lvLang').onclick = langs;
  { const l = LANGS.find((x) => x[0] === LANG_PICK); $('#lvLangT').textContent = l ? (l[0] ? l[1] : T('Auto', 'تلقائي')) : 'Auto'; }
  $('#lvGo').onclick = async () => { $('#lvStart').hidden = true; try { await ctx.resume(); } catch { } if (ws && ws.readyState === 1) onMsg(JSON.stringify({ ready: true })); };
  if (AR) { document.documentElement.lang = 'ar'; document.documentElement.dir = 'rtl'; }
  $('#lvStart').querySelector('button').textContent = T('Tap to start talking', 'اضغط لبدء الحديث');
  [['#lvVoice', 'Voice', 'الصوت'], ['#lvMute', 'Mute', 'كتم'], ['#lvText', 'Captions', 'النص'], ['#lvEnd', 'End', 'إنهاء']].forEach(([id, en, ar]) => ($(id).querySelector('span').textContent = T(en, ar)));
  window.addEventListener('pagehide', end);
  window.taiEnd = end;
  connect();
})();
