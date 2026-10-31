// Block 1e, Task 1: the check page. Plays the tool's own synthetic segments through MSE and records what this browser
// does. Same-origin requests only (the segments, the sockets, the POST of the results); nothing leaves the LAN.
'use strict';

// V1: the codecs, as MSE names them, and the tool's file for each.
const V1_CODECS = [
  { name: 'aac', codec: 'mp4a.40.2', label: 'AAC-LC 8 kHz' },
  { name: 'opus', codec: 'opus', label: 'Opus (8 kHz in)' },
  { name: 'flac', codec: 'flac', label: 'FLAC 8 kHz' },
  { name: 'alaw', codec: 'alaw', label: 'G.711 A-law' },
  { name: 'ulaw', codec: 'ulaw', label: 'G.711 µ-law' },
  { name: 'heaac', codec: 'mp4a.40.5', label: 'HE-AAC (signalled)' },
];
const EXTRA_AUDIO = [{ name: 'aac16', codec: 'mp4a.40.2', label: 'AAC-LC 16 kHz (cam2)' }];
const HOLE_FROM = 3.0;
const HOLE_TO = 5.0;

const params = new URLSearchParams(location.search);
const auto = params.has('auto');
const only = (params.get('only') || '').split(',').filter(Boolean);
const $ = (id) => document.getElementById(id);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = { ua: navigator.userAgent, label: '', started: new Date().toISOString(), tests: [] };
window.__results = results;

function log(text) {
  $('log').textContent += text + '\n';
  $('log').scrollTop = 1e9;
  console.log(text);
}

function MS() {
  return window.ManagedMediaSource || window.MediaSource;
}

// One audio graph per element: an analyser tells sound where the browser exposes no decoded byte count.
let ctx = null;
const meters = new Map();
function meter(video) {
  if (!ctx) {
    return null;
  }
  if (!meters.has(video)) {
    try {
      const source = ctx.createMediaElementSource(video);
      const analyser = ctx.createAnalyser();
      analyser.fftSize = 2048;
      source.connect(analyser);
      analyser.connect(ctx.destination);
      meters.set(video, analyser);
    } catch (e) {
      meters.set(video, null);
    }
  }
  return meters.get(video);
}

function level(video) {
  const analyser = meter(video);
  if (!analyser) {
    return null;
  }
  const data = new Float32Array(analyser.fftSize);
  analyser.getFloatTimeDomainData(data);
  let peak = 0;
  for (const x of data) peak = Math.max(peak, Math.abs(x));
  return peak;
}

function decodedBytes(video) {
  return typeof video.webkitAudioDecodedByteCount === 'number' ? video.webkitAudioDecodedByteCount : null;
}

function ranges(r) {
  const out = [];
  for (let i = 0; i < r.length; i++) out.push([+r.start(i).toFixed(3), +r.end(i).toFixed(3)]);
  return out;
}

function supported(type) {
  const out = {};
  try { out.ms = window.MediaSource ? MediaSource.isTypeSupported(type) : null; } catch (e) { out.ms = 'throws'; }
  try { out.mms = window.ManagedMediaSource ? ManagedMediaSource.isTypeSupported(type) : null; } catch (e) { out.mms = 'throws'; }
  return out;
}

function record(test) {
  results.tests.push(test);
  const row = document.createElement('tr');
  const yn = (v) => (v === true ? '<span class="yes">yes</span>' : v === false ? '<span class="no">no</span>' : '?');
  row.innerHTML = `<td>${test.id}</td><td>${yn(test.plays)}</td><td>${yn(test.sound)}</td><td>${test.note || ''}</td>`;
  $('summary').querySelector('tbody').appendChild(row);
  log(`${test.id}: plays=${test.plays} sound=${test.sound} ${test.note || ''}`);
}

let manifest = [];
const mimeOf = (file) => (manifest.find((m) => m.file === file) || {}).mime;

async function fetchBytes(file) {
  const response = await fetch('/media/' + file, { signal: AbortSignal.timeout(10000) });
  if (!response.ok) throw new Error(file + ' ' + response.status);
  return response.arrayBuffer();
}

function append(sb, bytes, timeoutMs = 8000) {
  return new Promise((resolve) => {
    let done = false;
    const finish = (outcome) => { if (!done) { done = true; resolve(outcome); } };
    sb.addEventListener('updateend', () => finish('ok'), { once: true });
    sb.addEventListener('error', () => finish('error event'), { once: true });
    setTimeout(() => finish('timeout'), timeoutMs);
    try { sb.appendBuffer(bytes); } catch (e) { finish('throws ' + e.name); }
  });
}

function openSource(video) {
  return new Promise((resolve, reject) => {
    const Ctor = MS();
    const ms = new Ctor();
    if (window.ManagedMediaSource && ms instanceof window.ManagedMediaSource) video.disableRemotePlayback = true;
    const t = setTimeout(() => reject(new Error('sourceopen timeout')), 5000);
    ms.addEventListener('sourceopen', () => { clearTimeout(t); resolve(ms); }, { once: true });
    video.src = URL.createObjectURL(ms);
  });
}

// play() can stay pending for good (a browser with nothing to play into); never wait on it longer than this.
function playWithin(video, ms) {
  return Promise.race([
    video.play().then(() => 'ok', (e) => 'play ' + e.name),
    sleep(ms).then(() => 'play still pending after ' + ms + ' ms'),
  ]);
}

function reset(video) {
  video.pause();
  video.removeAttribute('src');
  video.load();
}

// Plays files (one SourceBuffer each) and samples the element every 100 ms.
async function playFiles(id, lines, files, opts = {}) {
  const video = $('v1');
  const test = { id, lines, files: files.map((f) => f.file), mimes: files.map((f) => f.mime) };
  test.supported = files.map((f) => supported(f.mime));
  try {
    reset(video);
    video.muted = false;
    meter(video);
    const ms = await openSource(video);
    const sbs = [];
    for (const f of files) {
      try { sbs.push(ms.addSourceBuffer(f.mime)); } catch (e) { test.addSourceBuffer = e.name; }
    }
    if (sbs.length !== files.length) {
      test.plays = false; test.sound = false; test.note = 'addSourceBuffer ' + test.addSourceBuffer;
      return record(test);
    }
    test.appends = [];
    for (let i = 0; i < files.length; i++) test.appends.push(await append(sbs[i], await fetchBytes(files[i].file)));
    test.buffered = sbs.map((sb) => { try { return ranges(sb.buffered); } catch (e) { return 'n/a'; } });
    test.elementBuffered = ranges(video.buffered);
    if (video.buffered.length) video.currentTime = video.buffered.start(0);
    let waiting = 0;
    const onWaiting = () => waiting++;
    video.addEventListener('waiting', onWaiting);
    const startBytes = decodedBytes(video);
    let peak = 0;
    test.playOutcome = await playWithin(video, 3000);
    const t0 = performance.now();
    const ct0 = video.currentTime;
    let maxCt = ct0, stuckSince = null, stuckAt = null;
    const total = (opts.seconds || 5) * 1000;
    let seek = null;
    while (performance.now() - t0 < total) {
      await sleep(100);
      const l = level(video);
      if (l !== null) peak = Math.max(peak, l);
      if (video.currentTime > maxCt + 0.01) { maxCt = video.currentTime; stuckSince = null; }
      else if (stuckSince === null) { stuckSince = performance.now(); stuckAt = video.currentTime; }
      if (opts.seekTo && !seek && performance.now() - t0 > 2000) {
        seek = { to: opts.seekTo };
        const seeked = new Promise((r) => { video.addEventListener('seeked', () => r(true), { once: true }); setTimeout(() => r(false), 3000); });
        video.currentTime = opts.seekTo;
        seek.seeked = await seeked;
        const at = video.currentTime;
        await sleep(1500);
        seek.advancedAfter = +(video.currentTime - at).toFixed(2);
        maxCt = Math.max(maxCt, video.currentTime);
      }
    }
    video.removeEventListener('waiting', onWaiting);
    const endBytes = decodedBytes(video);
    test.currentTimeStart = +ct0.toFixed(2);
    test.currentTimeEnd = +video.currentTime.toFixed(2);
    test.advanced = +(maxCt - ct0).toFixed(2);
    test.waiting = waiting;
    test.audioDecodedBytes = startBytes === null ? null : endBytes - startBytes;
    test.peakLevel = ctx ? +peak.toFixed(3) : null;
    test.contextState = ctx ? ctx.state : null;
    test.error = video.error ? `${video.error.code} ${video.error.message || ''}` : null;
    test.seek = seek;
    if (stuckSince !== null && performance.now() - stuckSince > 1000) test.stuckAt = +stuckAt.toFixed(2);
    const expected = (opts.seconds || 5) * 0.7;
    test.plays = !test.error && test.advanced >= Math.min(expected, opts.expectAdvance || expected);
    const hasAudio = files.some((f) => /audio\/|mp4a|opus|flac|alaw|ulaw/.test(f.mime));
    if (!hasAudio) test.sound = null;
    else if (test.audioDecodedBytes !== null) test.sound = test.audioDecodedBytes > 0;
    else if (test.peakLevel !== null && ctx.state === 'running') test.sound = test.peakLevel > 0.02;
    else if (typeof video.mozHasAudio === 'boolean') { test.sound = video.mozHasAudio; test.soundBy = 'mozHasAudio (an audio track was decoded; not heard)'; }
    else test.sound = null;
    test.mozHasAudio = typeof video.mozHasAudio === 'boolean' ? video.mozHasAudio : null;
    if (opts.hole) {
      test.passedHole = maxCt > HOLE_TO + 0.2;
      test.note = test.passedHole ? 'played through the hole' : `stopped at ${test.stuckAt ?? test.currentTimeEnd} s (hole ${HOLE_FROM}-${HOLE_TO} s)`;
      test.plays = !test.error && maxCt > HOLE_FROM - 0.3;
    } else {
      test.note = [test.error && 'error ' + test.error, test.appends.filter((a) => a !== 'ok').join(' '), seek && `seek ${seek.seeked ? 'ok' : 'no seeked'} +${seek.advancedAfter}s`, test.stuckAt != null && `stuck at ${test.stuckAt}`]
        .filter(Boolean).join('; ');
    }
  } catch (e) {
    test.plays = false; test.sound = false; test.note = 'exception ' + e.message;
  }
  return record(test);
}

// The live stand-in: one socket per track, each fragment appended as it comes.
function feed(url, sb, stats) {
  const queue = [];
  let busy = false;
  const pump = () => {
    if (busy || !queue.length || sb.updating) return;
    busy = true;
    try { sb.appendBuffer(queue.shift()); } catch (e) { stats.errors = (stats.errors || 0) + 1; busy = false; }
  };
  sb.addEventListener('updateend', () => { busy = false; pump(); });
  const ws = new WebSocket(url.replace(/^http/, 'ws'));
  ws.binaryType = 'arraybuffer';
  ws.onmessage = (m) => { stats.messages = (stats.messages || 0) + 1; if (!stats.first) stats.first = performance.now(); queue.push(m.data); pump(); };
  return ws;
}

async function liveSource(video, clip, tracks, clips) {
  const ms = await openSource(video);
  const sockets = [];
  const stats = {};
  for (const track of tracks) {
    const sb = ms.addSourceBuffer(clips[clip][track]);
    stats[track] = {};
    sockets.push(feed(`${location.origin}/live/${track}?clip=${clip}`, sb, stats[track]));
  }
  return { ms, sockets, stats };
}

async function startAtEdge(video, timeoutMs = 5000) {
  const t0 = performance.now();
  while (performance.now() - t0 < timeoutMs) {
    if (video.buffered.length) {
      video.currentTime = video.buffered.start(video.buffered.length - 1);
      const outcome = await playWithin(video, 3000);
      if (outcome !== "ok") return outcome;
      return 'ok';
    }
    await sleep(50);
  }
  return 'nothing buffered';
}

function frames(video, onFrame) {
  if (!video.requestVideoFrameCallback) return () => {};
  let on = true;
  const step = (now, meta) => { if (!on) return; onFrame(now, meta); video.requestVideoFrameCallback(step); };
  video.requestVideoFrameCallback(step);
  return () => { on = false; };
}

async function soundStarts(video, since, timeoutMs) {
  const base = decodedBytes(video);
  while (performance.now() - since < timeoutMs) {
    const b = decodedBytes(video);
    if (b !== null && b > (base || 0)) return { ms: Math.round(performance.now() - since), by: 'decoded bytes' };
    const l = level(video);
    if (b === null && l !== null && l > 0.02 && ctx.state === 'running') return { ms: Math.round(performance.now() - since), by: 'level' };
    await sleep(10);
  }
  return null;
}

// V3: muted video only, then the click; A reopens the element with both tracks, B readies a second element and swaps.
async function unmute(clips) {
  if (!clips.cam2) return record({ id: 'V3 unmute', lines: 'V3', plays: null, sound: null, note: 'no cam2 clip on the tool' });
  for (const approach of ['reopen', 'swap']) {
    const test = { id: `V3 unmute (${approach})`, lines: 'V3' };
    const a = $('v1'), b = $('v2');
    try {
      reset(a); reset(b);
      a.muted = true;
      const first = await liveSource(a, 'cam2', ['video'], clips);
      test.startMuted = await startAtEdge(a);
      await sleep(4000);
      let lastFrame = performance.now();
      const stopA = frames(a, (now) => { lastFrame = now; });
      const click = performance.now();
      let target = a;
      let newFrame = null;
      if (approach === 'reopen') {
        first.sockets.forEach((s) => s.close());
        a.muted = false;
        meter(a);
        const second = await liveSource(a, 'cam2', ['video', 'audio'], clips);
        const stop = frames(a, (now) => { if (newFrame === null && now > click) newFrame = now; });
        test.start = await startAtEdge(a);
        const sound = await soundStarts(a, click, 8000);
        test.clickToSoundMs = sound && sound.ms; test.soundBy = sound && sound.by;
        await sleep(500);
        stop();
        test.clickToPictureMs = newFrame && Math.round(newFrame - click);
        // A new src clears the picture at once, so the element is blank from the click to its first new frame.
        test.pictureBlankMs = newFrame && Math.round(newFrame - click);
        second.sockets.forEach((s) => s.close());
      } else {
        b.muted = false;
        meter(b);
        const second = await liveSource(b, 'cam2', ['video', 'audio'], clips);
        test.start = await startAtEdge(b);
        const sound = await soundStarts(b, click, 8000);
        test.clickToSoundMs = sound && sound.ms; test.soundBy = sound && sound.by;
        b.style.visibility = 'visible'; a.style.visibility = 'hidden';
        const swapped = performance.now();
        test.pictureBlankMs = 0;
        test.oldPictureFrozenMs = Math.round(swapped - lastFrame);
        first.sockets.forEach((s) => s.close());
        await sleep(500);
        second.sockets.forEach((s) => s.close());
        target = b;
      }
      stopA();
      test.plays = target.currentTime > 0 && !target.error;
      test.sound = test.clickToSoundMs != null;
      test.note = `click to sound ${test.clickToSoundMs} ms; picture blank ${test.pictureBlankMs} ms`;
    } catch (e) {
      test.plays = false; test.sound = false; test.note = 'exception ' + e.message;
    }
    b.style.visibility = 'hidden'; a.style.visibility = 'visible';
    reset(a); reset(b);
    record(test);
  }
}

// V5: two SourceBuffers fed by two sockets; the flash of the picture against the click of the tone, by wall clock.
async function lipSync(clips) {
  const test = { id: 'V5 lip sync', lines: 'V5' };
  if (!clips.sync) return record({ ...test, plays: null, sound: null, note: 'no sync clip on the tool' });
  const video = $('v1');
  try {
    reset(video);
    video.muted = false;
    const analyser = meter(video);
    const live = await liveSource(video, 'sync', ['video', 'audio'], clips);
    test.start = await startAtEdge(video);
    const canvas = $('probe');
    const g = canvas.getContext('2d', { willReadFrequently: true });
    const flashes = [], clicks = [];
    let lastFlash = -1e9, lastClick = -1e9;
    const stop = frames(video, (now, meta) => {
      g.drawImage(video, 0, 0, 16, 16);
      const px = g.getImageData(0, 0, 16, 16).data;
      let sum = 0;
      for (let i = 0; i < px.length; i += 4) sum += px[i] + px[i + 1] + px[i + 2];
      const bright = sum / (px.length / 4) / 3;
      const shown = meta.expectedDisplayTime || now;
      if (bright > 200 && shown - lastFlash > 1000) { flashes.push({ at: shown, media: +meta.mediaTime.toFixed(3) }); lastFlash = shown; }
    });
    const data = analyser ? new Float32Array(analyser.fftSize) : null;
    const t0 = performance.now();
    while (performance.now() - t0 < 12000) {
      await new Promise((r) => requestAnimationFrame(r));
      if (!data) { await sleep(20); continue; }
      analyser.getFloatTimeDomainData(data);
      let idx = -1;
      for (let i = 0; i < data.length; i++) if (Math.abs(data[i]) > 0.6) { idx = i; break; }
      const now = performance.now();
      if (idx >= 0) {
        const at = now - ((data.length - idx) / ctx.sampleRate) * 1000;
        if (at - lastClick > 1000) { clicks.push({ at, media: +video.currentTime.toFixed(3) }); lastClick = at; }
      }
    }
    stop();
    live.sockets.forEach((s) => s.close());
    const outputLatency = ctx ? (ctx.outputLatency || 0) + (ctx.baseLatency || 0) : 0;
    const offsets = flashes.map((f) => {
      const c = clicks.reduce((best, x) => (best === null || Math.abs(x.at - f.at) < Math.abs(best.at - f.at) ? x : best), null);
      return c && Math.abs(c.at - f.at) < 1000 ? Math.round(c.at + outputLatency * 1000 - f.at) : null;
    }).filter((x) => x !== null);
    test.flashes = flashes; test.clicks = clicks; test.outputLatencyMs = Math.round(outputLatency * 1000);
    test.offsetsMs = offsets;
    const sorted = [...offsets].sort((x, y) => x - y);
    test.medianOffsetMs = sorted.length ? sorted[Math.floor(sorted.length / 2)] : null;
    test.plays = flashes.length > 0;
    test.sound = clicks.length > 0;
    test.note = `sound minus picture: median ${test.medianOffsetMs} ms over ${offsets.length} pairs (positive: sound late), output latency counted ${test.outputLatencyMs} ms`;
  } catch (e) {
    test.plays = false; test.sound = false; test.note = 'exception ' + e.message;
  }
  reset(video);
  record(test);
}

const want = (line) => !only.length || only.includes(line);

async function run() {
  $('start').disabled = true;
  results.label = $('label').value || params.get('label') || '';
  try {
    ctx = new (window.AudioContext || window.webkitAudioContext)();
    // resume() never settles in a browser with no audio device (Firefox headless in a container): wait 2 s at most.
    results.audioContextResume = await Promise.race([ctx.resume().then(() => 'ok', (e) => e.name), sleep(2000).then(() => 'pending')]);
  } catch (e) {
    ctx = null;
  }
  results.audioContext = ctx ? { state: ctx.state, sampleRate: ctx.sampleRate } : null;
  results.managedMediaSource = !!window.ManagedMediaSource;
  results.mediaSource = !!window.MediaSource;
  manifest = await (await fetch('/media/manifest.json')).json();
  const clips = await (await fetch('/clips')).json();
  const h264 = mimeOf('video-h264.mp4').match(/codecs="([^"]+)"/)[1];
  const vp9 = mimeOf('video-vp9.mp4').match(/codecs="([^"]+)"/)[1];

  // V1 (part): what isTypeSupported says, before anything plays.
  const caps = { id: 'V1 isTypeSupported', lines: 'V1', table: {} };
  for (const c of [...V1_CODECS, ...EXTRA_AUDIO]) {
    caps.table[c.name] = {
      audio: supported(`audio/mp4; codecs="${c.codec}"`),
      withH264: supported(`video/mp4; codecs="${h264},${c.codec}"`),
      withVp9: supported(`video/mp4; codecs="${vp9},${c.codec}"`),
    };
  }
  caps.table.video = { h264: supported(`video/mp4; codecs="${h264}"`), vp9: supported(`video/mp4; codecs="${vp9}"`), hevc: supported('video/mp4; codecs="hvc1.1.6.L93.B0"') };
  caps.plays = null; caps.sound = null;
  caps.note = Object.entries(caps.table).map(([k, v]) => `${k}:${JSON.stringify(v.audio || v.h264)}`).join(' ');
  record(caps);

  const audioNames = [...V1_CODECS, ...EXTRA_AUDIO].map((c) => c.name);
  const file = (f) => ({ file: f, mime: mimeOf(f) });

  if (want('control')) {
    await playFiles('control video H.264', 'control', [file('video-h264.mp4')], { seconds: 3 });
    await playFiles('control video VP9', 'control', [file('video-vp9.mp4')], { seconds: 3 });
    for (const a of audioNames) await playFiles(`control audio only ${a}`, 'control', [file(`audio-${a}.mp4`)], { seconds: 3 });
  }
  if (want('V1')) {
    for (const a of audioNames) await playFiles(`V1 ${a} (H.264 + audio, two SourceBuffers)`, 'V1', [file('video-h264.mp4'), file(`audio-${a}.mp4`)]);
  }
  if (want('V11')) {
    for (const a of audioNames) await playFiles(`V11 muxed H.264 + ${a}`, 'V11', [file(`muxed-h264-${a}.mp4`)], { seconds: 5, seekTo: 7.2 });
    for (const a of ['opus', 'flac']) await playFiles(`V11 muxed VP9 + ${a}`, 'V11', [file(`muxed-vp9-${a}.mp4`)], { seconds: 5, seekTo: 7.2 });
  }
  if (want('V2')) {
    for (const a of ['aac', 'opus', 'flac']) {
      await playFiles(`V2 two SourceBuffers, audio ${a} with a 2 s hole`, 'V2', [file('video-h264.mp4'), file(`audio-${a}-hole.mp4`)], { seconds: 8, hole: true });
    }
  }
  if (want('V12')) {
    for (const v of ['h264', 'vp9']) {
      for (const a of v === 'h264' ? ['aac', 'alaw', 'opus', 'flac'] : ['opus', 'flac']) {
        await playFiles(`V12 ${v}+${a}, audio 3-5 s free, both-tracks init`, 'V12', [file(`free-${v}-${a}.mp4`)], { seconds: 8, hole: true });
        await playFiles(`V12 ${v}+${a}, video-only init, muxed media`, 'V12', [file(`vinit-${v}-${a}.mp4`)], { seconds: 6 });
        await playFiles(`V12 ${v}+${a}, video-only init, media with free`, 'V12', [file(`vinitfree-${v}-${a}.mp4`)], { seconds: 6 });
      }
    }
  }
  if (want('V13')) {
    for (const v of ['h264', 'vp9']) {
      for (const a of v === 'h264' ? ['aac', 'opus'] : ['opus', 'flac']) {
        await playFiles(`V13 ${v}+${a}, mfhd per track`, 'V13', [file(`seq-pertrack-${v}-${a}.mp4`)], { seconds: 5, seekTo: 7.2 });
        await playFiles(`V13 ${v}+${a}, mfhd shared with jumps`, 'V13', [file(`seq-gaps-${v}-${a}.mp4`)], { seconds: 5, seekTo: 7.2 });
      }
    }
  }
  if (want('V5')) await lipSync(clips);
  if (want('V3')) await unmute(clips);

  results.finished = new Date().toISOString();
  $('status').textContent = 'Finished. Sending the results to the tool…';
  try {
    const response = await fetch('/results?label=' + encodeURIComponent(results.label || 'browser'), {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(results),
    });
    $('status').textContent = response.ok ? 'Finished. The results are with the tool; you can close this page.' : 'Finished, but the tool did not take the results (' + response.status + ').';
  } catch (e) {
    $('status').textContent = 'Finished, but the results could not be sent: ' + e.message;
  }
  window.__done = true;
}

$('start').addEventListener('click', () => { $('status').textContent = 'Running…'; run(); });
if (auto) {
  $('label').value = params.get('label') || 'headless';
  run();
}
