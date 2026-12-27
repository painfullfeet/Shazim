'use strict';
// The phone's page. Everything it knows comes from Api.cs, through call() and the events at the end.

// ===== Bridge =====

const DEV = location.hostname === 'localhost'; // the Dev host, on the PC
let port = null, lastId = 0;
const waiting = new Map();

function call(m, a = {}) {
  if (DEV) return fetch('/api/' + m, { method: 'POST', body: JSON.stringify(a) }).then(r => r.json()).then(o => { if ('e' in o) throw new Error(o.e); return o.r; });
  return new Promise((ok, no) => { waiting.set(++lastId, { ok, no }); port.postMessage(JSON.stringify({ id: lastId, m, a })); });
}
function receive(text) {
  const o = JSON.parse(text);
  if (o.ev) { on[o.ev]?.(o.d); return; }
  const w = waiting.get(o.id);
  waiting.delete(o.id);
  if (w) 'e' in o ? w.no(new Error(o.e)) : w.ok(o.r);
}

// ===== Small tools =====

const $ = (s, from = document) => from.querySelector(s);
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => '&#' + c.charCodeAt(0) + ';');
class Safe { constructor(s) { this.s = s; } toString() { return this.s; } }
/** Text that comes from the network is always escaped: only html`…` goes in as it is. */
function html(parts, ...values) {
  const put = v => v instanceof Safe ? v.s : Array.isArray(v) ? v.map(put).join('') : v === false || v == null ? '' : esc(v);
  return new Safe(parts.map((p, i) => p + (i < values.length ? put(values[i]) : '')).join(''));
}
const icon = n => new Safe(`<svg class="ic" viewBox="0 0 256 256" aria-hidden="true"><path d="${ICONS[n]}"/></svg>`);
let texts = {}, lang = 'fr', home = { genres: [], speeds: [1], country: 'FR' };
const t = (key, ...a) => (texts[key] ?? key).replace(/\{(\d)\}/g, (_, i) => a[i]);

/** Objects shown in the lists, by number: the buttons carry the number. */
const things = [];
const ref = o => things.push(o) - 1;

const web = u => /^https:\/\//.test(u ?? '') ? u : '';
const art = (url, size = '', inside = '') => html`<span class="art ${size}">${web(url) ? html`<img src="${url}" alt="" loading="lazy" data-art>` : ''}${inside}</span>`;
document.addEventListener('error', e => { if (e.target.dataset && 'art' in e.target.dataset) e.target.remove(); }, true);

const clock = s => { s = Math.max(0, Math.floor(s)); const m = Math.floor(s / 60) % 60, h = Math.floor(s / 3600), x = String(s % 60).padStart(2, '0'); return h ? `${h}:${String(m).padStart(2, '0')}:${x}` : `${m}:${x}`; };
const minutes = s => { const m = Math.max(1, Math.round(s / 60)); return m < 60 ? m + ' min' : `${Math.floor(m / 60)} h ${String(m % 60).padStart(2, '0')}`; };
function day(iso) {
  const d = new Date(iso), now = new Date();
  if (d.getFullYear() < 1990) return '';
  const days = Math.round((new Date(now.getFullYear(), now.getMonth(), now.getDate()) - new Date(d.getFullYear(), d.getMonth(), d.getDate())) / 864e5);
  if (days === 0) return t('podcast.today');
  if (days === 1) return t('podcast.yesterday');
  return d.toLocaleDateString(lang, { day: 'numeric', month: 'short', year: d.getFullYear() === now.getFullYear() ? undefined : 'numeric' });
}

let toastTimer;
function toast(text) {
  const e = $('#toast');
  e.textContent = text;
  e.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => e.hidden = true, 4500);
}
const empty = (title, text, button) => html`<div class="empty"><h2>${title}</h2><p class="mist">${text}</p>${button ?? ''}</div>`;

/** Fills an element with what comes; an answer that arrives after a newer request is dropped. */
async function fill(el, work, draw) {
  const turn = el.turn = (el.turn ?? 0) + 1;
  const wait = setTimeout(() => { if (el.turn === turn) el.innerHTML = html`<p class="empty mist">${t('detail.loading')}</p>`; }, 250);
  try {
    const got = await work();
    if (el.turn === turn) el.innerHTML = draw(got);
  } catch (e) {
    if (el.turn !== turn) return;
    el.innerHTML = empty(t('phone.error'), e.message, html`<button class="btn">${t('radio.map_retry')}</button>`);
    $('.btn', el).onclick = () => fill(el, work, draw);
  } finally { clearTimeout(wait); }
}

// ===== Tabs =====

const TABS = [['listen', 'House', 'phone.home'], ['search', 'MagnifyingGlass', 'mainwin.rechercher'], ['library', 'Books', 'mainwin.bibliotheque'], ['radio', 'Radio', 'mainwin.radio'], ['podcasts', 'Podcast', 'mainwin.podcasts']];
let tab = 'listen', newShows = 0;

function drawTabs() {
  $('#tabs').innerHTML = html`${TABS.map(([id, i, name]) => html`<button role="tab" aria-selected="${id === tab}" data-do="tab" data-tab="${id}">${icon(i)}<span class="cut">${t(name)}</span>${id === 'podcasts' && newShows > 0 && html`<b aria-label="${t('podcast.new_count', newShows)}">${newShows}</b>`}</button>`)}`;
}
function openTab(id) {
  while (sheets.length) closeSheet();
  if (id === tab) $('#' + id).scrollTo({ top: 0, behavior: 'smooth' });
  tab = id;
  for (const [x] of TABS) $('#' + x).hidden = x !== id;
  drawTabs();
  show[id]();
}

// ===== Sheets: pages that open over a tab =====

const sheets = [];
function openSheet(content) {
  const el = document.createElement('div');
  el.className = 'sheet';
  el.innerHTML = content;
  $('#sheets').append(el);
  sheets.push(el);
  return el;
}
function closeSheet() { sheets.pop()?.remove(); }
const topBar = (right = '') => html`<div class="bar-top"><button class="bt" data-do="back" aria-label="${t('mainwin.fermer')}">${icon('ArrowLeft')}</button><span style="display:flex">${right}</span></div>`;

/** The phone's own Back: closes what is on top, then goes to the first tab, then leaves. */
function goBack() {
  if (!$('#player').hidden) $('#player').classList.contains('karaoke') ? act.full() : openPlayer(false);
  else if (sheets.length) closeSheet();
  else if (tab !== 'listen') openTab('listen');
  else call('device.minimize');
}

// ===== Songs =====

/** Free music and the phone's own files: the whole song is played natively, screen off too. */
const whole = track => /^(audius|archive|phone):/.test(track.id);
const canKeep = track => track.id.startsWith('archive:') || track.source === 'audius-download';
/** Songs downloaded or coming down: id → { progress, file }. */
const kept = new Map();
const keepIcon = id => { const s = kept.get(id); return s?.progress != null ? new Safe(Math.round(s.progress * 100) + ' %') : icon(s?.file ? 'Check' : 'Download'); };
const keepButton = track => canKeep(track) && html`<button class="bt small ${kept.get(track.id)?.file && 'on'}" data-do="keep" data-keep="${track.id}" data-n="${ref(track)}" aria-label="${t('podcast.download')}">${keepIcon(track.id)}</button>`;

const trackRow = (track, list, note, side) => html`<div class="row ${playing()?.id === track.id && 'now'}" data-id="${track.id}">
  <button class="t row" data-do="play" data-n="${ref({ track, list })}">${art(track.albumArtUrl, '', web(track.albumArtUrl) ? '' : icon('MusicNotes'))}<span class="t"><span class="cut" style="display:block">${track.title || t('core.unknown_title')}</span><span class="cut mist small" style="display:block">${[track.artist, note].filter(Boolean).join(' · ')}</span></span></button>
  ${side ?? keepButton(track)}<button class="bt" data-do="song" data-n="${ref(track)}" aria-label="${t('phone.options')}">${icon('Dots')}</button></div>`;
const length = track => track.durationMs > 0 ? clock(track.durationMs / 1000) : '';
const card = (what, thing, picture, title, line, round, mark) => html`<button class="card ${round && 'round'}" data-do="${what}" data-n="${ref(thing)}">${art(picture, '', web(picture) ? '' : icon(mark ?? 'MusicNotes'))}<span class="two">${title}</span>${line && html`<span class="cut mist small">${line}</span>`}</button>`;
const shelf = (title, cards) => cards.length > 0 && html`<h2>${title}</h2><div class="shelf">${cards}</div>`;
const artistCard = a => card('artist', a.name, a.pictureUrl, a.name, '', true);
const albumCard = a => card('album', a, a.coverUrl, a.title, [a.kind === 'free' && a.artist, a.releaseDate?.slice(0, 4)].filter(Boolean).join(' · '));
const listButtons = list => html`<div class="acts"><button class="btn go" data-do="play" data-n="${ref({ track: list[0], list })}">${icon('PlayFill')}${t('library.play_all')}</button><button class="btn" data-do="shuffle" data-n="${ref(list)}">${icon('Shuffle')}${t('library.shuffle')}</button></div>`;

const show = {
  listen() { drawHome(); },
  search() {
    const el = $('#search');
    if (el.innerHTML) return;
    el.innerHTML = html`<div class="head"><h1>${t('mainwin.rechercher')}</h1></div><label class="find">${icon('MagnifyingGlass')}<input type="search" enterkeyhint="search" placeholder="${t('search.placeholder')}" aria-label="${t('search.placeholder')}"></label><div class="chips">${chips('find', [['all', t('phone.all_music')], ['free', t('phone.free')]], 'all')}</div><div class="out"></div>`;
    typed($('input', el), drawSearch);
    drawSearch();
  },
  library() {
    const el = $('#library');
    if (!el.innerHTML) {
      el.innerHTML = html`<div class="head"><h1>${t('mainwin.bibliotheque')}</h1><button class="btn slim" data-do="import">${icon('Export')}${t('phone.import')}</button></div><label class="find">${icon('MagnifyingGlass')}<input type="search" placeholder="${t('library.titre_artiste_ou_album')}" aria-label="${t('library.titre_artiste_ou_album')}"></label><div class="chips">${chips('lib', [['all', t('library.tous')], ['fav', t('library.favoris')], ['lists', t('phone.playlists')], ['kept', t('phone.downloads')], ['phone', t('phone.on_phone')]], 'all')}</div><div class="out"></div>`;
      typed($('input', el), drawLibrary);
    }
    drawLibrary();
  },
  radio() {
    const el = $('#radio');
    if (el.innerHTML) { if (chosen.radio === 'fav') drawRadio(); return; }
    const styles = ['pop', 'rock', 'hiphop', 'electronic', 'dance', 'jazz', 'classical', 'lofi', 'news'];
    chosen.radio = 'country';
    el.innerHTML = html`<div class="head"><h1>${t('mainwin.radio')}</h1></div><label class="find">${icon('MagnifyingGlass')}<input type="search" placeholder="${t('radio.search')}" aria-label="${t('radio.search')}"></label><div class="chips">${chips('radio', [['fav', t('radio.favorites')], ['country', t('phone.country')], ['world', t('radio.top_world')], ...styles.map(s => [s, t('radio.style_' + s)])], 'country')}</div><div class="out"></div>`;
    typed($('input', el), drawRadio);
    drawRadio();
  },
  podcasts() {
    const el = $('#podcasts');
    if (!el.innerHTML) {
      chosen.pod = newShows > 0 ? 'mine' : 'top';
      el.innerHTML = html`<div class="head"><h1>${t('mainwin.podcasts')}</h1></div><label class="find">${icon('MagnifyingGlass')}<input type="search" placeholder="${t('podcast.search')}" aria-label="${t('podcast.search')}"></label><div class="chips">${chips('pod', [...['mine', 'progress', 'downloads', 'top'].map(k => [k, t('podcast.filter_' + k)]), ...home.genres.map(g => ['g' + g.id, t('podcast.genre_' + g.key)])], chosen.pod)}</div><div class="out"></div>`;
      typed($('input', el), drawPodcasts);
    } else if (!['mine', 'progress', 'downloads'].includes(chosen.pod)) return;
    drawPodcasts();
  },
};

const chosen = { lib: 'all', find: 'all' };
const chips = (group, list, now) => list.map(([key, name]) => html`<button class="chip" aria-pressed="${key === now}" data-do="chip" data-group="${group}" data-key="${key}">${name}</button>`);
function typed(input, go) {
  let timer;
  input.oninput = () => { clearTimeout(timer); timer = setTimeout(go, 450); };
  input.onkeydown = e => { if (e.key === 'Enter') { clearTimeout(timer); go(); input.blur(); } };
}

function drawSearch() {
  const out = $('#search .out'), query = $('#search input').value.trim(), some = query.length > 1;
  if (chosen.find === 'free')
    return fill(out, () => Promise.all([some ? call('free.search', { query }) : call('free.top'), call('free.albums', { query: some ? query : '' }).catch(() => [])]), ([l, albums]) =>
      html`<p class="mist small">${t('phone.free_text')}</p>${shelf(t('phone.free_albums'), albums.map(albumCard))}${l.length > 0 && html`<h2>${t('search.songs')}</h2>`}${l.map(x => trackRow(x, l, length(x)))}${!l.length && !albums.length && empty(t('home.no_result'), t('radio.none_text'))}`);
  if (!some) return fill(out, () => call('charts'), l => html`<h2>${t('phone.charts')}</h2>${l.map(x => trackRow(x, l))}`);
  return fill(out, () => call('search', { query }), ({ artists, songs }) => artists.length || songs.length
    ? html`${shelf(t('search.artists'), artists.map(artistCard))}${songs.length > 0 && html`<h2>${t('search.songs')}</h2>`}${songs.map(x => trackRow(x, songs, length(x)))}`
    : empty(t('home.no_result'), t('phone.try_free'), html`<button class="btn" data-do="chip" data-group="find" data-key="free">${t('phone.free')}</button>`));
}

const size = bytes => (bytes / 1048576).toFixed(bytes < 1e7 ? 1 : 0).replace('.', lang === 'en' ? '.' : ',') + (lang === 'fr' ? ' Mo' : ' MB');
const songsOf = n => t(n === 1 ? 'phone.song' : 'phone.songs', n);
let onPhone = [];
function drawLibrary() {
  const query = $('#library input').value.trim(), filter = chosen.lib, out = $('#library .out');
  const match = x => !query || (x.title + ' ' + x.artist).toLowerCase().includes(query.toLowerCase());
  if (filter === 'lists') return fill(out, () => call('playlist.mine'), l => html`<div class="acts" style="margin-top:0"><button class="btn slim" data-do="new-list">${icon('Plus')}${t('phone.new_playlist')}</button><button class="btn slim" data-do="commute">${icon('ClockCounterClockwise')}${t('phone.commute')}</button></div>
    ${l.length ? html`<div class="grid">${l.map(listCard)}</div>` : empty(t('phone.no_playlists'), t('phone.no_playlists_text'))}`);
  if (filter === 'phone') return fill(out, () => call('phone.music'), l => {
    if (!l) return empty(t('phone.files_denied'), t('phone.files_denied_text'), html`<button class="btn" data-do="chip" data-group="lib" data-key="phone">${t('radio.map_retry')}</button>`);
    onPhone = l;
    const found = l.filter(match);
    return found.length ? html`${listButtons(found)}${found.map(x => trackRow(x, found, length(x)))}` : empty(t('phone.no_files'), t('phone.no_files_text'));
  });
  if (filter === 'kept') return fill(out, () => Promise.all([call('downloads'), call('podcast.downloads')]), ([songs, episodes]) => {
    const list = songs.map(x => x.track);
    if (!songs.length && !episodes.length) return empty(t('phone.no_kept'), t('phone.no_kept_text'), html`<button class="btn" data-do="see-free">${t('phone.free')}</button>`);
    return html`${songs.length > 0 && html`<p class="mist small">${t('phone.kept_total', songsOf(songs.length), size(songs.reduce((n, x) => n + x.size, 0)))}</p>${listButtons(list)}`}
      ${songs.filter(x => match(x.track)).map(x => trackRow(x.track, list, x.file + ' · ' + size(x.size), html`<button class="bt" data-do="keep" data-n="${ref(x.track)}" aria-label="${t('podcast.download_delete')}">${icon('Trash')}</button>`))}
      ${episodes.length > 0 && html`<h2>${t('mainwin.podcasts')}</h2>`}${episodes.map(r => episodeRow(r, true))}`;
  });
  return fill($('#library .out'), () => call('library', { query, filter }), l => {
    const tracks = l.map(x => x.track);
    if (l.length) return html`${l.map(x => trackRow(x.track, tracks, x.count > 1 ? '×' + x.count : ''))}`;
    if (query) return empty(t('home.no_result'), t('lib.no_match', query));
    return filter === 'fav' ? empty(t('lib.no_fav_title'), t('lib.no_fav_text')) : empty(t('lib.empty_title'), t('phone.empty_library'));
  });
}
async function drawRecent() {
  const l = (await call('library', { query: '' })).slice(0, 4), tracks = l.map(x => x.track);
  $('#home-recent').innerHTML = l.length ? html`<h2>${t('home.recemment')}</h2>${tracks.map(x => trackRow(x, tracks))}` : '';
}

// ===== Home: each shelf comes by itself, one that cannot come is left out =====

let homeAt = 0;
const listCard = p => card('my-list', p, p.tracks.find(x => web(x.albumArtUrl))?.albumArtUrl, p.name, songsOf(p.tracks.length), false, 'Playlist');
function drawHome() {
  const put = (id, work, draw) => work().then(got => { $('#home-' + id).innerHTML = draw(got) || ''; }, () => { homeAt = 0; });
  drawRecent();
  put('resume', () => call('podcast.progress'), l => l.length && html`<h2>${t('phone.resume')}</h2>${l.slice(0, 2).map(r => episodeRow(r, true))}`);
  const lists = () => Promise.all([call('playlist.mine'), call('playlist.popular').catch(() => [])]);
  put('lists', lists, ([mine, popular]) => shelf(t('phone.playlists'), [...mine.map(listCard), ...popular.map(p => card('popular-list', p, p.pictureUrl, p.title, songsOf(p.count)))]));
  put('radios', () => call('radio.favorites').then(l => l.length > 2 ? l : call('radio.top', { country: home.country }).then(top => [...l, ...top.filter(r => !l.some(x => x.station.stationuuid === r.station.stationuuid))])),
    l => shelf(t('mainwin.radio'), l.slice(0, 15).map(r => card('station', r.station, r.station.favicon, r.station.name.trim(), '', false, 'Radio'))));
  if (Date.now() - homeAt < 1800e3) return; // the rest changes slowly
  homeAt = Date.now();
  put('popular', () => call('charts'), l => shelf(t('phone.charts'), l.slice(0, 25).map(x => card('play', { track: x, list: l }, x.albumArtUrl, x.title, x.artist))));
  put('podcasts', () => call('podcast.top', { genre: 0 }), l => shelf(t('mainwin.podcasts'), l.slice(0, 20).map(s => card('show', s.show, s.show.artworkUrl, s.show.title, s.show.author))));
  put('free', () => call('free.top'), l => shelf(t('phone.free_shelf'), l.slice(0, 20).map(x => card('play', { track: x, list: l }, x.albumArtUrl, x.title, x.artist))));
}

// ===== Artists, albums, playlists =====

function openArtist(name) {
  const el = openSheet(html`${topBar()}<div class="out"></div>`);
  fill($('.out', el), () => call('artist', { name }), a => {
    if (!a) return empty(t('home.no_result'), name);
    const of = kinds => a.albums.filter(x => kinds.includes(x.kind));
    return html`<div class="hero">${art(a.artist.pictureUrl, 'round')}<div style="min-width:0"><h1>${a.artist.name}</h1><p class="mist small">${t('phone.albums', a.albums.length)}</p></div></div>
      ${a.top.length > 0 && listButtons(a.top)}
      ${shelf(t('phone.kind_albums'), of(['album']).map(albumCard))}${shelf(t('phone.kind_singles'), of(['single', 'ep']).map(albumCard))}${shelf(t('phone.kind_others'), a.albums.filter(x => !['album', 'single', 'ep'].includes(x.kind)).map(albumCard))}
      <h2>${t('artist.top')}</h2>${a.top.map(x => trackRow(x, a.top, length(x)))}${shelf(t('artist.related'), a.related.map(artistCard))}`;
  });
}
/** A page with a list of songs. `buttons` and `side` add what this kind of list can do. */
function openList({ title, line, picture, work, buttons, side }) {
  const el = openSheet(html`${topBar()}<div class="out"></div>`);
  fill($('.out', el), work, l => html`<div class="hero">${art(picture, '', web(picture) ? '' : icon('Playlist'))}<div style="min-width:0"><h2>${title}</h2><p class="mist small">${line}</p><p class="mist small">${songsOf(l.length)}${l.some(x => x.durationMs) && ' · ' + minutes(l.reduce((n, x) => n + x.durationMs, 0) / 1000)}</p></div></div>
    ${l.length > 0 ? listButtons(l) : empty(t('phone.empty_playlist'), '')}${buttons?.(l)}${l.map((x, i) => trackRow(x, l, length(x), side?.(x, i)))}`);
  return el;
}
const openAlbum = a => openList({
  title: a.title, line: [a.artist, a.releaseDate?.slice(0, 4)].filter(Boolean).join(' · '), picture: a.coverUrl, work: () => call('album', { album: a }),
  buttons: l => a.kind === 'free' && l.length > 0 && html`<div class="acts" style="margin-top:-6px"><button class="btn slim" data-do="keep-all" data-n="${ref(l)}">${icon('Download')}${t('phone.keep_all')}</button><span class="mist small">${l[0].label}</span></div>`,
});
const openMine = p => openList({
  title: p.name, line: '', picture: p.tracks.find(x => web(x.albumArtUrl))?.albumArtUrl, work: async () => p.tracks,
  buttons: () => html`<div class="acts" style="margin-top:-6px"><button class="btn slim" data-do="delete-list" data-n="${ref(p)}">${icon('Trash')}${t('phone.delete_playlist')}</button></div>`,
  side: (x, i) => html`<button class="bt" data-do="unlist" data-n="${ref({ p, i })}" aria-label="${t('phone.unlist')}">${icon('Minus')}</button>`,
});
/** Puts songs in a playlist, an existing one or a new one. */
async function openAdd(tracks) {
  const mine = await call('playlist.mine');
  const el = openSheet(html`${topBar()}<h1>${t('phone.add_to')}</h1><form class="find" style="margin-top:16px">${icon('Plus')}<input maxlength="60" placeholder="${t('phone.playlist_name')}" aria-label="${t('phone.playlist_name')}"><button class="link">${t('phone.create')}</button></form>
    ${tracks.length > 0 && mine.map(p => html`<button class="row" data-do="add" data-n="${ref({ p, tracks })}">${art(p.tracks.find(x => web(x.albumArtUrl))?.albumArtUrl, '', icon('Playlist'))}<span class="t"><span class="cut" style="display:block">${p.name}</span><span class="mist small">${songsOf(p.tracks.length)}</span></span></button>`)}`);
  $('form', el).onsubmit = async e => {
    e.preventDefault();
    const name = $('input', el).value.trim();
    if (!name) return;
    await call('playlist.create', { name, tracks });
    closeSheet();
    listsChanged(t('phone.created', name));
  };
}
function listsChanged(text) { toast(text); drawHome(); if (tab === 'library') drawLibrary(); }

// ===== Commute: songs that last the journey =====

function openCommute() {
  let from = 'mine';
  const el = openSheet(html`${topBar()}<h1>${t('phone.commute')}</h1><p class="mist" style="margin:8px 0 20px">${t('phone.commute_text')}</p><p class="big"></p><div class="seek"><input type="range" min="5" max="120" step="5" aria-label="${t('phone.commute')}"></div>
    <div class="chips" style="margin-top:14px"><button class="chip" aria-pressed="true" data-from="mine">${t('phone.commute_mine')}</button><button class="chip" aria-pressed="false" data-from="offline">${t('phone.commute_offline')}</button></div><button class="btn go" style="width:100%">${t('phone.commute_go')}</button><div class="out"></div>`);
  const bar = $('input', el);
  bar.value = localStorage.commute ?? 25;
  bar.oninput = () => { $('.big', el).textContent = t('phone.minutes', bar.value); bar.style.setProperty('--p', (bar.value - 5) / 115 * 100 + '%'); };
  bar.oninput();
  for (const c of el.querySelectorAll('[data-from]')) c.onclick = () => { from = c.dataset.from; for (const x of el.querySelectorAll('[data-from]')) x.setAttribute('aria-pressed', x === c); };
  $('.btn.go', el).onclick = () => {
    localStorage.commute = bar.value;
    fill($('.out', el), async () => {
      if (from === 'offline' && !onPhone.length) onPhone = await call('phone.music') ?? [];
      return call('commute', { minutes: +bar.value, from, phone: [...onPhone].sort(() => Math.random() - .5).slice(0, 400) });
    }, l => {
      const s = l.reduce((n, x) => n + x.durationMs, 0) / 1000;
      l.ends = true; // arrived: nothing after it
      if (!l.length) return empty(t('phone.commute_none'), t('phone.no_kept_text'));
      return html`<h2>${t('phone.commute_ready', l.length, clock(s), new Date(Date.now() + s * 1000).toLocaleTimeString(lang, { hour: '2-digit', minute: '2-digit' }))}</h2>${listButtons(l)}${l.map(x => trackRow(x, l, length(x)))}`;
    });
  };
}

// ===== Sleep timer =====

let sleepAt = 0;
function openSleep() {
  const left = sleepAt > Date.now() ? Math.ceil((sleepAt - Date.now()) / 60000) : 0;
  openSheet(html`${topBar()}<h1>${t('phone.sleep')}</h1><p class="mist" style="margin:8px 0 20px">${left ? t('phone.sleep_left', left) : t('phone.sleep_text')}</p><div class="acts">${[10, 20, 30, 45, 60, 90].map(m => html`<button class="btn" data-do="sleep" data-m="${m}">${m} min</button>`)}</div>${left > 0 && html`<button class="btn slim" data-do="sleep" data-m="0">${t('phone.sleep_off')}</button>`}`);
}

async function openTrack(track, at) {
  const heard = performance.now();
  const el = openSheet(html`${topBar(html`<button class="bt" data-do="share" data-n="${ref(track)}" aria-label="${t('share.button')}">${icon('ShareNetwork')}</button><button class="bt" data-do="like" data-n="${ref(track)}">${icon('Heart')}</button>`)}
    ${art(track.albumArtUrl, 'cover')}<h1>${track.title}</h1><p class="mist"><button class="link" data-do="artist" data-n="${ref(track.artist)}">${track.artist}</button> ${[track.album, track.releaseYear].filter(Boolean).map(x => '· ' + x).join(' ')}</p>
    <div class="acts"><button class="btn go" data-do="play" data-n="${ref({ track, list: [track] })}">${icon('PlayFill')}${t('library.play_full')}</button>${canKeep(track) && html`<button class="btn" data-do="keep" data-n="${ref(track)}">${icon('Download')}${t(kept.get(track.id)?.file ? 'podcast.download_delete' : 'podcast.download')}</button>`}</div>
    <div class="acts"><button class="btn slim" data-do="add-to" data-n="${ref(track)}">${icon('ListPlus')}${t('phone.add_to')}</button><button class="btn slim" data-do="alike" data-n="${ref(track)}">${icon('Infinity')}${t('phone.alike')}</button></div>
    <div class="acts more"></div><div class="lyr"><p class="mist small">${t('lyrics.loading')}</p></div>`);
  call('track', { id: track.id }).then(mine => {
    if (!mine) return;
    track.isFavorite = mine.isFavorite;
    drawHeart(el, track);
    $('.more', el).insertAdjacentHTML('beforeend', html`<button class="btn slim" data-do="delete" data-n="${ref(track)}">${icon('Trash')}${t('phone.delete')}</button>`);
  });
  drawHeart(el, track);
  $('.more', el).insertAdjacentHTML('afterbegin', html`${(track.externalLinks ?? []).filter(l => ['Spotify', 'Apple Music', 'Deezer', 'YouTube Music', 'YouTube'].includes(l.platform)).slice(0, 4).map(l => html`<button class="btn slim" data-do="link" data-url="${l.url}">${l.platform}</button>`)}`);
  // Heard a moment ago: the lyrics follow what is playing in the room.
  drawLyrics($('.lyr', el), track, () => at == null ? null : at + (performance.now() - heard) / 1000);
}
function drawHeart(el, track) {
  const b = $('[data-do=like]', el);
  if (!b) return;
  b.classList.toggle('on', !!track.isFavorite);
  b.innerHTML = icon(track.isFavorite ? 'HeartFill' : 'Heart');
  b.setAttribute('aria-label', t('player.like'));
  b.setAttribute('aria-pressed', !!track.isFavorite);
}

// ===== Lyrics =====

/** Shows the lyrics; `now` gives the second of the song, or null when nothing is to be followed. */
async function drawLyrics(el, track, now, seek) {
  const turn = el.turn = (el.turn ?? 0) + 1;
  let l = null;
  try { l = await call('lyrics', { track }); } catch { }
  if (el.turn !== turn) return;
  if (!l || !l.lines.length) { el.innerHTML = html`<p class="mist small">${t(l?.instrumental ? 'player.instrumental' : 'player.no_lyrics')}</p>`; return; }
  const follow = l.synced && now() != null;
  el.l = l;
  el.track = track;
  el.classList.toggle('sync', follow);
  el.innerHTML = html`${l.lines.map(x => html`<p>${x.text || '♪'}</p>`)}<span class="mist small">${t('lyrics.source_named', l.source)}</span>`;
  if (!follow) return;
  const lines = [...el.querySelectorAll('p')];
  let last = -1, touched = 0;
  const scroller = seek ? el : el.closest('.sheet');
  scroller.addEventListener('touchmove', () => touched = Date.now(), { passive: true });
  // A clip lasts longer than its song: until the user shows the line being sung, nothing is lit.
  const clip = () => !!seek && ownTiming(), shift = () => clip() ? l.clipOffset : l.offset, loose = () => clip() && l.clipOffset === 0;
  new ResizeObserver(() => { last = -2; }).observe(scroller); // the phone was turned: back to the line being sung
  if (seek) lines.forEach((p, i) => p.onclick = () => loose() ? nudge(l.lines[i].at - now() - 0.15 || 0.01) : seek(l.lines[i].at - shift()));
  el.step = () => {
    let s = now();
    if (s == null) return;
    s += shift();
    if (el.classList.toggle('loose', loose())) { for (const p of el.querySelectorAll('.on')) p.classList.remove('on'); last = -1; return; }
    let i = -1;
    while (i + 1 < l.lines.length && l.lines[i + 1].at <= s + 0.15) i++;
    if (i === last) return;
    for (const p of el.querySelectorAll('.on')) p.classList.remove('on');
    last = i;
    lines[i]?.classList.add('on');
    if (i >= 0 && Date.now() - touched > 4000) {
      const a = lines[i].getBoundingClientRect(), b = scroller.getBoundingClientRect();
      scroller.scrollBy({ top: a.top - b.top - b.height * 0.4, behavior: 'smooth' });
    }
  };
}

/** Moves the lyrics of what plays by some seconds, and remembers it for this song (0: back to their own timing). */
async function nudge(by) {
  const el = $('#player .lyr');
  if (!el?.l?.synced) return;
  const clip = ownTiming(), to = await call('lyrics.nudge', { track: el.track, by, clip });
  el.l[clip ? 'clipOffset' : 'offset'] = to;
  $('#player .shift').textContent = shiftText(to);
}
const shiftText = s => t('lyrics.nudge', (s > 0 ? '+' : '') + s.toFixed(1).replace('.', lang === 'en' ? '.' : ','));

// ===== Listening to the room =====

let hearing = false;
function drawListen() {
  $('#listen').innerHTML = html`<div class="top"><h1 class="title"></h1><button class="shazam" data-do="listen"><i></i><i></i></button><p class="say mist small"></p></div><div class="acts home-acts"><button class="btn slim" data-do="commute">${icon('ClockCounterClockwise')}${t('phone.commute')}</button><button class="btn slim" data-do="open-sleep">${icon('Moon')}${t('phone.sleep')}</button></div>
    ${['resume', 'popular', 'lists', 'podcasts', 'radios', 'free', 'recent'].map(id => html`<div id="home-${id}"></div>`)}`;
  say(t('phone.tap'), t('phone.hint'));
}
function say(title, text) {
  $('#listen .title').textContent = title;
  $('#listen .say').textContent = text;
  $('.shazam').setAttribute('aria-label', title);
}
async function listen() {
  if (hearing) { call('identify.stop'); return; }
  if (song?.on) yt?.pauseVideo?.();
  hearing = true;
  say(t('home.listening'), t('phone.closer'));
  try {
    const o = await call('identify');
    say(t('phone.tap'), t('phone.hint'));
    if (o?.kind === 'match') { drawRecent(); openTrack(o.track, o.at); }
    else if (o?.kind === 'denied') say(t('home.cannot_recognise'), t('phone.denied'));
    else if (o?.kind === 'silence') say(t('home.no_sound'), t('phone.no_sound'));
    else if (o?.kind === 'nomatch') say(t('home.no_result'), o.message);
    else if (o?.kind === 'error') say(t('home.cannot_recognise'), o.queued ? t('phone.offline_kept') : o.message);
  } catch (e) { say(t('home.cannot_recognise'), e.message); }
  hearing = false;
  $('.shazam').style.setProperty('--s', 1);
}

// ===== Radios =====

const stationRow = r => html`<div class="row ${playing()?.id === 'radio:' + r.station.stationuuid && 'now'}" data-id="radio:${r.station.stationuuid}">
  <button class="t row" data-do="station" data-n="${ref(r.station)}">${art(r.station.favicon, '', web(r.station.favicon) ? '' : icon('Radio'))}<span class="t"><span class="cut" style="display:block">${r.station.name.trim()}</span><span class="cut mist small" style="display:block">${r.detail || r.station.country}</span></span></button>
  <button class="bt ${r.liked && 'on'}" data-do="station-like" data-n="${ref(r)}" aria-pressed="${r.liked}" aria-label="${t('radio.favorite')}">${icon(r.liked ? 'HeartFill' : 'Heart')}</button></div>`;
function drawRadio() {
  const query = $('#radio input').value.trim(), key = chosen.radio;
  return fill($('#radio .out'), () => query.length > 1 ? call('radio.search', { query, by: 'name' }) : key === 'fav' ? call('radio.favorites')
    : key === 'country' || key === 'world' ? call('radio.top', { country: key === 'world' ? '' : home.country }) : call('radio.search', { query: key === 'electronic' ? 'electronic' : key, by: 'tag' }),
    l => l.length ? html`${l.map(stationRow)}` : key === 'fav' && !query ? empty(t('radio.no_favorites_title'), t('radio.no_favorites_text')) : empty(t('radio.none_title'), t('radio.none_text')));
}

// ===== Podcasts =====

const showCard = s => html`<button data-do="show" data-n="${ref(s.show)}">${art(s.show.artworkUrl, '', s.isNew && html`<b>${t('podcast.new')}</b>`)}<span class="two">${s.show.title}</span><span class="cut mist small" style="display:block">${s.show.author}</span></button>`;
function episodeNote(r, named) {
  const s = r.state, length = s?.duration || r.episode.durationSeconds;
  const left = s && !s.done && s.position > 0;
  return [named && r.show.title, day(r.episode.publishedUtc), length > 0 && (left ? t('podcast.left', minutes(length - s.position)) : minutes(length))].filter(Boolean).join(' · ');
}
function episodeRow(r, named) {
  const s = r.state, length = s?.duration || r.episode.durationSeconds, left = s && !s.done && s.position > 0 && length > 0;
  return html`<div class="row ${s?.done && 'done'} ${playing()?.id === r.episode.id && 'now'}" data-id="${r.episode.id}">
    <button class="t row" data-do="episode" data-n="${ref(r)}">${art(web(r.episode.artworkUrl) || r.show.artworkUrl)}<span class="t"><span class="two">${r.episode.title}</span><span class="cut mist small" style="display:block">${episodeNote(r, named)}</span>${left && html`<span class="bar" style="display:block"><i style="width:${Math.min(100, s.position / length * 100)}%"></i></span>`}</span></button>
    ${downloadButton(r)}</div>`;
}
const downloadButton = r => html`<button class="bt small" data-do="download" data-n="${ref(r)}" aria-label="${t(r.state?.progress != null ? 'podcast.download_cancel' : r.state?.file ? 'podcast.download_delete' : 'podcast.download')}">${r.state?.progress != null ? Math.round(r.state.progress * 100) + ' %' : icon(r.state?.file ? 'Trash' : 'Download')}</button>`;

function drawPodcasts() {
  const query = $('#podcasts input').value.trim(), key = chosen.pod;
  const see = html`<button class="btn" data-do="chip" data-group="pod" data-key="top">${t('podcast.see_top')}</button>`;
  if (query.length < 2 && (key === 'progress' || key === 'downloads'))
    return fill($('#podcasts .out'), () => call('podcast.' + key), l => l.length ? html`${l.map(r => episodeRow(r, true))}`
      : empty(t(`podcast.no_${key}_title`), t(key === 'downloads' ? 'phone.no_downloads' : 'podcast.no_progress_text'), see));
  return fill($('#podcasts .out'), () => query.length > 1 ? call('podcast.search', { query }) : key === 'mine' ? call('podcast.mine') : call('podcast.top', { genre: key === 'top' ? 0 : +key.slice(1) }),
    l => l.length ? html`<div class="grid">${l.map(showCard)}</div>` : key === 'mine' && !query ? empty(t('podcast.no_mine_title'), t('podcast.no_mine_text'), see) : empty(t('podcast.none_title'), t('podcast.none_text')));
}
function openShow(s) {
  const el = openSheet(html`${topBar()}<div class="out"></div>`);
  fill($('.out', el), () => call('podcast.show', { show: s, from: 0 }), p => {
    const next = p.episodes.length < p.count;
    return html`<div class="hero">${art(p.show.artworkUrl)}<div style="min-width:0"><h2>${p.show.title}</h2><p class="mist small">${p.show.author}</p><p class="mist small">${t('podcast.count', p.count.toLocaleString(lang))}</p></div></div>
      <button class="btn slim ${!p.followed && 'go'}" data-do="follow" data-on="${!p.followed}" data-n="${ref(p.show)}">${t(p.followed ? 'podcast.followed' : 'podcast.follow')}</button>
      <p class="mist small two" style="margin:14px 0 8px">${p.show.description}</p><div class="eps">${p.episodes.map(e => episodeRow({ ...e, show: p.show }))}</div>
      ${next && html`<button class="btn" style="width:100%;margin-top:12px" data-do="more" data-n="${ref(p.show)}">${t('phone.more')}</button>`}`;
  });
}

// ===== What plays: natively (state), or a whole song in YouTube's player (song) =====

let state = { kind: 'none' }, stateAt = 0, song = null, yt = null, ytReady = null, aboutOpen = false, about = null;
const playing = () => song?.track ?? state.track;
const isOn = () => song ? song.on : state.playing;
const position = () => song ? song.at : state.kind === 'none' ? 0 : state.position + (state.playing && !state.waiting ? (performance.now() - stateAt) / 1000 * state.speed : 0);
const duration = () => song ? song.length : state.duration || (state.kind === 'music' ? state.track?.durationMs / 1000 || 0 : 0);

function loadYouTube() {
  return ytReady ??= new Promise((ok, no) => {
    const s = document.createElement('script');
    s.src = 'https://www.youtube.com/iframe_api';
    s.onerror = () => { ytReady = null; s.remove(); no(new Error(t('player.offline'))); };
    window.onYouTubeIframeAPIReady = () => {
      yt = new YT.Player('yt', {
        width: '100%', height: '100%',
        playerVars: { autoplay: 1, playsinline: 1, rel: 0, fs: 0, iv_load_policy: 3, origin: location.origin },
        events: {
          onReady: ok,
          onStateChange: e => {
            if (!song) return;
            if (e.data === 0) { nextSong(1, true); return; }
            song.on = e.data === 1 || e.data === 3;
            song.wait = e.data === 3 || e.data === -1;
            call('device.screen', { on: song.on });
            drawKeys();
          },
          onError: () => { if (song) { song.pick++; startVideo(); } }, // not allowed outside YouTube: the next one
        },
      });
    };
    document.head.append(s);
  });
}
/** Watching the artist's clip, or listening to the song alone: stays so from song to song. */
let wantClip = localStorage.clip === '1';
const video = () => song?.videos[song.pick];
/** What plays is not the song alone, and does not last as long as it. */
const ownTiming = () => { const v = video(), real = song && (song.track.durationMs / 1000 || song.videos.find(x => x.kind === 'song')?.seconds); return !!v && v.kind !== 'song' && real > 0 && song.length > 0 && Math.abs(song.length - real) > 4; };

// ponytail: a list that mixes both kinds goes on natively with its free songs only.
async function playAny(track, list, follows) {
  if (!whole(track)) return playSong(track, list, follows);
  stopSong();
  const free = list.filter(whole);
  // Around this one: a phone may hold thousands of songs.
  const at = Math.max(0, free.findIndex(x => x.id === track.id)), from = Math.max(0, at - 50);
  await startNative('play.music', { list: free.slice(from, from + 500), at: at - from });
  openPlayer(true);
}
/** The last song without a video, and why: for "The whole song". */
let missed = null, skipped = 0;
async function playSong(track, list, follows) {
  if (state.kind !== 'none') await call('player.close');
  const mine = song = { track, list: [...list], ends: list.ends, follows, videos: [], pick: 0, on: true, wait: true, at: 0, length: (track.durationMs ?? 0) / 1000 };
  if (yt?.stopVideo) yt.stopVideo();
  openPlayer(true);
  drawPlaying();
  try {
    let [videos] = await Promise.all([call(wantClip ? 'video.clips' : 'video', { track }), loadYouTube()]);
    if (song !== mine) return;
    if (wantClip && !videos.length) { toast(t('player.no_clip')); videos = await call('video', { track }); }
    if (song !== mine) return;
    song.videos = videos;
    startVideo();
  } catch (e) { if (song === mine) startPreview(e.message); }
}
function startVideo() {
  const v = song.videos[song.pick];
  if (!v) { otherVideos(); return; }
  skipped = 0;
  $('#video').hidden = false;
  yt.unMute();
  yt.setVolume(100);
  yt.loadVideoById(v.id);
  drawPlaying();
}
/** No video for the song: its 30 seconds, when there are any. */
function startPreview(why) {
  const { track, list, follows } = song;
  // In the middle of a list, the next song rather than 30 seconds and silence.
  if (follows && skipped < 3 && list.at(-1).id !== track.id) { skipped++; toast(t('phone.skipped', track.title)); nextSong(1, true); return; }
  missed = { track, list };
  skipped = 0;
  stopSong();
  if (web(track.previewUrl)) { toast(why || t('phone.no_video')); startNative('play.preview', { track }); }
  else { openPlayer(false); drawPlaying(); openWhole(); toast(why || t('phone.nothing')); }
}
/** None of the audio versions may play here: the clips, before giving up. */
async function otherVideos() {
  const mine = song;
  if (mine.lastTry) return startPreview();
  mine.lastTry = true;
  const more = mine.videos.length ? (await call('video.clips', { track: mine.track }).catch(() => [])).filter(c => mine.videos.every(x => x.id !== c.id)) : [];
  if (song !== mine) return;
  mine.videos.push(...more);
  startVideo();
}
/** Why only 30 seconds, and what can be done about it. */
function openWhole() {
  const { track } = playing() ? { track: playing() } : missed;
  const el = openSheet(html`${topBar()}<h1>${t('phone.whole')}</h1><p class="mist" style="margin:8px 0 20px">${t('phone.whole_text')}</p>
    <div class="acts"><button class="btn go" data-do="again">${icon('ClockCounterClockwise')}${t('radio.map_retry')}</button><button class="btn" data-do="link" data-url="https://www.youtube.com/results?search_query=${encodeURIComponent(track.artist + ' ' + track.title)}">${icon('YoutubeLogo')}YouTube</button></div>
    <h2>${t('phone.key')}</h2><p class="mist small">${t('phone.key_text')}</p><form class="find" style="margin-top:12px"><input autocomplete="off" spellcheck="false" maxlength="60" placeholder="AIza…" aria-label="${t('phone.key')}"><button class="link">${t('phone.save')}</button></form>
    <div class="acts"><button class="btn slim" data-do="link" data-url="https://console.cloud.google.com/apis/library/youtube.googleapis.com">${t('phone.key_get')}</button></div>
    <h2>${t('phone.report')}</h2><p class="mist small">${t('phone.report_text')}</p><div class="acts"><button class="btn slim" data-do="report">${icon('ShareNetwork')}${t('phone.report_send')}</button></div>`);
  $('form', el).onsubmit = async e => { e.preventDefault(); toast(t(await call('youtube.key', { key: $('input', el).value }) ? 'phone.key_saved' : 'player.bad_key')); };
}
/** Starts something natively, and knows it at once: its event may come later. */
async function startNative(what, a) { await call(what, a); on.player(await call('player.state')); }
function stopSong() {
  if (!song) return;
  song = null;
  if (yt?.stopVideo) yt.stopVideo();
  $('#video').hidden = true;
  call('device.screen', { on: false });
}
function nextSong(by, ended) {
  const i = song.list.findIndex(x => x.id === song.track.id) + by, next = song.list[i];
  if (next) playAny(next, Object.assign([...song.list], { ends: song.ends }), ended);
  else if (ended) goOn();
}
/** The list is over: songs in the same style, of close artists, the lesser known ones included. */
async function goOn() {
  const was = song;
  const more = was.ends ? [] : await call('similar', { track: was.track, known: was.list }).catch(() => []);
  if (song !== was) return;
  if (!more.length) { stopSong(); openPlayer(false); drawPlaying(); return; }
  toast(t('phone.alike_on'));
  playSong(more[0], [...was.list, ...more]);
}

function toggle() {
  if (!song) { call('player.toggle'); return; }
  if (song.on) yt?.pauseVideo?.(); else yt?.playVideo?.();
}
function seekTo(s) {
  if (song) { song.at = s; yt?.seekTo?.(s, true); } else { state.position = s; stateAt = performance.now(); call('player.seek', { to: s }); }
}
function closePlayer() { if (song) stopSong(); else call('player.close'); openPlayer(false); drawPlaying(); }

function openPlayer(open) {
  if ($('#player').hidden === !open) return;
  $('#player').hidden = !open;
  if (!open && $('#player').classList.contains('karaoke')) act.full();
  drawPlaying();
}

/** Draws the small bar and the big player again: when what plays changes, or the big player opens. */
function drawPlaying() {
  const track = playing(), mini = $('#mini'), big = $('#player');
  document.body.style.setProperty('--bottom', track ? 'calc(var(--tabs) + var(--mini))' : 'var(--tabs)');
  for (const r of document.querySelectorAll('.row[data-id]')) r.classList.toggle('now', r.dataset.id === track?.id);
  mini.hidden = !track;
  if (!track) { big.hidden = true; big.innerHTML = ''; $('#video').hidden = true; return; }
  mini.innerHTML = html`<span class="line"><i></i></span><button class="open" data-do="expand" aria-label="${t('player.expand')}">${art(song ? '' : track.albumArtUrl, song ? 'wide' : '')}<span class="t" style="min-width:0"><span class="cut" style="display:block">${track.title}</span><span class="cut mist small" style="display:block">${track.artist}</span></span></button><button class="bt key" data-do="toggle"></button><button class="bt" data-do="stop" aria-label="${t('player.close')}">${icon('X')}</button>`;
  if (!big.hidden) drawBig(track, big);
  drawKeys();
  placeVideo();
}

function drawBig(track, big) {
  const podcast = state.kind === 'podcast' && !song, radio = state.kind === 'radio' && !song;
  const head = html`<div class="glow" style="${web(track.albumArtUrl) && `background-image:url("${encodeURI(track.albumArtUrl)}")`}"></div><div class="bar-top"><button class="bt" data-do="collapse" aria-label="${t('player.collapse')}">${icon('CaretDown')}</button><span class="mist small">${podcast ? '' : radio ? t('phone.live') : song ? t('phone.screen') : state.kind === 'music' ? t('phone.screen_off') : t('player.source_preview')}</span><button class="bt" data-do="stop" aria-label="${t('player.close')}">${icon('X')}</button></div>`;
  const seek = radio ? '' : html`<div class="seek"><input type="range" min="0" max="1000" value="0" aria-label="${t('player.seek')}"><div><span class="at">0:00</span><span class="len"></span></div></div>`;
  const picture = html`<div class="stage">${web(track.albumArtUrl) ? html`<img src="${track.albumArtUrl}" alt="" data-art>` : html`<span class="art">${icon(radio ? 'Radio' : 'Waveform')}</span>`}</div>`;
  if (podcast) {
    const r = { show: state.show, episode: state.episode, state: null };
    big.innerHTML = html`${head}${picture}<div class="about"></div><button class="link" data-do="about" hidden></button>
      <div class="who"><div><h2 class="two">${track.title}</h2><button class="show cut" data-do="show-now">${state.show.title}</button><p class="mist small">${episodeNote(r)}</p></div></div>${seek}
      <div class="keys"><button class="bt" data-do="speed" aria-label="${t('podcast.speed')}">${String(state.speed).replace('.', lang === 'en' ? '.' : ',')}×</button><button class="bt" data-do="skip" data-by="-15" aria-label="${t('podcast.back', 15)}">−15 s</button><button class="bt main key" data-do="toggle"></button><button class="bt" data-do="skip" data-by="30" aria-label="${t('podcast.forward', 30)}">+30 s</button><button class="bt" data-do="done" aria-label="${t('podcast.done')}">${icon('Check')}</button></div>`;
    drawAbout();
  } else {
    const more = song || state.kind === 'music', lyrics = song || state.kind === 'music';
    big.innerHTML = html`${head}${song ? html`<div class="slot"></div>` : picture}
      <div class="who"><div><h2 class="two">${track.title}</h2><button class="show cut mist" data-do="artist-now">${track.artist}</button></div>${state.kind === 'preview' && !song && html`<button class="btn slim" data-do="whole">${t('phone.whole')}</button>`}${!radio && html`<button class="bt" data-do="like" data-n="${ref(track)}"></button>`}</div>
      <div class="tools">${song && html`<span class="switch"><button data-do="clip" data-on="" aria-pressed="${!wantClip}">${t('player.listen')}</button><button data-do="clip" data-on="1" aria-pressed="${wantClip}">${t('player.watch')}</button></span>`}${song && song.videos.length > 1 && html`<button class="link small" data-do="other-video">${t('phone.other_version')}</button>`}<span style="flex:1"></span>${!song && !radio && keepButton(track)}<button class="bt sleep ${sleepAt > Date.now() && 'on'}" data-do="open-sleep" aria-label="${t('phone.sleep')}">${icon('Moon')}</button>${lyrics && html`<button class="bt" data-do="full" aria-label="${t('karaoke.title')}">${icon('Microphone')}</button>`}</div>
      ${radio ? '' : html`<p class="hint small">${t('phone.tap_line')}</p><div class="lyr"></div>`}
      ${lyrics && html`<div class="shifts"><button class="bt" data-do="nudge" data-by="-0.5" aria-label="${t('lyrics.earlier')}">−</button><button class="shift small mist" data-do="nudge" data-by="0">${shiftText(0)}</button><button class="bt" data-do="nudge" data-by="0.5" aria-label="${t('lyrics.later')}">+</button></div>`}${seek}
      <div class="keys" style="justify-content:center;gap:24px">${more && html`<button class="bt" data-do="previous" aria-label="${t('player.previous')}">${icon('SkipBackFill')}</button>`}<button class="bt main key" data-do="toggle"></button>${more && html`<button class="bt" data-do="next" aria-label="${t('player.next')}">${icon('SkipForwardFill')}</button>`}</div>`;
    if (!radio) { drawHeart(big, track); drawLyrics($('.lyr', big), track, () => song ? song.at : state.kind === 'music' ? position() : null, seekTo).then(() => { const l = $('#player .lyr')?.l; if (l && lyrics) $('#player .shift').textContent = shiftText(ownTiming() ? l.clipOffset : l.offset); }); }
  }
  const bar = $('.seek input', big);
  if (bar) {
    bar.oninput = () => { bar.held = true; $('.at', big).textContent = clock(bar.value / 1000 * duration()); bar.style.setProperty('--p', bar.value / 10 + '%'); };
    bar.onchange = () => { bar.held = false; if (duration() > 0) seekTo(bar.value / 1000 * duration()); };
  }
  step();
}

/** What the episode is about, right under its picture: the gist, or everything with its links and chapters. */
async function drawAbout() {
  const id = state.episode.id;
  if (about?.id !== id) {
    aboutOpen = false;
    const got = await call('podcast.about', { text: state.episode.description });
    if (state.episode?.id !== id) return;
    about = { id, ...got };
  }
  const el = $('#player .about'), more = $('#player .link');
  if (!el) return;
  el.classList.toggle('open', aboutOpen);
  el.innerHTML = aboutOpen ? html`${about.parts.map(p => p.url ? html`<a data-do="link" data-url="${p.url}">${p.text}</a>` : p.seconds != null ? html`<a data-do="chapter" data-s="${p.seconds}">${p.text}</a>` : html`${p.text}`)}` : html`${about.summary}`;
  const cut = el.scrollHeight > el.clientHeight + 2;
  el.classList.toggle('whole', !cut);
  more.hidden = !aboutOpen && !cut && about.summary.length >= state.episode.description.length;
  more.textContent = t(aboutOpen ? 'podcast.less' : 'podcast.more');
}

function drawKeys() {
  const wait = song ? song.wait : state.waiting;
  for (const b of document.querySelectorAll('.key')) {
    b.innerHTML = icon(isOn() ? 'PauseFill' : 'PlayFill');
    b.classList.toggle('wait', !!wait && isOn());
    b.setAttribute('aria-label', t('player.play_pause'));
  }
}
/** YouTube's player lies over its place in the bar or in the big player: moving it in the page would restart it. */
function placeVideo() {
  if (!song) return;
  const open = !$('#player').hidden, slot = $(open ? '#player .slot' : '#mini .art'), v = $('#video');
  if (!slot) return;
  let { left, top, width, height } = slot.getBoundingClientRect();
  if (open && width / height > 16 / 9) { left += (width - height * 16 / 9) / 2; width = height * 16 / 9; }
  v.classList.toggle('small', !open);
  Object.assign(v.style, { left: left + 'px', top: top + 'px', width: width + 'px', height: height + 'px' });
}

function step() {
  placeVideo(); // the page may still have been settling when the phone was turned
  if (song?.on && yt?.getCurrentTime) {
    song.at = yt.getCurrentTime() || 0;
    song.length = yt.getDuration() || song.length;
    // Not a clip asked for, and much longer than the song: the next one found, if there is one.
    if (!wantClip && song.at > 0 && ownTiming() && song.length > song.track.durationMs / 1000 + 25 && song.videos[song.pick + 1]) { song.pick++; startVideo(); }
  }
  if (song?.on && sleepAt) {
    const left = (sleepAt - Date.now()) / 1000;
    if (left < 20) yt?.setVolume?.(Math.max(0, left * 5));
    if (left <= 0) { yt.pauseVideo(); call('player.sleep', { minutes: 0 }); }
  }
  if (playing()) {
    const at = position(), length = duration(), p = length > 0 ? Math.min(100, at / length * 100) : 0;
    const line = $('#mini .line i');
    if (line) line.style.width = p + '%';
    const bar = $('#player .seek input');
    if (bar && !bar.held) {
      bar.value = p * 10;
      bar.style.setProperty('--p', p + '%');
      $('#player .at').textContent = clock(at);
      $('#player .len').textContent = length > 0 ? clock(length) : '';
    }
  }
  for (const l of document.querySelectorAll('.lyr')) l.step?.();
}
setInterval(step, 250);
addEventListener('resize', placeVideo);

// ===== Clicks =====

const act = {
  tab: b => openTab(b.dataset.tab),
  back: goBack,
  listen,
  song: (b, track) => openTrack(track),
  play: (b, o) => playAny(o.track, o.list),
  shuffle(b, l) { const list = Object.assign([...l], { ends: l.ends }); for (let i = list.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [list[i], list[j]] = [list[j], list[i]]; } return playAny(list[0], list); },
  artist: (b, name) => { openPlayer(false); openArtist(name); },
  'artist-now': () => { const name = playing().artist; openPlayer(false); openArtist(name); },
  album: (b, a) => openAlbum(a),
  'my-list': (b, p) => openMine(p),
  'popular-list': (b, p) => openList({ title: p.title, line: 'Deezer', picture: p.pictureUrl, work: () => call('playlist.tracks', { id: p.id }) }),
  'new-list': () => openAdd([]),
  'add-to': (b, track) => openAdd([track]),
  async add(b, { p, tracks }) { let some = false; for (const track of tracks) some = await call('playlist.add', { id: p.id, track }) || some; closeSheet(); listsChanged(t(some ? 'phone.added' : 'phone.already', p.name)); },
  async unlist(b, { p, i }) { await call('playlist.remove', { id: p.id, at: i }); p.tracks.splice(i, 1); closeSheet(); openMine(p); drawHome(); if (tab === 'library') drawLibrary(); },
  async 'delete-list'(b, p) { if (!b.sure) { b.sure = true; b.textContent = t('phone.delete_playlist_ask'); return; } await call('playlist.delete', { id: p.id }); closeSheet(); listsChanged(t('phone.deleted', p.name)); },
  async alike(b, track) { const more = await call('similar', { track, known: [track] }); if (!more.length) { toast(t('home.no_result')); return; } closeSheet(); return playSong(more[0], more); },
  keep: (b, track) => call('download', { track }).then(() => { if (tab === 'library' && chosen.lib === 'kept') drawLibrary(); }),
  async 'keep-all'(b, l) { b.disabled = true; for (const track of l) if (!kept.get(track.id)) await call('download', { track }).catch(e => toast(e.message)); b.disabled = false; },
  'see-free'() { openTab('search'); act.chip($('#search [data-key=free]')); },
  whole: () => { openPlayer(false); openWhole(); },
  again() { closeSheet(); if (missed) return playSong(missed.track, missed.list); },
  report: () => call('report'),
  commute: openCommute,
  'open-sleep': openSleep,
  async sleep(b) { const m = +b.dataset.m; await call('player.sleep', { minutes: m }); on.player(await call('player.state')); yt?.setVolume?.(100); closeSheet(); toast(m ? t('phone.sleep_on', m) : t('phone.sleep_off_done')); },
  clip(b) { const want = !!b.dataset.on; if (want === wantClip) return; wantClip = want; localStorage.clip = want ? '1' : ''; if (song) playSong(song.track, song.list); },
  full() { const full = $('#player').classList.toggle('karaoke'); call('device.full', { on: full }); if (!song) call('device.screen', { on: full }); placeVideo(); },
  nudge: b => nudge(+b.dataset.by),
  link: b => call('device.open', { url: b.dataset.url }),
  share: (b, track) => call('device.share', { text: `${track.title} - ${track.artist}` + (track.externalLinks?.[0] ? '\n' + track.externalLinks[0].url : '') }),
  async like(b, track) {
    const kept = await call('like', { track, on: !track.isFavorite });
    track.isFavorite = !track.isFavorite;
    track.id = kept?.id ?? track.id;
    drawHeart(b.parentElement, track);
    if (tab === 'library') drawLibrary();
  },
  async delete(b, track) {
    if (!b.sure) { b.sure = true; b.textContent = t('phone.delete_ask'); return; }
    await call('delete', { id: track.id });
    closeSheet();
    show[tab]();
    drawRecent();
  },
  chip(b) {
    const { group, key } = b.dataset;
    chosen[group] = key;
    const el = $({ lib: '#library', radio: '#radio', pod: '#podcasts', find: '#search' }[group]);
    for (const c of el.querySelectorAll('.chip')) c.setAttribute('aria-pressed', c.dataset.key === key);
    el.querySelector('.chip[aria-pressed=true]')?.scrollIntoView({ inline: 'center', block: 'nearest', behavior: 'smooth' });
    if (group !== 'lib' && group !== 'find') $('input', el).value = '';
    ({ find: drawSearch, lib: drawLibrary, radio: drawRadio, pod: drawPodcasts })[group]();
  },
  import() { toast(t('phone.import_text')); call('device.pick'); },
  station(b, station) { stopSong(); return startNative('play.radio', { station }); },
  async 'station-like'(b, r) {
    r.liked = !r.liked;
    await call('radio.like', { station: r.station, on: r.liked });
    b.classList.toggle('on', r.liked);
    b.setAttribute('aria-pressed', r.liked);
    b.innerHTML = icon(r.liked ? 'HeartFill' : 'Heart');
  },
  show: (b, s) => openShow(s),
  'show-now'() { const s = state.show; openPlayer(false); openShow(s); },
  async follow(b, s) { await call('podcast.follow', { show: s, on: b.dataset.on === 'true' }); const on = b.dataset.on === 'true'; b.dataset.on = !on; b.textContent = t(on ? 'podcast.followed' : 'podcast.follow'); b.classList.toggle('go', !on); },
  async more(b, s) {
    const list = $('.eps', b.parentElement);
    b.disabled = true;
    const p = await call('podcast.show', { show: s, from: list.children.length });
    list.insertAdjacentHTML('beforeend', html`${p.episodes.map(e => episodeRow({ ...e, show: s }))}`);
    b.disabled = false;
    b.hidden = list.children.length >= p.count;
  },
  async episode(b, r) {
    if (playing()?.id !== r.episode.id) { stopSong(); await startNative('play.episode', { show: r.show, episode: r.episode }); }
    openPlayer(true);
  },
  download: (b, r) => call('podcast.download', { show: r.show, episode: r.episode }),
  expand: () => openPlayer(true),
  collapse: () => openPlayer(false),
  toggle,
  stop: closePlayer,
  skip: b => call('player.skip', { by: +b.dataset.by }),
  speed() { const l = home.speeds; call('player.speed', { speed: l[(l.indexOf(state.speed) + 1) % l.length] }); },
  async done() { const { show: s, episode } = state; await call('player.close'); call('podcast.done', { show: s, episode, on: true }); openPlayer(false); },
  about() { aboutOpen = !aboutOpen; drawAbout(); },
  chapter: b => seekTo(+b.dataset.s),
  next: () => song ? nextSong(1, true) : call('player.next', { by: 1 }),
  previous: () => !song ? call('player.next', { by: -1 }) : song.at > 5 ? seekTo(0) : nextSong(-1),
  'other-video'() { song.pick = (song.pick + 1) % song.videos.length; call('video.choose', { track: song.track, id: song.videos[song.pick].id }); startVideo(); },
};
document.addEventListener('click', async e => {
  const b = e.target.closest('[data-do]');
  if (!b) return;
  try { await act[b.dataset.do](b, 'n' in b.dataset ? things[b.dataset.n] : undefined); } catch (err) { toast(err.message); }
});

// ===== What the phone says =====

const on = {
  player(s) {
    const same = s.track?.id === state.track?.id && s.speed === state.speed && s.kind === state.kind;
    if (s.failed && !state.failed) toast(t(s.kind === 'radio' ? 'radio.unavailable' : s.kind === 'podcast' ? 'podcast.unavailable' : 'detail.preview_unavailable'));
    state = s;
    stateAt = performance.now();
    sleepAt = s.sleep > 0 ? Date.now() + s.sleep * 1000 : 0;
    $('#player .sleep')?.classList.toggle('on', sleepAt > 0);
    if (song) return;
    if (same) drawKeys(); else drawPlaying();
    step();
  },
  /** An episode was started, stopped, finished or is coming down: its rows follow. */
  episode({ id, state: s }) {
    for (const row of document.querySelectorAll(`.row[data-id="${CSS.escape(id)}"]`)) {
      const r = things[$('[data-do=episode]', row)?.dataset.n];
      if (!r) continue;
      r.state = s;
      row.outerHTML = episodeRow(r, !row.closest('.eps'));
    }
  },
  shows(n) { newShows = n; drawTabs(); if (tab === 'podcasts' && chosen.pod === 'mine' && !sheets.length) drawPodcasts(); },
  listening({ searching, level }) {
    if (!hearing) return;
    $('#listen .title').textContent = t(searching ? 'home.searching' : 'home.listening');
    $('.shazam').style.setProperty('--s', 1.08 + Math.min(1, Math.sqrt(level) * 1.6) * 0.42);
  },
  back: goBack,
  /** A free song comes down, is there or is gone. */
  download({ id, state: s }) {
    if (s) kept.set(id, s); else kept.delete(id);
    for (const b of document.querySelectorAll(`[data-keep="${CSS.escape(id)}"]`)) { b.innerHTML = keepIcon(id); b.classList.toggle('on', !!s?.file); }
  },
  /** A widget asked for it. */
  go(what) { if (what === 'listen') { openPlayer(false); openTab('listen'); if (!hearing) listen(); } else if (show[what]) openTab(what); },
  paused() { if (song?.on) yt?.pauseVideo?.(); },
  imported(text) { toast(text); show[tab](); drawRecent(); },
};

async function start() {
  home = await call('start');
  ({ texts, language: lang, newShows } = home);
  document.documentElement.lang = lang;
  drawListen();
  drawTabs();
  for (const d of await call('downloads')) kept.set(d.track.id, { file: true });
  drawHome();
  on.player(await call('player.state'));
  drawPlaying();
  // Podcasts followed, and songs heard while offline.
  const catchUp = async () => { call('podcast.check').catch(() => { }); const l = await call('pending').catch(() => []); if (l.length) drawRecent(); };
  catchUp();
  if (home.go) on.go(home.go);
  setInterval(catchUp, 3 * 3600e3);
}

if (DEV) {
  start();
  (async () => { while (true) try { receive(await (await fetch('/events')).text()); } catch { await new Promise(r => setTimeout(r, 2000)); } })();
} else {
  // The app hands over the only way to talk to it. No other site can: YouTube's frame has an origin, the app has none.
  addEventListener('message', e => {
    if (e.data !== 'kelzik' || !e.ports.length || /^http/.test(e.origin)) return;
    const first = !port;
    port = e.ports[0];
    port.onmessage = m => receive(m.data);
    if (first) start();
  });
}
