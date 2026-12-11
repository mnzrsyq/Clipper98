# Demo Animated Engine v2 — satu video, shot-list + cut, aset glTF (fallback prosedural bila belum ada)
VIDEOS = [
    {
        "title": "Mobil di Negara Nordik Wajib Nyalakan Lampu Siang Bolong #shorts",
        "voice": "id-ID-GadisNeural",
        "rate": "+5%",
        "pitch": "+0Hz",
        "accent": "#FACC15",
        "target_market": "ID",
        "bgm": "curious",
        "subtitle_style": "word",
        "render": {"bloom": 0.35, "msaa": 4, "shadowRes": 2048},
        "assets": ["sedan"],
        "description": (
            "Swedia mewajibkan lampu menyala di siang hari sejak 1977 dan Norwegia menyusul pada 1985. "
            "Matahari musim dingin yang rendah dan salju membuat mobil tanpa lampu sulit terlihat.\n\n"
            "#kamuharustau #faktaunik #otomotif #swedia #edukasi #shorts"
        ),
        "tags": ["kamuharustau", "faktaunik", "otomotif", "swedia", "edukasi", "shorts"],
        "beats": [
            {"text": "Di Swedia dan Norwegia menyalakan lampu depan mobil saat siang bolong adalah kewajiban hukum yang ketat.",
             "sfx": [{"at": 0.1, "name": "whoosh"}]},
            {"text": "Swedia memulainya sejak tahun seribu sembilan ratus tujuh puluh tujuh dan Norwegia menyusul beberapa tahun kemudian demi menekan kecelakaan jalan.",
             "sfx": [{"at": 0.15, "name": "pop"}]},
            {"text": "Di wilayah lintang utara matahari musim dingin bersinar sangat rendah sehingga menyilaukan mata para pengemudi.",
             "sfx": [{"at": 0.2, "name": "spark"}]},
            {"text": "Tanpa sorot lampu menyala bodi mobil berwarna abu mudah menyatu dengan hamparan salju dan kabut tebal.",
             "sfx": [{"at": 0.2, "name": "bonk"}]},
            {"text": "Lampu siang hari membuat posisi mobil terlihat jelas dari kejauhan dan terbukti menurunkan angka tabrakan.",
             "sfx": [{"at": 0.2, "name": "ding"}]},
        ],
        "scene_js": r"""
var P = KIT.proc;

// ------------------------------------------------------------ langit, cahaya, cuaca
var sky = KIT.sky({ top: 0x2f6fb8, mid: 0x8fbde6, bottom: 0xd5e3ee, sunDir: [0.35, 0.16, -1], sunColor: 0xffe3b0, glow: 0.7, clouds: 0.5, fogDensity: 0.007 });
KIT.envFromSky();
var glare = KIT.glare({ size: 60, strength: 0.4 });
var snow = KIT.snow({ count: 3600, box: [28, 14, 28] });
KIT.light.set({ dir: [0.55, 0.62, 0.45], intensity: 2.3, color: 0xfff0d8, hemi: 0.9, sky: 0xcfe3ff, ground: 0x9aa6b4 });

var WEATHER = {
  clear:    { top: 0x2f6fb8, mid: 0x8fbde6, bot: 0xd5e3ee, sun: [0.35, 0.16, -1], glow: 0.7, clouds: 0.5, fog: 0.007, snowSpeed: 1.0, snowWind: 0.5, bloom: 0.22, glare: false, sat: 1.12, exp: 0.92, li: 1.75 },
  sun:      { top: 0x2f5fa6, mid: 0xe8b676, bot: 0xf3cf9c, sun: [0.12, 0.05, -1], glow: 1.0, clouds: 0.35, fog: 0.006, snowSpeed: 0.8, snowWind: 0.3, bloom: 0.3, glare: true, sat: 1.15, exp: 0.88, li: 1.9 },
  fog:      { top: 0x8f9ba8, mid: 0xbcc6cf, bot: 0xd3d9de, sun: [0.3, 0.3, -1], glow: 0.1, clouds: 0.95, fog: 0.052, snowSpeed: 2.2, snowWind: 1.6, bloom: 0.24, glare: false, sat: 0.88, exp: 0.9, li: 1.25 },
  fogclear: { top: 0x8f9ba8, mid: 0xbcc6cf, bot: 0xd3d9de, sun: [0.3, 0.3, -1], glow: 0.1, clouds: 0.95, fog: 0.036, snowSpeed: 1.8, snowWind: 1.2, bloom: 0.5, glare: false, sat: 0.92, exp: 0.88, li: 1.3 }
};
var curW = "";
function applyWeather(name) {
  if (curW === name) return; curW = name;
  var w = WEATHER[name];
  sky.set("top", w.top); sky.set("mid", w.mid); sky.set("bot", w.bot);
  sky.setSun(w.sun); sky.set("glow", w.glow); sky.set("cloud", w.clouds);
  KIT.fog(w.bot, w.fog);
  snow.speed = w.snowSpeed; snow.wind = w.snowWind;
  glare.enabled = w.glare;
  KIT.light.set({ intensity: w.li });
  KIT.post({ bloomThreshold: 0.94, bloom: w.bloom, saturation: w.sat, exposure: w.exp, vignette: 0.28, grain: 0.02 });
}

// ------------------------------------------------------------ dunia statis
var terr = P.terrain({ size: 340 }); terr.position.z = -80; scene.add(terr);
var road = P.road({ length: 340, width: 7.2 }); road.position.set(0, 0.0, -90); scene.add(road);
[-1, 1].forEach(function (s) { var b = P.snowbank(340, { seed: s + 5 }); b.position.set(s * 4.3, 0, -90); scene.add(b); });
(function () {
  var r = (function (seed) { var s = seed; return function () { s = (s * 16807) % 2147483647; return (s - 1) / 2147483646; }; })(42);
  for (var i = 0; i < 72; i++) {
    var side = (i % 2 ? 1 : -1), x = side * (8.5 + r() * 38), z = 24 - r() * 190;
    var tr = P.pine({ height: 3.6 + r() * 3.6, seed: i + 1 }); tr.position.set(x, 0, z); tr.rotation.y = r() * 6; scene.add(tr);
  }
  var hs = [[-15, -6, 0xb3412f], [16, -22, 0xd2a24a], [-17, -40, 0x3f6a8f], [15, -58, 0xb3412f], [-16, -76, 0xd2a24a], [17, -96, 0x3f6a8f]];
  hs.forEach(function (h) {
    var ho = P.house({ color: h[2], w: 5.4, d: 4.4, h: 3.1 }); ho.position.set(h[0], 0, h[1]); ho.rotation.y = h[0] < 0 ? Math.PI / 2 : -Math.PI / 2; scene.add(ho);
  });
  for (var z2 = 24; z2 > -150; z2 -= 20) {
    var l1 = P.lamp({ on: true }); l1.position.set(-4.9, 0, z2); scene.add(l1);
    var l2 = P.lamp({ on: true }); l2.position.set(4.9, 0, z2 - 10); l2.rotation.y = Math.PI; scene.add(l2);
  }
})();

// ------------------------------------------------------------ mobil (glTF "sedan" bila ada, kalau tidak prosedural)
function makeCar(color) {
  var g = KIT.asset("sedan", { length: 4.3 });
  if (g) { var api = KIT.carize(g, { length: 4.3, width: 1.8 }); KIT.paint(g, color); api.group = g; return api; }
  return P.car({ color: color });
}
var carA = makeCar(0x6f8ca8);   // biru-abu, lampu menyala
var carB = makeCar(0xaeb5bb);   // abu salju, lampu mati
scene.add(carA.group, carB.group);
function park(car, x, z, yaw, on, k) { car.group.visible = true; car.group.position.set(x, 0, z); car.group.rotation.y = yaw || 0; car.setLights(on, k === undefined ? 1 : k); }
function drive(car, x, z0, speed, ts, on, k) { park(car, x, z0 + speed * ts, 0, on, k); if (car.spin) car.spin(ts, speed * 0.9); }

// ------------------------------------------------------------ papan & karakter
var signRound = KIT.sign({ kind: "round", w: 1.5 }); scene.add(signRound.group);
var signYear  = KIT.sign({ kind: "marquee", lines: ["SWEDIA", "LAMPU SIANG", "SEJAK 1977"], w: 3.2, h: 2.0, bg: "#b3121b", bulbs: 30 }); scene.add(signYear.group);
var signBad   = KIT.sign({ kind: "marquee", lines: ["SULIT", "TERLIHAT!"], w: 2.8, h: 1.7, bg: "#9a1b1b", bulbs: 26 }); scene.add(signBad.group);
var signGood  = KIT.sign({ kind: "marquee", lines: ["LEBIH", "AMAN"], w: 2.6, h: 1.6, bg: "#117a45", bulbs: 24 }); scene.add(signGood.group);
var cewe = KIT.stickman({ gender: "female", outfit: "police", color: "#38BDF8", heightM: 1.7 });
var cowo = KIT.stickman({ gender: "male", outfit: "winter", color: "#F97316", heightM: 1.75 });

// ------------------------------------------------------------ shot list (kamera dipotong / cut)
var dir = KIT.director([
  // beat 0 — aturan
  { id: "wide",    beat: 0, at: 0.0, pos: [-2.4, 1.35, 12.5], look: [-1.8, 1.1, -10], fov: 50, move: { pos: [0.5, 0, -2.0], look: [0, 0, 0] } },
  { id: "drl",     beat: 0, at: 2.3, pos: [-1.9, 0.62, 5.2], look: [-0.55, 0.76, 2.1], fov: 42, move: { pos: [0.6, 0.04, -0.7], look: [0, 0, 0] }, punch: 5, shake: 0.004 },
  { id: "officer", beat: 0, at: 4.4, pos: [0.8, 1.5, 7.0], look: [3.0, 1.7, 0], fov: 50, move: { pos: [0.6, 0, -0.6], look: [0, 0, 0] }, punch: 4 },
  // beat 1 — sejak 1977
  { id: "year",    beat: 1, at: 0.0, orbit: { c: [5.2, 2.9, -4], r: 8.5, a0: -28, a1: 12, h: 0.0 }, fov: 50 },
  { id: "passby",  beat: 1, at: 3.4, pos: [4.6, 0.85, -9.5], look: [-1.6, 0.95, -9.0], fov: 48, move: { pos: [0, 0.05, -0.4], look: [0, 0, 1.2] }, punch: 4 },
  // beat 2 — matahari rendah
  { id: "sunpov",  beat: 2, at: 0.0, pos: [-1.6, 1.22, 2.5], look: [0.5, 1.9, -60], fov: 62, move: { pos: [0, 0, -2.2], look: [0, 0, 0] } },
  { id: "squint",  beat: 2, at: 2.2, pos: [1.6, 1.45, 5.6], look: [0.5, 1.35, 0], fov: 52, move: { pos: [-0.6, 0, -0.8], look: [0, 0, 0] }, punch: 4 },
  { id: "sunwide", beat: 2, at: 4.1, pos: [-1.9, 0.55, 6.5], look: [-1.8, 1.5, -30], fov: 56, move: { pos: [0, 0.1, -0.8], look: [0, 0, 0] } },
  // beat 3 — kabut tebal, mobil abu
  { id: "fogfar",  beat: 3, at: 0.0, pos: [-1.1, 1.25, 4.2], look: [-1.8, 1.0, -30], fov: 48, move: { pos: [0.3, 0, -0.5], look: [0, 0, 0] } },
  { id: "fogsign", beat: 3, at: 2.3, pos: [3.4, 1.5, 4.8], look: [-0.6, 1.1, -5], fov: 50, move: { pos: [0.3, 0, -0.6], look: [0, 0, 0] }, punch: 4 },
  { id: "fogtop",  beat: 3, at: 4.5, pos: [5.5, 7.0, 3.5], look: [-1.8, 0.2, -8], fov: 48, move: { pos: [-0.8, -0.4, -0.5], look: [0, 0, 0] }, punch: 4 },
  // beat 4 — lampu menyala
  { id: "litfar",  beat: 4, at: 0.0, pos: [-0.9, 1.2, 6.2], look: [-1.8, 1.0, -30], fov: 48, move: { pos: [0.2, 0, -0.6], look: [0, 0, 0] } },
  { id: "compare", beat: 4, at: 2.3, pos: [0.0, 1.5, 6.6], look: [0, 1.0, -10], fov: 52, move: { pos: [0, 0.1, -0.8], look: [0, 0, 0] }, punch: 4 },
  { id: "happy",   beat: 4, at: 4.3, pos: [-0.4, 1.35, 6.2], look: [0.6, 1.3, 0], fov: 52, move: { pos: [0.4, 0, -0.5], look: [0, 0, 0] }, punch: 4 }
]);

function hideAll() {
  carA.group.visible = carB.group.visible = false;
  signRound.group.visible = signYear.group.visible = signBad.group.visible = signGood.group.visible = false;
  cewe.mesh.visible = cowo.mesh.visible = false; cewe.shadow.visible = cowo.shadow.visible = false;
}
function show(st, x, z, pose, t, expr, speaking) { st.mesh.visible = true; st.shadow.visible = true; st.place(x, z, 0); if (expr) st.expr(expr); st.pose(pose, t, speaking); }

var STAGE = {
  wide: function (ts, t, sp) {
    applyWeather("clear");
    drive(carA, -1.8, -46, 9.5, ts, true, Math.min(1, ts / 0.6));
    signRound.group.visible = true; signRound.group.position.set(-4.9, 0, -3);
  },
  drl: function (ts, t, sp) {
    applyWeather("clear");
    park(carA, 0, 0, 0, true, 0.55 + 0.45 * Math.min(1, ts / 0.5));
    signRound.group.visible = false;
  },
  officer: function (ts, t, sp) {
    applyWeather("clear");
    park(carA, -1.8, -7, 0, true, 1);
    signRound.group.visible = true; signRound.group.position.set(4.4, 0, -0.6);
    show(cewe, 2.7, 0.3, "point", t, "calm", sp);
  },
  year: function (ts, t, sp) {
    applyWeather("clear");
    signYear.group.visible = true; signYear.group.position.set(5.2, 0, -4);
    drive(carA, -1.8, -40, 8, ts + 2, true, 1);
  },
  passby: function (ts, t, sp) {
    applyWeather("clear");
    drive(carA, -1.8, -23.5, 8.5, ts, true, 1);
  },
  sunpov: function (ts, t, sp) {
    applyWeather("sun");
    park(carB, 1.8, -26 + ts * 3, Math.PI, true, 1);  // mobil lawan arah, tampak siluet di depan matahari
  },
  squint: function (ts, t, sp) {
    applyWeather("sun");
    park(carA, -1.2, -1.2, 0.35, true, 1);
    show(cowo, 1.7, 1.0, "brace", t, "shock", sp);
  },
  sunwide: function (ts, t, sp) {
    applyWeather("sun");
    drive(carA, -1.8, -34, 8, ts, true, 1);
  },
  fogfar: function (ts, t, sp) {
    applyWeather("fog");
    drive(carB, -1.8, -34, 5.5, ts, false);
  },
  fogsign: function (ts, t, sp) {
    applyWeather("fog");
    park(carB, -1.8, -6, 0, false);
    signBad.group.visible = true; signBad.group.position.set(3.7, 0, -2.4);
  },
  fogtop: function (ts, t, sp) {
    applyWeather("fog");
    park(carB, -1.8, -8 + ts * 0.4, 0, false);
  },
  litfar: function (ts, t, sp) {
    applyWeather("fogclear");
    drive(carA, -1.8, -36, 8, ts, true, 1);
  },
  compare: function (ts, t, sp) {
    applyWeather("fogclear");
    park(carA, -1.9, -9, 0, true, 1);
    park(carB, 1.9, -9, 0, false);
  },
  happy: function (ts, t, sp) {
    applyWeather("fogclear");
    park(carA, -1.8, -4, 0, true, 1);
    signGood.group.visible = true; signGood.group.position.set(4.3, 0, -2);
    show(cewe, 0.4, 1.0, "thumbs_up", t, "calm", sp);
    show(cowo, 1.7, 1.0, "celebrate", t, "amazed", sp);
  }
};

return function (t, beat, beatT, isLastBeat, isSpeaking) {
  var info = dir.update(t);
  var shot = dir.shots[info.shot];
  hideAll();
  STAGE[shot.id](t - shot.t0, t, isSpeaking);
};
"""
    }
]
