// The world map of the radios. MapLibre draws OpenStreetMap's data (vector tiles of openfreemap.org) on the
// graphics card; Shazim (MapView.cs) sends the places and hears about the clicks. Nothing about the user is sent.
import { Map, Marker, AttributionControl, setWorkerUrl } from './maplibre-gl.mjs';
setWorkerUrl(new URL('./maplibre-gl-worker.mjs', location.href).href);

const TILES = 'https://tiles.openfreemap.org';
const $ = id => document.getElementById(id);
const post = o => window.chrome.webview.postMessage(JSON.stringify(o));
const EMPTY = { type: 'FeatureCollection', features: [] };
let logged = 0, map, texts = {}, lang = 'en', light = false, places = [], countries = {}, marks = { fav: [], cur: -1, sel: -1 }, live = null, ready = false, view = null;

const DARK = {
  land: '#262d38', water: '#12304d', waterLine: '#1a4066', wood: '#1f4030', grass: '#2a4132', sand: '#4a4433', ice: '#5b6875', town: '#303747', park: '#214531',
  building: '#2e3543', border: '#8b93a8', state: '#4c566b', road: '#3b4456', major: '#566178', motorway: '#7d6a4c', casing: '#181d27', rail: '#444d5f',
  text: '#e9edf6', soft: '#a9b3c7', sea: '#7fa9d6', halo: '#10151e', relief: { 'raster-brightness-max': 0.6, 'raster-saturation': 0.25, 'raster-contrast': 0.1 },
};
const LIGHT = {
  land: '#f3efe6', water: '#a9d3ec', waterLine: '#92c3e2', wood: '#c4deb4', grass: '#d9e9c8', sand: '#f2e6c4', ice: '#fbfdff', town: '#eae5db', park: '#c9e4b9',
  building: '#dcd5c8', border: '#7a7488', state: '#b4adba', road: '#ffffff', major: '#fbe3a6', motorway: '#f5bd77', casing: '#d5cbb9', rail: '#bdb7b0',
  text: '#262335', soft: '#5d586e', sea: '#3d77a3', halo: '#ffffff', relief: { 'raster-brightness-max': 1, 'raster-saturation': 0, 'raster-contrast': 0 },
};

/** An expression that grows with the zoom: zoom(4, 1, 10, 8). */
const zoom = (...stops) => ['interpolate', ['exponential', 1.4], ['zoom'], ...stops];
const is = (...classes) => ['match', ['get', 'class'], classes, true, false];

function style() {
  const c = light ? LIGHT : DARK;
  const name = ['coalesce', ['get', 'name:' + lang], ['get', 'name:latin'], ['get', 'name']];
  const omt = (id, type, layer, rest) => ({ id, type, source: 'osm', 'source-layer': layer, ...rest });
  const fill = (id, layer, filter, color, more = {}) => omt(id, 'fill', layer, { ...(filter && { filter }), paint: { 'fill-color': color, ...more } });
  const road = (id, classes, color, width, minzoom) => omt(id, 'line', 'transportation', {
    minzoom, filter: ['all', is(...classes), ['==', ['geometry-type'], 'LineString']],
    layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': color, 'line-width': width },
  });
  const label = (id, layer, filter, size, more = {}, paint = {}) => omt(id, 'symbol', layer, {
    ...(filter && { filter }), ...more.at,
    layout: { 'text-field': name, 'text-font': [more.font || 'Noto Sans Regular'], 'text-size': size, 'text-max-width': 8, ...more.layout },
    paint: { 'text-color': c.text, 'text-halo-color': c.halo, 'text-halo-width': 1.4, 'text-halo-blur': 0.4, ...paint },
  });
  const count = ['min', 22, ['sqrt', ['get', 'n']]];
  const mark = r => ['match', ['get', 'k'], 'sel', r + 2, r];
  const radius = (a, b) => ['+', a, ['*', b, count]];

  return {
    version: 8,
    glyphs: TILES + '/fonts/{fontstack}/{range}.pbf',
    state: { accent: { default: '#ff4f7e' }, wave: { default: '#4fd8e8' } },
    sky: { 'atmosphere-blend': ['interpolate', ['linear'], ['zoom'], 0, light ? 0.5 : 0.8, 5, 0.6, 7, 0] },
    sources: {
      osm: { type: 'vector', url: TILES + '/planet' },
      relief: { type: 'raster', tiles: [TILES + '/natural_earth/ne2sr/{z}/{x}/{y}.png'], tileSize: 256, maxzoom: 6 },
      places: { type: 'geojson', data: placesData() },
      marks: { type: 'geojson', data: marksData() },
    },
    layers: [
      { id: 'land', type: 'background', paint: { 'background-color': c.land } },
      { id: 'relief', type: 'raster', source: 'relief', maxzoom: 8, paint: { 'raster-opacity': ['interpolate', ['linear'], ['zoom'], 0, 0.75, 5, 0.6, 7.5, 0], 'raster-fade-duration': 150, ...c.relief } },
      fill('ice', 'landcover', is('ice'), c.ice, { 'fill-opacity': 0.7 }),
      fill('wood', 'landcover', is('wood'), c.wood, { 'fill-opacity': zoom(5, 0, 7, 0.7) }),
      fill('grass', 'landcover', is('grass', 'farmland', 'wetland'), c.grass, { 'fill-opacity': zoom(6, 0, 8, 0.6) }),
      fill('sand', 'landcover', is('sand'), c.sand, { 'fill-opacity': 0.6 }),
      fill('built', 'landuse', is('residential', 'suburb', 'neighbourhood', 'commercial', 'industrial', 'retail'), c.town, { 'fill-opacity': zoom(6, 0.4, 10, 0.9) }),
      fill('park', 'park', null, c.park, { 'fill-opacity': zoom(6, 0, 9, 0.55) }),
      omt('river', 'line', 'waterway', { minzoom: 5, paint: { 'line-color': c.waterLine, 'line-width': zoom(5, 0.4, 10, 1.2, 16, 6) } }),
      fill('water', 'water', ['!=', ['get', 'brunnel'], 'tunnel'], c.water),
      omt('airport', 'line', 'aeroway', { minzoom: 11, paint: { 'line-color': c.major, 'line-width': zoom(11, 0.6, 15, 9) } }),
      fill('building', 'building', null, c.building, { 'fill-opacity': zoom(13, 0, 14.5, 1) }),
      road('rail', ['rail', 'transit'], c.rail, zoom(9, 0.4, 15, 1.6), 9),
      road('path', ['path', 'track'], c.road, zoom(13, 0.4, 17, 2), 13.5),
      road('minor-edge', ['minor', 'service', 'tertiary'], c.casing, zoom(12, 0.8, 14, 3, 17, 14), 12),
      road('minor', ['minor', 'service', 'tertiary'], c.road, zoom(11, 0.3, 14, 2, 17, 11), 11),
      road('major-edge', ['primary', 'secondary', 'trunk'], c.casing, zoom(9, 1, 13, 4.5, 17, 18), 9),
      road('major', ['primary', 'secondary', 'trunk'], c.major, zoom(6, 0.3, 9, 0.7, 13, 3, 17, 14), 6),
      road('motorway-edge', ['motorway'], c.casing, zoom(6, 0.8, 9, 2.4, 13, 6, 17, 21), 6),
      road('motorway', ['motorway'], c.motorway, zoom(4.5, 0.2, 6, 0.6, 9, 1.4, 13, 4, 17, 17), 4.5),
      omt('state-border', 'line', 'boundary', { minzoom: 3, filter: ['all', ['==', ['get', 'admin_level'], 4], ['!=', ['get', 'maritime'], 1]], paint: { 'line-color': c.state, 'line-width': zoom(3, 0.4, 10, 1.4), 'line-dasharray': [3, 2] } }),
      omt('border', 'line', 'boundary', { filter: ['all', ['==', ['get', 'admin_level'], 2], ['!=', ['get', 'maritime'], 1]], layout: { 'line-join': 'round' }, paint: { 'line-color': c.border, 'line-opacity': 0.8, 'line-width': zoom(0, 0.5, 4, 1, 10, 2.4) } }),

      { id: 'places', type: 'circle', source: 'places', layout: { 'circle-sort-key': ['get', 'n'] }, paint: {
        'circle-radius': ['interpolate', ['exponential', 1.3], ['zoom'], 0, radius(0.8, 0.14), 3, radius(1.7, 0.3), 6, radius(3.4, 0.6), 10, radius(6, 0.9)],
        'circle-color': ['global-state', 'accent'], 'circle-opacity': zoom(0, 0.75, 6, 0.85),
        'circle-stroke-color': light ? '#fff' : '#0b0f16', 'circle-stroke-width': zoom(2, 0, 5, 1, 9, 1.6), 'circle-stroke-opacity': 0.8 } },
      { id: 'marks', type: 'circle', source: 'marks', paint: {
        'circle-radius': zoom(0, mark(4), 6, mark(8), 10, mark(11)),
        'circle-color': ['match', ['get', 'k'], 'sel', '#ffffff', ['global-state', 'wave']],
        'circle-opacity': ['match', ['get', 'k'], 'sel', 0.25, 0.9],
        'circle-stroke-color': ['match', ['get', 'k'], 'sel', light ? '#1a1730' : '#ffffff', '#ffffff'], 'circle-stroke-width': 2 } },

      label('road-name', 'transportation_name', null, zoom(13, 10, 17, 13), { at: { minzoom: 13 }, layout: { 'symbol-placement': 'line' } }, { 'text-color': c.soft }),
      label('sea', 'water_name', ['all', ['==', ['geometry-type'], 'Point'], is('ocean', 'sea', 'bay', 'gulf', 'strait', 'lake')], zoom(1, 11, 6, 15), { font: 'Noto Sans Italic', layout: { 'text-letter-spacing': 0.1 } }, { 'text-color': c.sea, 'text-halo-width': 0 }),
      label('sea-line', 'water_name', ['==', ['geometry-type'], 'LineString'], 12, { font: 'Noto Sans Italic', layout: { 'symbol-placement': 'line' } }, { 'text-color': c.sea, 'text-halo-width': 0 }),
      label('quarter', 'place', is('suburb', 'quarter', 'neighbourhood', 'hamlet', 'isolated_dwelling'), zoom(12, 10, 16, 14), { at: { minzoom: 12 } }, { 'text-color': c.soft }),
      label('village', 'place', is('village'), zoom(10, 10, 15, 16), { at: { minzoom: 10 } }, { 'text-color': c.soft }),
      label('town', 'place', is('town'), zoom(7, 10.5, 14, 20), { at: { minzoom: 7 } }),
      label('state', 'place', is('state', 'province'), zoom(5, 10, 8, 14), { at: { minzoom: 5, maxzoom: 9 }, layout: { 'text-letter-spacing': 0.12, 'text-transform': 'uppercase' } }, { 'text-color': c.soft }),
      label('city', 'place', is('city'), ['interpolate', ['linear'], ['zoom'], 3, 11, 7, ['interpolate', ['linear'], ['get', 'rank'], 1, 17, 10, 12.5], 12, 23],
        { at: { minzoom: 3, maxzoom: 15 }, layout: { 'symbol-sort-key': ['get', 'rank'] } }),
      label('country', 'place', is('country'), ['interpolate', ['linear'], ['zoom'], 1, ['match', ['get', 'rank'], 1, 11.5, 2, 10.5, 10], 5, ['match', ['get', 'rank'], 1, 22, 2, 18, 15]],
        { at: { minzoom: 1, maxzoom: 8 }, font: 'Noto Sans Bold', layout: { 'symbol-sort-key': ['get', 'rank'], 'text-max-width': 6, 'text-padding': 1, 'text-variable-anchor': ['center', 'top', 'bottom', 'left', 'right'], 'text-radial-offset': 0.4 } }, { 'text-halo-width': 1.7 }),
    ],
  };
}

const point = (i, props) => ({ type: 'Feature', geometry: { type: 'Point', coordinates: [places[i][0], places[i][1]] }, properties: props });
const placesData = () => ({ type: 'FeatureCollection', features: places.map((p, i) => point(i, { i, n: p[2] })) });
function marksData() {
  const list = marks.fav.map(i => point(i, { k: 'fav' }));
  if (marks.sel >= 0) list.push(point(marks.sel, { k: 'sel' }));
  return list.length ? { type: 'FeatureCollection', features: list } : EMPTY;
}

function showMarks() {
  map.getSource('marks')?.setData(marksData());
  live?.remove(); live = null;
  if (marks.cur >= 0) {
    const el = document.createElement('div'); el.className = 'live';
    live = new Marker({ element: el }).setLngLat(places[marks.cur].slice(0, 2)).addTo(map);
  }
}

/** The place under the pointer: the nearest within a few pixels, so small dots are easy to catch. */
function at(p) {
  let best = -1, distance = 1e9;
  if (!map.getLayer('places')) return best;
  for (const f of map.queryRenderedFeatures([[p.x - 9, p.y - 9], [p.x + 9, p.y + 9]], { layers: ['places'] })) {
    const q = map.project(near(f, p));
    const d = Math.hypot(q.x - p.x, q.y - p.y) - Math.min(6, Math.sqrt(f.properties.n));
    if (d < distance) { distance = d; best = f.properties.i; }
  }
  return best;
}
/** The copy of the place that is on the same turn of the world as the pointer. */
function near(f, p) {
  const [lon, lat] = f.geometry.coordinates;
  return [lon + Math.round((map.unproject(p).lng - lon) / 360) * 360, lat];
}

function tip(i, p) {
  const t = $('tip');
  if (i < 0) { t.hidden = true; return; }
  const [, , n, title, code] = places[i], country = countries[code] || '';
  const b = document.createElement('b'), s = document.createElement('span');
  b.textContent = title;
  s.textContent = (country && country !== title ? country + ' · ' : '') + (n === 1 ? texts.one : texts.many).replace('{0}', n.toLocaleString(lang));
  t.replaceChildren(b, s);
  t.hidden = false;
  const x = Math.min(p.x + 14, innerWidth - t.offsetWidth - 8), y = p.y + 18 + t.offsetHeight > innerHeight ? p.y - t.offsetHeight - 12 : p.y + 18;
  t.style.transform = `translate(${x}px,${y}px)`;
}

function setGlobe(on, move) {
  map.setProjection({ type: on ? 'globe' : 'mercator' });
  map.setMinZoom(on ? 0 : 0.8);
  $('globe').setAttribute('aria-pressed', on);
  localStorage.setItem('globe', on ? '1' : '');
  if (on && move && map.getZoom() > 4) map.easeTo({ zoom: 2.2, duration: 900 }); // closer, a globe looks flat
}

function theme(m) {
  for (const [k, v] of Object.entries(m.colors)) document.documentElement.style.setProperty('--' + k, v);
  if (map && ready) { map.setGlobalStateProperty('accent', m.colors.accent); map.setGlobalStateProperty('wave', m.colors.wave); }
}

function create() {
  try {
    map = new Map({
      container: 'map', style: style(), center: [10, 30], zoom: 1.4, minZoom: 0.8, maxZoom: 17,
      attributionControl: false, dragRotate: false, pitchWithRotate: false, touchPitch: false, fadeDuration: 180, refreshExpiredTiles: false,
    });
  } catch (e) { post({ t: 'failed', m: String(e) }); return; }
  window.map = map; // for DevSnapshot
  map.touchZoomRotate.disableRotation();
  map.keyboard.disableRotation();
  map.scrollZoom.setWheelZoomRate(1 / 220);
  map.addControl(new AttributionControl({ compact: false, customAttribution: texts.credit }));
  map.on('load', () => { ready = true; $('down').hidden = true; });
  map.on('style.load', () => { ready = true; theme({ colors: colors }); setGlobe(!!localStorage.getItem('globe')); showMarks(); });
  // The description of the tiles did not come: no map at all. A tile that fails is asked again later by itself.
  map.on('error', e => { if (logged++ < 10) post({ t: 'log', m: String(e.error?.message) }); if (e.sourceId === 'osm' && !e.tile) $('down').hidden = false; });
  let frame = 0, over = -1, landed = 0;
  map.on('mousemove', e => {
    if (frame || map.isMoving()) return;
    frame = requestAnimationFrame(() => { frame = 0; const i = at(e.point); if (i !== over || i >= 0) tip(i, e.point); if (i !== over) map.getCanvas().style.cursor = i >= 0 ? 'pointer' : ''; over = i; });
  });
  map.on('resize', resized);
  // Arrived, or the user took the map in hand: the flight is over.
  map.on('moveend', () => { clearTimeout(landed); landed = setTimeout(() => { if (!map.isMoving()) flight = null; }, 400); });
  for (const e of ['mousedown', 'wheel', 'touchstart', 'keydown']) map.getContainer().addEventListener(e, () => { flight = null; }, { capture: true, passive: true });
  map.on('mouseout', () => { over = -1; tip(-1); });
  map.on('movestart', () => { over = -1; tip(-1); });
  map.on('click', e => { const i = at(e.point); if (i >= 0) post({ t: 'place', i }); });
  if (view) { map.fitBounds(view, { padding: 30, maxZoom: 7, animate: false }); view = null; }
}

/** Brings a place into sight, once the list on the right has taken its room. */
function reveal(i, closer) {
  const center = places[i].slice(0, 2);
  if (closer) go(() => map.flyTo({ center, zoom: Math.max(map.getZoom(), closer), duration: 1800 }));
  else setTimeout(() => {
    const p = map.project(center);
    if (p.x < 60 || p.y < 60 || p.x > innerWidth - 60 || p.y > innerHeight - 60) go(() => map.easeTo({ center, duration: 500 }));
  }, 150);
}

/** Starts a flight. A change of size (the list opens, the player's bar appears) stops MapLibre's flights: it then starts again. */
let flight = null, again = 0;
function go(fly) { flight = fly; clearTimeout(again); fly(); }
function resized() { if (!flight) return; clearTimeout(again); again = setTimeout(() => flight?.(), 60); }

let colors = {};
window.chrome.webview.addEventListener('message', e => {
  const m = e.data;
  switch (m.t) {
    case 'init':
      ({ texts, lang } = m); colors = m.colors;
      document.documentElement.lang = lang;
      for (const id of ['in', 'out', 'globe', 'home', 'random']) { $(id).title = texts[id]; $(id).setAttribute('aria-label', texts[id]); }
      $('map').setAttribute('aria-label', texts.name);
      $('downText').textContent = texts.offline; $('retry').textContent = texts.retry;
      if (light !== m.light && map) { light = m.light; map.setStyle(style(), { diff: false }); }
      light = m.light;
      theme(m);
      if (!map) create();
      break;
    case 'places':
      places = m.list; countries = m.countries; marks = { fav: [], cur: -1, sel: -1 };
      map?.getSource('places')?.setData(placesData());
      if (map) showMarks();
      break;
    case 'marks': marks = m; if (map) showMarks(); break;
    case 'bounds':
      if (!map) view = m.b;
      else go(() => map.fitBounds(m.b, { padding: 30, maxZoom: 7, animate: m.fly, duration: 1600 }));
      break;
    case 'place': if (map) reveal(m.i, m.zoom); break;
  }
});
$('in').onclick = () => map.easeTo({ zoom: map.getZoom() + 1, duration: 300 });
$('out').onclick = () => map.easeTo({ zoom: map.getZoom() - 1, duration: 300 });
$('globe').onclick = () => setGlobe($('globe').getAttribute('aria-pressed') !== 'true', true);
$('home').onclick = () => post({ t: 'home' });
$('random').onclick = () => post({ t: 'random' });
$('retry').onclick = () => location.reload();
document.addEventListener('contextmenu', e => e.preventDefault());
post({ t: 'ready' });
