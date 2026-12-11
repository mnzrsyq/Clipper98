#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
animated_engine.py - generator video edukasi vertikal 3D otomatis untuk Clipper98.

    python animated_engine.py "<job_animated.py>" --outdir "<folder>" --watermark "@NamaChannel"

Alur per video:
  1. Edge-TTS (hanya edge-tts) -> satu file audio per kalimat (beat)
  2. ffprobe -> durasi tiap kalimat -> timeline.json (satu-satunya sumber waktu)
  3. subs.ass dibuat dari timeline.json
  4. Three.js dirender per frame lewat Playwright + Chromium headless (1080x1920, 30 fps)
  5. FFmpeg: frame + audio + subtitle burned-in -> MP4 (H.264 yuv420p, CRF 20, AAC 44.1 kHz)
  6. METADATA_KONTEN.md diperbarui di folder output

Protokol progres (satu baris per event, mudah di-parse UI):
  @@JOB|<jumlah_video>
  @@VIDEO|<no>|<running|done|failed>|<path_mp4 atau pesan>
  @@STAGE|<pesan>
  @@PROGRESS|<persen_total 0-100>|<pesan>
  @@DONE|<berhasil>|<gagal>
Baris lain adalah log biasa, mis. "[2/5] Render frame 240/1200".

Exit code: 0 = semua berhasil, 3 = sebagian gagal, 1 = error fatal, 2 = dependensi kurang.
"""
from __future__ import annotations

import argparse
import ast
import asyncio
import datetime as _dt
import hashlib
import json
import math
import os
import re
import shutil
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

__version__ = "1.0.0"

W, H, FPS = 1080, 1920, 30
THREE_VERSION = "0.149.0"
THREE_URLS = [
    f"https://cdn.jsdelivr.net/npm/three@{THREE_VERSION}/build/three.min.js",
    f"https://unpkg.com/three@{THREE_VERSION}/build/three.min.js",
]
DEFAULT_VOICE = "id-ID-ArdiNeural"
VOICE_ALIASES = {"ardi": "id-ID-ArdiNeural", "gadis": "id-ID-GadisNeural"}
VOICE_RE = re.compile(r"^[a-z]{2,3}-[A-Z]{2}-[A-Za-z]+Neural$")
SCENES = ["planet", "atom", "cube", "helix", "wave", "bars", "knot", "particles"]
SCENE_ALIASES = {
    "sphere": "planet", "earth": "planet", "space": "planet", "molecule": "atom", "dna": "helix",
    "chart": "bars", "graph": "bars", "galaxy": "particles", "stars": "particles", "crystal": "cube",
    "ring": "knot", "network": "wave",
}
PALETTE = ["#4FC3F7", "#FFB74D", "#BA68C8", "#81C784", "#F06292", "#FFD54F"]
LEAD, GAP, TAIL = 0.35, 0.40, 0.90  # detik: jeda awal, antar kalimat, penutup


# --------------------------------------------------------------------------- util

def emit(kind: str, *fields) -> None:
    text = "|".join(str(f).replace("|", "/").replace("\r", " ").replace("\n", " ") for f in fields)
    print(f"@@{kind}|{text}" if text else f"@@{kind}", flush=True)


def log(msg: str) -> None:
    print(msg, flush=True)


def fail_fatal(msg: str, code: int = 1) -> None:
    log(f"ERROR: {msg}")
    sys.exit(code)


def no_window() -> dict:
    return {"creationflags": subprocess.CREATE_NO_WINDOW} if os.name == "nt" else {}


def cache_root() -> Path:
    base = os.environ.get("LOCALAPPDATA")
    root = Path(base) if base else Path.home() / ".cache"
    return root / "Clipper98" / "Cache" / "animated"


def slugify(text: str, limit: int = 48) -> str:
    s = re.sub(r"[^A-Za-z0-9]+", "_", text).strip("_")
    return (s[:limit].strip("_") or "video")


def hex_to_rgb(h: str):
    h = h.lstrip("#")
    if len(h) == 3:
        h = "".join(c * 2 for c in h)
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def valid_hex(h) -> bool:
    return isinstance(h, str) and re.fullmatch(r"#?[0-9a-fA-F]{6}|#?[0-9a-fA-F]{3}", h.strip() or "") is not None


def norm_hex(h: str) -> str:
    h = h.strip().lstrip("#")
    if len(h) == 3:
        h = "".join(c * 2 for c in h)
    return "#" + h.upper()


def mix_hex(a: str, b: str, t: float) -> str:
    ra, rb = hex_to_rgb(a), hex_to_rgb(b)
    return "#%02X%02X%02X" % tuple(int(round(x + (y - x) * t)) for x, y in zip(ra, rb))


# --------------------------------------------------------------------------- job file (data-only)

_CONSTS = {"True": True, "False": False, "None": None, "true": True, "false": False, "null": None}


def safe_eval(node):
    """Mengevaluasi literal data saja. File job TIDAK pernah dieksekusi."""
    if isinstance(node, ast.Constant):
        return node.value
    if isinstance(node, (ast.List, ast.Tuple)):
        return [safe_eval(e) for e in node.elts]
    if isinstance(node, ast.Dict):
        out = {}
        for k, v in zip(node.keys, node.values):
            if k is None:
                raise ValueError(f"'**' tidak didukung di job file (baris {node.lineno})")
            out[safe_eval(k)] = safe_eval(v)
        return out
    if isinstance(node, ast.Name) and node.id in _CONSTS:
        return _CONSTS[node.id]
    if isinstance(node, ast.UnaryOp) and isinstance(node.op, (ast.USub, ast.UAdd)):
        v = safe_eval(node.operand)
        return -v if isinstance(node.op, ast.USub) else v
    if isinstance(node, ast.BinOp) and isinstance(node.op, ast.Add):
        return safe_eval(node.left) + safe_eval(node.right)
    raise ValueError(f"Job file hanya boleh berisi data literal (baris {getattr(node, 'lineno', '?')})")


def load_job(path: Path):
    try:
        tree = ast.parse(path.read_text(encoding="utf-8-sig"), filename=str(path))
    except SyntaxError as exc:
        raise ValueError(f"Sintaks Python tidak valid di baris {exc.lineno}: {exc.msg}")
    found = {}
    for node in tree.body:
        targets, value = [], None
        if isinstance(node, ast.Assign):
            targets, value = node.targets, node.value
        elif isinstance(node, ast.AnnAssign) and node.value is not None:
            targets, value = [node.target], node.value
        for t in targets:
            if isinstance(t, ast.Name) and t.id in ("VIDEOS", "DEFAULTS"):
                found[t.id] = safe_eval(value)
    if "VIDEOS" not in found or not isinstance(found["VIDEOS"], list) or not found["VIDEOS"]:
        raise ValueError("File job harus berisi VIDEOS = [ {...}, ... ] (list tidak boleh kosong)")
    defaults = found.get("DEFAULTS") if isinstance(found.get("DEFAULTS"), dict) else {}
    return found["VIDEOS"], defaults


def normalize_voice(value, default: str, warn) -> str:
    if not value:
        return default
    v = str(value).strip()
    v = VOICE_ALIASES.get(v.lower(), v)
    if VOICE_RE.match(v):
        return v
    warn(f"Voice '{value}' bukan voice Edge-TTS yang valid; memakai {default}.")
    return default


def normalize_rate(value) -> str:
    if value is None or value == "":
        return "+0%"
    if isinstance(value, (int, float)):
        return f"{int(round(value)):+d}%"
    m = re.fullmatch(r"\s*([+-]?)(\d{1,3})\s*%?\s*", str(value))
    if not m:
        return "+0%"
    sign = "-" if m.group(1) == "-" else "+"
    return f"{sign}{m.group(2)}%"


def split_sentences(text: str):
    parts = re.split(r"(?<=[.!?])\s+", text.strip())
    return [p.strip() for p in parts if p.strip()]


def normalize_video(raw, number: int, defaults: dict, default_voice: str, warn) -> dict:
    if not isinstance(raw, dict):
        raise ValueError(f"Video #{number} harus berupa dict")
    merged = {**defaults, **raw}
    for key in ("tts", "engine", "tts_engine"):
        v = merged.get(key)
        if isinstance(v, str) and "edge" not in v.lower():
            raise ValueError(f"Video #{number}: hanya edge-tts yang didukung (ditemukan {key}='{v}')")
    title = str(merged.get("title") or merged.get("judul") or f"Video {number}").strip()
    voice = normalize_voice(merged.get("voice") or merged.get("voice_id"), default_voice, warn)
    rate = normalize_rate(merged.get("rate"))

    raw_beats = merged.get("beats") or merged.get("sentences") or merged.get("kalimat")
    if not raw_beats:
        script = merged.get("script") or merged.get("narration") or merged.get("narasi")
        if isinstance(script, str) and script.strip():
            raw_beats = split_sentences(script)
    if not isinstance(raw_beats, list) or not raw_beats:
        raise ValueError(f"Video #{number} ('{title}') tidak punya beats/kalimat")

    accent = norm_hex(merged["accent"]) if valid_hex(merged.get("accent")) else PALETTE[(number - 1) % len(PALETTE)]
    beats = []
    for i, rb in enumerate(raw_beats):
        if isinstance(rb, str):
            rb = {"text": rb}
        if not isinstance(rb, dict):
            raise ValueError(f"Video #{number} beat #{i + 1} harus string atau dict")
        text = str(rb.get("text") or rb.get("narration") or rb.get("sentence") or rb.get("kalimat") or "").strip()
        text = re.sub(r"\s+", " ", text)
        if not text:
            raise ValueError(f"Video #{number} beat #{i + 1} tidak punya teks")
        scene = str(rb.get("scene") or rb.get("visual") or "").strip().lower()
        scene = SCENE_ALIASES.get(scene, scene)
        if scene not in SCENES:
            scene = SCENES[(i + number - 1) % len(SCENES)]
        values = rb.get("values")
        values = [float(v) for v in values if isinstance(v, (int, float))] if isinstance(values, list) else []
        beats.append({
            "text": text,
            "scene": scene,
            "label": str(rb.get("label") or rb.get("caption") or "").strip()[:48],
            "color": norm_hex(rb["color"]) if valid_hex(rb.get("color")) else "",
            "values": values,
        })

    tags = merged.get("hashtags") or ["#shorts", "#edukasi", "#sains"]
    if isinstance(tags, str):
        tags = tags.split()
    tags = [t if str(t).startswith("#") else "#" + str(t) for t in tags]
    desc = str(merged.get("description") or merged.get("youtube_description") or "").strip()
    if not desc:
        desc = " ".join(b["text"] for b in beats[:2])
    return {
        "number": number, "title": title, "voice": voice, "rate": rate, "accent": accent,
        "beats": beats, "hashtags": tags,
        "youtube_title": str(merged.get("youtube_title") or title).strip()[:100],
        "description": desc[:4800],
    }


# --------------------------------------------------------------------------- ffmpeg helpers

def need_tool(name: str) -> str:
    p = shutil.which(name)
    if not p:
        fail_fatal(f"{name} tidak ditemukan di PATH. Pasang FFmpeg lewat tombol SETUP di Clipper98.", 2)
    return p


def media_duration(path: Path) -> float:
    ffprobe = shutil.which("ffprobe")
    if ffprobe:
        r = subprocess.run([ffprobe, "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", str(path)],
                           capture_output=True, text=True, **no_window())
        try:
            d = float(r.stdout.strip())
            if d > 0:
                return d
        except ValueError:
            pass
    # cadangan: baca "Duration:" dari ffmpeg bila ffprobe tidak ada
    r = subprocess.run([need_tool("ffmpeg"), "-hide_banner", "-i", str(path)], capture_output=True, text=True, **no_window())
    m = re.search(r"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", r.stderr)
    if not m:
        raise RuntimeError(f"Tidak bisa membaca durasi audio: {path.name}")
    return int(m.group(1)) * 3600 + int(m.group(2)) * 60 + float(m.group(3))


# --------------------------------------------------------------------------- edge-tts (satu-satunya engine)

def synth_all(beats, voice: str, rate: str, cache_dir: Path, work: Path, on_progress) -> None:
    try:
        import edge_tts
    except ImportError:
        fail_fatal("Paket edge-tts belum terpasang (pip install edge-tts).", 2)
    cache_dir.mkdir(parents=True, exist_ok=True)
    total = len(beats)

    async def run():
        sem = asyncio.Semaphore(3)
        done = 0

        async def one(i, b):
            nonlocal done
            key = hashlib.sha1(f"{voice}|{rate}|{b['text']}".encode("utf-8")).hexdigest()[:24]
            cached = cache_dir / f"{key}.mp3"
            if not (cached.exists() and cached.stat().st_size > 1024):
                async with sem:
                    last = None
                    for attempt in range(1, 4):
                        try:
                            tmp = cache_dir / f"{key}.part"
                            await edge_tts.Communicate(b["text"], voice, rate=rate).save(str(tmp))
                            if tmp.stat().st_size < 1024:
                                raise RuntimeError("audio kosong")
                            tmp.replace(cached)
                            last = None
                            break
                        except Exception as exc:  # noqa: BLE001 - jaringan/server edge-tts
                            last = exc
                            await asyncio.sleep(1.5 * attempt)
                    if last is not None:
                        raise RuntimeError(f"Edge-TTS gagal untuk kalimat {i + 1}: {last}")
            shutil.copyfile(cached, work / f"beat_{i:03d}.mp3")
            done += 1
            on_progress(done, total)

        await asyncio.gather(*(one(i, b) for i, b in enumerate(beats)))

    # sync_playwright menjalankan event loop di thread utama, jadi asyncio.run() harus di thread sendiri.
    from concurrent.futures import ThreadPoolExecutor
    with ThreadPoolExecutor(max_workers=1) as pool:
        pool.submit(lambda: asyncio.run(run())).result()


# --------------------------------------------------------------------------- timeline + subtitle

def chunk_words(text: str, start: float, end: float):
    words = text.split()
    groups, cur = [], []
    for w in words:
        trial = " ".join(cur + [w])
        if cur and (len(cur) >= 6 or len(trial) > 34):
            groups.append(cur)
            cur = []
        cur.append(w)
    if cur:
        groups.append(cur)
    weights = [sum(len(w) + 1 for w in g) for g in groups]
    total_w = float(sum(weights)) or 1.0
    out, t = [], start
    for g, wt in zip(groups, weights):
        dur = (end - start) * wt / total_w
        out.append({"text": " ".join(g), "start": round(t, 3), "end": round(t + dur, 3)})
        t += dur
    return out


def build_timeline(video: dict, durations, fps: int = FPS) -> dict:
    t, beats = 0.0, []
    last = len(video["beats"]) - 1
    for i, (b, d) in enumerate(zip(video["beats"], durations)):
        lead = LEAD if i == 0 else 0.0
        s_start = t + lead
        s_end = s_start + d
        slot_end = s_end + (TAIL if i == last else GAP)
        beats.append({
            "index": i, "text": b["text"], "scene": b["scene"], "label": b["label"], "color": b["color"], "values": b["values"],
            "audio": f"beat_{i:03d}.mp3", "audio_duration": round(d, 3),
            "start": round(t, 3), "speech_start": round(s_start, 3), "speech_end": round(s_end, 3), "end": round(slot_end, 3),
            "chunks": chunk_words(b["text"], s_start, s_end),
        })
        t = slot_end
    total = round(t, 3)
    accent = video["accent"]
    return {
        "version": 1, "title": video["title"], "voice": video["voice"], "rate": video["rate"],
        "width": W, "height": H, "fps": fps, "total_duration": total, "total_frames": int(math.ceil(total * fps)),
        "seed": video["number"] * 31,
        "theme": {"accent": accent, "c1": mix_hex("#0B1030", accent, 0.28), "c2": mix_hex("#05060F", accent, 0.10)},
        "beats": beats,
    }


def ass_time(sec: float) -> str:
    cs = int(round(max(0.0, sec) * 100))
    return f"{cs // 360000}:{(cs // 6000) % 60:02d}:{(cs // 100) % 60:02d}.{cs % 100:02d}"


def ass_escape(text: str) -> str:
    return text.replace("\\", "/").replace("{", "(").replace("}", ")").replace("\r", " ").replace("\n", " ")


def wrap_two_lines(text: str) -> str:
    if len(text) <= 20 or " " not in text:
        return text
    mid, best = len(text) / 2, None
    for i, ch in enumerate(text):
        if ch == " " and (best is None or abs(i - mid) < abs(best - mid)):
            best = i
    return text[:best] + r"\N" + text[best + 1:] if best else text


def build_ass(tl: dict, watermark: str) -> str:
    head = (
        "[Script Info]\nScriptType: v4.00+\nPlayResX: {w}\nPlayResY: {h}\nWrapStyle: 0\nScaledBorderAndShadow: yes\n\n"
        "[V4+ Styles]\n"
        "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, "
        "StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n"
        "Style: Sub,Arial,68,&H00FFFFFF,&H000000FF,&H00000000,&H64000000,-1,0,0,0,100,100,0,0,1,6,2,2,70,70,430,1\n"
        "Style: Mark,Arial,44,&H99FFFFFF,&H000000FF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,3,0,3,50,60,150,1\n\n"
        "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n"
    ).format(w=W, h=H)
    lines = []
    for b in tl["beats"]:
        for c in b["chunks"]:
            if c["end"] - c["start"] < 0.05:
                continue
            lines.append(f"Dialogue: 0,{ass_time(c['start'])},{ass_time(c['end'])},Sub,,0,0,0,,"
                         f"{{\\fad(60,40)}}{wrap_two_lines(ass_escape(c['text']))}")
    if watermark:
        lines.append(f"Dialogue: 1,{ass_time(0)},{ass_time(tl['total_duration'])},Mark,,0,0,0,,{ass_escape(watermark)}")
    return head + "\n".join(lines) + "\n"


# --------------------------------------------------------------------------- Three.js + Playwright

PAGE_HTML = """<!doctype html><html><head><meta charset="utf-8"><style>
:root{--c1:#10183c;--c2:#05060f;--accent:#4FC3F7}
html,body{margin:0;padding:0;width:1080px;height:1920px;overflow:hidden;background:#05060f;font-family:"Segoe UI",Arial,Helvetica,sans-serif}
#bg{position:absolute;left:0;top:0;width:1080px;height:1920px;background:radial-gradient(ellipse at 50% 35%,var(--c1) 0%,var(--c2) 60%,#03040a 100%)}
canvas{position:absolute;left:0;top:0;width:1080px;height:1920px}
#title{position:absolute;left:60px;right:60px;top:110px;text-align:center;color:#fff;font-weight:800;font-size:58px;line-height:1.15;text-shadow:0 4px 18px rgba(0,0,0,.6)}
#chip{position:absolute;left:0;right:0;top:1180px;text-align:center}
#chip span{display:inline-block;padding:14px 34px;border-radius:40px;font-size:46px;font-weight:700;color:#0b0d1a;background:var(--accent)}
#bar{position:absolute;left:60px;right:60px;bottom:64px;height:10px;background:rgba(255,255,255,.18);border-radius:5px;overflow:hidden}
#bar i{display:block;height:100%;width:0;background:var(--accent)}
</style></head><body><div id="bg"></div><canvas id="gl" width="1080" height="1920"></canvas>
<div id="title"></div><div id="chip"></div><div id="bar"><i></i></div></body></html>"""

SCENE_JS = r"""/* Scene Three.js untuk animated_engine.py.
   Semua animasi adalah fungsi murni dari waktu t (detik) dan timeline.json,
   jadi frame ke-N selalu identik dan sinkron dengan audio + subtitle. */
(function () {
  "use strict";
  var W = 1080, H = 1920;
  var renderer, scene, camera, tl, root, stars, items = [], lastChip = -2;

  function clamp01(x) { return Math.max(0, Math.min(1, x)); }
  function easeOutBack(x) { var c1 = 1.70158, c3 = c1 + 1; return 1 + c3 * Math.pow(x - 1, 3) + c1 * Math.pow(x - 1, 2); }
  function easeOutCubic(x) { return 1 - Math.pow(1 - x, 3); }
  function rng(seed) {
    var s = seed >>> 0;
    return function () {
      s = (s + 0x6D2B79F5) >>> 0;
      var t = s;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }
  function mat(color, o) {
    o = o || {};
    return new THREE.MeshStandardMaterial({
      color: color,
      metalness: o.metalness != null ? o.metalness : 0.35,
      roughness: o.roughness != null ? o.roughness : 0.4,
      flatShading: !!o.flat,
      emissive: o.emissive != null ? o.emissive : 0x000000,
      emissiveIntensity: o.ei || 0
    });
  }
  function shifted(base, dh, ds, dl) {
    var c = base.clone();
    var hsl = { h: 0, s: 0, l: 0 };
    c.getHSL(hsl);
    c.setHSL(((hsl.h + dh) % 1 + 1) % 1, Math.max(0, Math.min(1, hsl.s + (ds || 0))), Math.max(0, Math.min(1, hsl.l + (dl || 0))));
    return c;
  }

  /* ---------- builder per scene: return { group, update(lt, t) } ---------- */
  function buildPlanet(c) {
    var g = new THREE.Group();
    var body = new THREE.Mesh(new THREE.IcosahedronGeometry(1.5, 3), mat(c, { flat: true, roughness: 0.6, metalness: 0.1 }));
    g.add(body);
    var ring = new THREE.Mesh(new THREE.TorusGeometry(2.45, 0.07, 12, 128), mat(0xffffff, { emissive: c, ei: 0.5 }));
    ring.rotation.x = 1.25;
    g.add(ring);
    var moons = [];
    for (var k = 0; k < 2; k++) {
      var m = new THREE.Mesh(new THREE.SphereGeometry(0.22 + k * 0.08, 24, 16), mat(shifted(c, 0.5, 0, 0.1)));
      g.add(m); moons.push(m);
    }
    return { group: g, update: function (lt, t) {
      body.rotation.y = t * 0.5; ring.rotation.z = t * 0.2;
      for (var k = 0; k < moons.length; k++) {
        var a = t * (1.1 + k * 0.5) + k * 3.1, r = 2.9 + k * 0.3;
        moons[k].position.set(Math.cos(a) * r, Math.sin(a * 0.7) * 0.6, Math.sin(a) * r);
      }
    } };
  }

  function buildAtom(c) {
    var g = new THREE.Group();
    var core = new THREE.Group();
    var nucMat = mat(shifted(c, 0.02, 0, 0.05), { metalness: 0.2, roughness: 0.35 });
    var protonMat = mat(shifted(c, 0.5, 0, 0.1), { metalness: 0.2, roughness: 0.35 });
    var pos = [[0.3, 0.2, 0.1], [-0.3, 0.1, 0.25], [0.05, -0.32, 0.2], [-0.1, 0.25, -0.3], [0.25, -0.1, -0.28], [-0.28, -0.25, -0.05]];
    pos.forEach(function (p, i) {
      var s = new THREE.Mesh(new THREE.SphereGeometry(0.34, 24, 16), i % 2 ? nucMat : protonMat);
      s.position.set(p[0], p[1], p[2]); core.add(s);
    });
    g.add(core);
    var orbits = [];
    for (var k = 0; k < 3; k++) {
      var pivot = new THREE.Group();
      pivot.rotation.set(k * Math.PI / 3, k * Math.PI / 5, (k - 1) * Math.PI / 2.6);
      var ring = new THREE.Mesh(new THREE.TorusGeometry(2.2, 0.025, 8, 120), mat(0xffffff, { emissive: c, ei: 0.7 }));
      pivot.add(ring);
      var e = new THREE.Mesh(new THREE.SphereGeometry(0.17, 20, 14), mat(0xffffff, { emissive: c, ei: 0.9 }));
      pivot.add(e);
      g.add(pivot);
      orbits.push(e);
    }
    return { group: g, update: function (lt, t) {
      core.rotation.y = t * 0.8; core.rotation.x = t * 0.4;
      for (var k = 0; k < orbits.length; k++) {
        var a = t * (1.5 + k * 0.35) + k * 2.0;
        orbits[k].position.set(Math.cos(a) * 2.2, Math.sin(a) * 2.2, 0);
      }
      g.rotation.y = t * 0.25;
    } };
  }

  function buildCube(c) {
    var g = new THREE.Group();
    var cubes = [];
    var idx = 0;
    for (var x = -1; x <= 1; x++) for (var y = -1; y <= 1; y++) for (var z = -1; z <= 1; z++) {
      var col = shifted(c, (idx % 9) * 0.015, 0, ((idx % 3) - 1) * 0.06);
      var m = new THREE.Mesh(new THREE.BoxGeometry(0.62, 0.62, 0.62), mat(col, { metalness: 0.45, roughness: 0.3 }));
      m.position.set(x * 0.85, y * 0.85, z * 0.85);
      g.add(m); cubes.push(m); idx++;
    }
    return { group: g, update: function (lt, t) {
      g.rotation.y = t * 0.6; g.rotation.x = t * 0.35;
      for (var i = 0; i < cubes.length; i++) { var s = 0.85 + 0.2 * Math.sin(t * 2.2 + i * 0.7); cubes[i].scale.set(s, s, s); }
    } };
  }

  function buildHelix(c) {
    var g = new THREE.Group();
    var N = 26, R = 1.0, items2 = [];
    var cA = c, cB = shifted(c, 0.5, 0, 0.05);
    for (var i = 0; i < N; i++) {
      var a = new THREE.Mesh(new THREE.SphereGeometry(0.2, 18, 12), mat(cA));
      var b = new THREE.Mesh(new THREE.SphereGeometry(0.2, 18, 12), mat(cB));
      var pivot = new THREE.Group();
      var rung = new THREE.Mesh(new THREE.CylinderGeometry(0.045, 0.045, R * 2, 8), mat(0xffffff, { emissive: c, ei: 0.35 }));
      rung.rotation.z = Math.PI / 2;
      pivot.add(rung);
      g.add(a); g.add(b); g.add(pivot);
      items2.push({ a: a, b: b, pivot: pivot, y: (i / (N - 1) - 0.5) * 5.8 });
    }
    return { group: g, update: function (lt, t) {
      for (var i = 0; i < items2.length; i++) {
        var it = items2[i], ang = i * 0.5 + t * 1.2;
        it.a.position.set(Math.cos(ang) * R, it.y, Math.sin(ang) * R);
        it.b.position.set(-Math.cos(ang) * R, it.y, -Math.sin(ang) * R);
        it.pivot.position.set(0, it.y, 0);
        it.pivot.rotation.y = -ang;
      }
      g.rotation.z = 0.25;
    } };
  }

  function buildWave(c) {
    var g = new THREE.Group();
    var n = 44, geo = new THREE.BufferGeometry(), arr = new Float32Array(n * n * 3);
    geo.setAttribute("position", new THREE.BufferAttribute(arr, 3));
    var pts = new THREE.Points(geo, new THREE.PointsMaterial({ color: c, size: 0.1, sizeAttenuation: true }));
    g.add(pts);
    g.rotation.x = 0.55;
    return { group: g, update: function (lt, t) {
      var p = geo.attributes.position, k = 0;
      for (var i = 0; i < n; i++) for (var j = 0; j < n; j++) {
        var x = (i / (n - 1) - 0.5) * 4.6, z = (j / (n - 1) - 0.5) * 4.6;
        p.array[k++] = x;
        p.array[k++] = Math.sin(x * 1.4 + t * 2.0) * Math.cos(z * 1.4 + t * 1.5) * 0.7;
        p.array[k++] = z;
      }
      p.needsUpdate = true;
      g.rotation.y = t * 0.2;
    } };
  }

  function buildBars(c, beat) {
    var g = new THREE.Group();
    var vals = (beat.values && beat.values.length ? beat.values : [30, 55, 42, 78, 96, 64]).slice(0, 8);
    var mx = Math.max.apply(null, vals.map(function (v) { return Math.abs(v); })) || 1;
    var bars = [], n = vals.length;
    for (var i = 0; i < n; i++) {
      var m = new THREE.Mesh(new THREE.BoxGeometry(0.55, 1, 0.55), mat(shifted(c, i * 0.04, 0, 0), { metalness: 0.3, roughness: 0.35 }));
      m.position.x = (i - (n - 1) / 2) * 0.8;
      g.add(m); bars.push(m);
    }
    var floor = new THREE.Mesh(new THREE.BoxGeometry(n * 0.8 + 0.6, 0.08, 1.2), mat(0xffffff, { emissive: c, ei: 0.25 }));
    floor.position.y = -1.9; g.add(floor);
    return { group: g, update: function (lt, t) {
      for (var i = 0; i < n; i++) {
        var grow = easeOutCubic(clamp01((lt - i * 0.12) / 0.7));
        var h = Math.max(0.12, Math.abs(vals[i]) / mx * 3.6 * grow);
        bars[i].scale.y = h; bars[i].position.y = -1.86 + h / 2;
      }
      g.rotation.y = Math.sin(t * 0.6) * 0.45;
    } };
  }

  function buildKnot(c) {
    var g = new THREE.Group();
    var k = new THREE.Mesh(new THREE.TorusKnotGeometry(1.15, 0.4, 180, 24, 2, 3), mat(c, { metalness: 0.7, roughness: 0.25, emissive: c, ei: 0.12 }));
    g.add(k);
    return { group: g, update: function (lt, t) { k.rotation.x = t * 0.5; k.rotation.y = t * 0.8; } };
  }

  function buildParticles(c, beat, rand) {
    var g = new THREE.Group();
    var n = 4200, pos = new Float32Array(n * 3), col = new Float32Array(n * 3);
    var inner = c.clone(), outer = shifted(c, 0.45, 0, 0.1);
    for (var i = 0; i < n; i++) {
      var r = Math.pow(rand(), 0.7) * 3.1, branch = (i % 3) * (Math.PI * 2 / 3), ang = branch + r * 1.5;
      var rx = (rand() - 0.5) * 0.45 * (r + 0.4), ry = (rand() - 0.5) * 0.35, rz = (rand() - 0.5) * 0.45 * (r + 0.4);
      pos[i * 3] = Math.cos(ang) * r + rx; pos[i * 3 + 1] = ry; pos[i * 3 + 2] = Math.sin(ang) * r + rz;
      var mix = inner.clone().lerp(outer, r / 3.1);
      col[i * 3] = mix.r; col[i * 3 + 1] = mix.g; col[i * 3 + 2] = mix.b;
    }
    var geo = new THREE.BufferGeometry();
    geo.setAttribute("position", new THREE.BufferAttribute(pos, 3));
    geo.setAttribute("color", new THREE.BufferAttribute(col, 3));
    var pts = new THREE.Points(geo, new THREE.PointsMaterial({ size: 0.045, vertexColors: true, transparent: true, depthWrite: false, blending: THREE.AdditiveBlending }));
    g.add(pts); g.rotation.x = 0.9;
    return { group: g, update: function (lt, t) { pts.rotation.y = t * 0.4; } };
  }

  var BUILDERS = { planet: buildPlanet, atom: buildAtom, cube: buildCube, helix: buildHelix, wave: buildWave, bars: buildBars, knot: buildKnot, particles: buildParticles };

  function fitScale(g) {
    var box = new THREE.Box3().setFromObject(g), size = new THREE.Vector3();
    box.getSize(size);
    return Math.min(4.8 / Math.max(size.x, 0.001), 5.4 / Math.max(size.y, 0.001), 1.5);
  }

  /* ---------- API untuk Python ---------- */
  window.initScene = function (timeline) {
    tl = timeline;
    var canvas = document.getElementById("gl");
    renderer = new THREE.WebGLRenderer({ canvas: canvas, antialias: true, alpha: true, preserveDrawingBuffer: true });
    renderer.setPixelRatio(1);
    renderer.setSize(W, H, false);
    renderer.setClearColor(0x000000, 0);
    if (THREE.sRGBEncoding !== undefined) renderer.outputEncoding = THREE.sRGBEncoding;

    scene = new THREE.Scene();
    camera = new THREE.PerspectiveCamera(40, W / H, 0.1, 100);
    camera.position.set(0, 0.6, 13);

    var accent = new THREE.Color(tl.theme.accent);
    scene.add(new THREE.AmbientLight(0xffffff, 0.6));
    var dir = new THREE.DirectionalLight(0xffffff, 1.2); dir.position.set(4, 6, 8); scene.add(dir);
    var pt = new THREE.PointLight(accent, 1.4, 40); pt.position.set(-5, -2, 6); scene.add(pt);

    root = new THREE.Group(); root.position.y = 1.1; scene.add(root);

    var sr = rng(4242), sp = new Float32Array(700 * 3);
    for (var i = 0; i < 700; i++) { sp[i * 3] = (sr() - 0.5) * 30; sp[i * 3 + 1] = (sr() - 0.5) * 34; sp[i * 3 + 2] = -3 - sr() * 8; }
    var sg = new THREE.BufferGeometry(); sg.setAttribute("position", new THREE.BufferAttribute(sp, 3));
    stars = new THREE.Points(sg, new THREE.PointsMaterial({ color: 0xffffff, size: 0.07, transparent: true, opacity: 0.8 }));
    scene.add(stars);

    tl.beats.forEach(function (b, i) {
      var color = new THREE.Color(b.color || tl.theme.accent);
      if (!b.color) color = shifted(color, (i % 6) * 0.06, 0, 0);
      var build = BUILDERS[b.scene] || BUILDERS.planet;
      var built = build(color, b, rng(1000 + i * 97 + (tl.seed || 0)));
      var holder = new THREE.Group();
      built.group.visible = true;
      holder.add(built.group);
      holder.userData.k = fitScale(holder);
      holder.visible = false;
      root.add(holder);
      items.push({ holder: holder, built: built });
    });

    var rs = document.documentElement.style;
    rs.setProperty("--c1", tl.theme.c1); rs.setProperty("--c2", tl.theme.c2); rs.setProperty("--accent", tl.theme.accent);
    var title = document.getElementById("title");
    title.textContent = tl.title || "";
    if ((tl.title || "").length > 48) title.style.fontSize = "46px";
    return { webgl: true, beats: items.length };
  };

  function beatIndexAt(t) {
    var b = tl.beats;
    for (var i = b.length - 1; i >= 0; i--) if (t >= b[i].start) return i;
    return 0;
  }

  window.renderAt = function (t) {
    var idx = beatIndexAt(t), b = tl.beats[idx], lt = Math.max(0, t - b.start);
    for (var i = 0; i < items.length; i++) items[i].holder.visible = (i === idx);
    var it = items[idx];
    var enter = easeOutBack(clamp01(lt / 0.5));
    var exit = idx === items.length - 1 ? 1 : clamp01((b.end - t) / 0.2);
    var s = Math.max(0.0001, enter * (0.2 + 0.8 * exit)) * it.holder.userData.k;
    it.holder.scale.set(s, s, s);
    it.built.update(lt, t);

    stars.rotation.y = t * 0.03; stars.rotation.x = t * 0.012;
    camera.position.x = Math.sin(t * 0.4) * 0.5;
    camera.position.y = 0.6 + Math.cos(t * 0.3) * 0.25;
    camera.lookAt(0, 0.9, 0);

    if (idx !== lastChip) {
      lastChip = idx;
      var chip = document.getElementById("chip");
      chip.innerHTML = "";
      if (b.label) { var sp = document.createElement("span"); sp.textContent = b.label; chip.appendChild(sp); }
    }
    document.querySelector("#bar i").style.width = (100 * Math.min(1, t / tl.total_duration)).toFixed(2) + "%";
    renderer.render(scene, camera);
    return idx;
  };
})();
"""


def ensure_three(explicit: str | None) -> Path:
    if explicit:
        p = Path(explicit)
        if not p.exists():
            fail_fatal(f"File three.js tidak ditemukan: {p}")
        return p
    bundled = Path(__file__).resolve().parent / "vendor" / "three.min.js"
    if bundled.exists():
        return bundled
    cached = cache_root() / f"three-{THREE_VERSION}.min.js"
    if cached.exists() and cached.stat().st_size > 100_000:
        return cached
    cached.parent.mkdir(parents=True, exist_ok=True)
    last = None
    for url in THREE_URLS:
        try:
            log(f"Mengunduh Three.js {THREE_VERSION} ...")
            with urllib.request.urlopen(url, timeout=60) as r:
                data = r.read()
            if len(data) < 100_000 or b"REVISION" not in data:
                raise RuntimeError("file three.js tidak valid")
            cached.write_bytes(data)
            return cached
        except Exception as exc:  # noqa: BLE001
            last = exc
    fail_fatal(f"Gagal mengunduh Three.js ({last}). Taruh three.min.js (r{THREE_VERSION}) di {cached} "
               f"atau di folder vendor/ sebelah engine, atau pakai --three PATH.")


def launch_browser(pw, swiftshader: bool):
    args = ["--ignore-gpu-blocklist", "--enable-webgl", "--hide-scrollbars", "--force-device-scale-factor=1"]
    if swiftshader:
        args += ["--use-angle=swiftshader", "--use-gl=angle", "--enable-unsafe-swiftshader"]
    try:
        return pw.chromium.launch(headless=True, args=args)
    except Exception as exc:  # noqa: BLE001
        if "Executable doesn't exist" not in str(exc) and "playwright install" not in str(exc):
            raise
        emit("STAGE", "Memasang Chromium untuk Playwright (sekali saja, +- 150 MB)...")
        r = subprocess.run([sys.executable, "-m", "playwright", "install", "chromium"], **no_window())
        if r.returncode != 0:
            raise RuntimeError("playwright install chromium gagal; periksa koneksi internet.")
        return pw.chromium.launch(headless=True, args=args)


def open_scene(pw, html_path: Path, three_js: Path, timeline: dict):
    for swift in (False, True):
        browser = launch_browser(pw, swift)
        try:
            page = browser.new_page(viewport={"width": W, "height": H}, device_scale_factor=1)
            page.on("pageerror", lambda e: log(f"[browser] {e}"))
            page.goto(html_path.as_uri())
            page.add_script_tag(path=str(three_js))
            page.add_script_tag(content=SCENE_JS)
            page.evaluate("tl => window.initScene(tl)", timeline)
            if swift:
                log("WebGL berjalan dengan renderer software (SwiftShader); render bisa lebih lambat.")
            return browser, page
        except Exception as exc:  # noqa: BLE001
            browser.close()
            is_gl = any(k in str(exc).lower() for k in ("webgl", "context", "gl_"))
            if swift or not is_gl:
                raise RuntimeError(f"Scene 3D gagal dibuka: {exc}")
            log(f"WebGL GPU tidak tersedia ({str(exc)[:120]}); mencoba renderer software...")
    raise RuntimeError("tidak bisa membuka scene")


def ffmpeg_command(ffmpeg: str, tl: dict, out_path: Path, preset: str) -> list:
    cmd = [ffmpeg, "-y", "-hide_banner", "-loglevel", "error",
           "-f", "image2pipe", "-framerate", str(tl["fps"]), "-c:v", "mjpeg", "-i", "-"]
    for b in tl["beats"]:
        cmd += ["-i", b["audio"]]
    fc = ["[0:v]ass=subs.ass,format=yuv420p[v]"]
    for i, b in enumerate(tl["beats"]):
        lead_ms = int(round((b["speech_start"] - b["start"]) * 1000))
        slot = b["end"] - b["start"]
        chain = f"[{i + 1}:a]aresample=44100,aformat=sample_fmts=fltp:channel_layouts=stereo"
        if lead_ms > 0:
            chain += f",adelay={lead_ms}|{lead_ms}"
        chain += f",apad=whole_dur={slot:.3f},atrim=0:{slot:.3f},asetpts=PTS-STARTPTS[a{i}]"
        fc.append(chain)
    fc.append("".join(f"[a{i}]" for i in range(len(tl["beats"]))) + f"concat=n={len(tl['beats'])}:v=0:a=1[a]")
    cmd += ["-filter_complex", ";".join(fc), "-map", "[v]", "-map", "[a]", "-t", f"{tl['total_duration']:.3f}",
            "-c:v", "libx264", "-preset", preset, "-crf", "20", "-pix_fmt", "yuv420p", "-r", str(tl["fps"]),
            "-c:a", "aac", "-b:a", "192k", "-ar", "44100", "-movflags", "+faststart", str(out_path)]
    return cmd


# --------------------------------------------------------------------------- satu video

def render_video(video: dict, k: int, n: int, args, ctx: dict) -> dict:
    number = video["number"]
    label = f"[{k}/{n}]"
    base = (k - 1) / n
    span = 1.0 / n

    def prog(frac: float, msg: str):
        emit("PROGRESS", f"{min(100.0, (base + span * frac) * 100):.1f}", msg)

    emit("VIDEO", number, "running", video["title"])
    log(f"{label} {video['title']}  ({len(video['beats'])} beat, voice {video['voice']})")
    slug = f"{number:02d}_{slugify(video['title'])}"
    work = Path(args.outdir) / "_work" / slug
    work.mkdir(parents=True, exist_ok=True)

    # 1) TTS per kalimat
    emit("STAGE", f"{label} Edge-TTS: menyintesis suara...")
    synth_all(video["beats"], video["voice"], video["rate"], Path(args.outdir) / "_work" / "_tts_cache", work,
              lambda d, t: (log(f"{label} TTS kalimat {d}/{t}"), prog(0.12 * d / t, f"{label} TTS {d}/{t}")))

    # 2) durasi via ffprobe -> timeline.json
    durations = [media_duration(work / f"beat_{i:03d}.mp3") for i in range(len(video["beats"]))]
    tl = build_timeline(video, durations, args.fps)
    if args.max_seconds and tl["total_duration"] > args.max_seconds:
        tl["total_frames"] = int(args.max_seconds * tl["fps"])
        tl["total_duration"] = round(tl["total_frames"] / tl["fps"], 3)
    (work / "timeline.json").write_text(json.dumps(tl, ensure_ascii=False, indent=2), encoding="utf-8")
    log(f"{label} Timeline: {tl['total_duration']:.2f} dtk, {tl['total_frames']} frame")

    # 3) subtitle .ass dari timeline yang sama
    (work / "subs.ass").write_text(build_ass(tl, args.watermark), encoding="utf-8")
    (work / "scene.html").write_text(PAGE_HTML, encoding="utf-8")

    # 4) render frame + mux
    out_final = Path(args.outdir) / f"{slug}.mp4"
    out_part = Path(args.outdir) / f"{slug}.partial.mp4"
    emit("STAGE", f"{label} Render 3D (Playwright + Chromium)...")
    total = tl["total_frames"]
    ff_log = open(work / "ffmpeg.log", "wb")
    proc = subprocess.Popen(ffmpeg_command(ctx["ffmpeg"], tl, out_part, args.preset), cwd=str(work),
                            stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=ff_log, **no_window())
    browser = None
    try:
        browser, page = open_scene(ctx["pw"], work / "scene.html", ctx["three"], tl)
        t0 = time.time()
        for f in range(total):
            page.evaluate("t => window.renderAt(t)", f / tl["fps"])
            proc.stdin.write(page.screenshot(type="jpeg", quality=93))
            if f % 10 == 0 or f == total - 1:
                prog(0.12 + 0.85 * (f + 1) / total, f"{label} Render frame {f + 1}/{total}")
            if f % 30 == 0 or f == total - 1:
                eta = (time.time() - t0) / (f + 1) * (total - f - 1)
                log(f"{label} Render frame {f + 1}/{total}  (sisa ~{int(eta)} dtk)")
        proc.stdin.close()
        emit("STAGE", f"{label} FFmpeg: menyelesaikan encode...")
        rc = proc.wait()
    except (BrokenPipeError, OSError):
        rc = proc.wait()
        ff_log.close()
        raise RuntimeError("FFmpeg berhenti: " + (work / "ffmpeg.log").read_text(errors="replace")[-600:])
    finally:
        if browser is not None:
            try:
                browser.close()
            except Exception:  # noqa: BLE001
                pass
        if proc.poll() is None:
            proc.kill()
        ff_log.close()
    if rc != 0 or not out_part.exists():
        raise RuntimeError("FFmpeg gagal: " + (work / "ffmpeg.log").read_text(errors="replace")[-600:])
    out_part.replace(out_final)
    prog(1.0, f"{label} Selesai")
    return {"video": video, "file": out_final.name, "path": str(out_final), "duration": tl["total_duration"],
            "narration": [b["text"] for b in video["beats"]]}


# --------------------------------------------------------------------------- METADATA_KONTEN.md

def write_metadata(outdir: Path, results: list) -> None:
    lines = ["# METADATA KONTEN - Video Edukasi 3D", "",
             f"Dibuat: {_dt.datetime.now().strftime('%Y-%m-%d %H:%M')}  |  engine v{__version__}", ""]
    for r in results:
        v = r["video"]
        lines += [f"## {v['number']}. {v['title']}", "",
                  f"- File: `{r['file']}`", f"- Durasi: {r['duration']:.1f} detik", f"- Voice: {v['voice']} ({v['rate']})",
                  f"- Jumlah beat: {len(v['beats'])}", "",
                  f"**Judul YouTube:** {v['youtube_title']}", "", "**Deskripsi:**", "", v["description"], "",
                  f"**Hashtag:** {' '.join(v['hashtags'])}", "", "**Narasi:**", ""]
        lines += [f"{i}. {t}" for i, t in enumerate(r["narration"], 1)]
        lines.append("")
    (outdir / "METADATA_KONTEN.md").write_text("\n".join(lines), encoding="utf-8")


# --------------------------------------------------------------------------- main

def parse_only(spec: str, count: int):
    picked = set()
    for part in spec.split(","):
        part = part.strip()
        if not part:
            continue
        m = re.fullmatch(r"(\d+)-(\d+)", part)
        if m:
            picked.update(range(int(m.group(1)), int(m.group(2)) + 1))
        elif part.isdigit():
            picked.add(int(part))
        else:
            raise ValueError(f"--only tidak valid: '{part}'")
    return sorted(i for i in picked if 1 <= i <= count)


def main(argv=None) -> int:
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except Exception:  # noqa: BLE001
            pass
    ap = argparse.ArgumentParser(description="Generator video edukasi vertikal 3D (Edge-TTS + Three.js + Playwright + FFmpeg)")
    ap.add_argument("job", help="file job .py berisi VIDEOS = [...]")
    ap.add_argument("--outdir", required=True, help="folder output .mp4 dan METADATA_KONTEN.md")
    ap.add_argument("--watermark", default="", help="mis. @NamaChannel (kosong = tanpa watermark)")
    ap.add_argument("--default-voice", default=DEFAULT_VOICE, help="voice Edge-TTS bila video tidak menyebutkan")
    ap.add_argument("--only", default="", help="nomor video yang dirender, mis. 1,3-4 (kosong = semua)")
    ap.add_argument("--fps", type=int, default=FPS)
    ap.add_argument("--preset", default="medium", help="preset x264 (ultrafast..veryslow)")
    ap.add_argument("--three", default=None, help="path three.min.js lokal (opsional, untuk offline)")
    ap.add_argument("--max-seconds", type=float, default=0, help="batasi durasi render (uji cepat)")
    ap.add_argument("--check", action="store_true", help="hanya validasi job lalu keluar")
    args = ap.parse_args(argv)

    job_path = Path(args.job)
    if not job_path.exists():
        fail_fatal(f"File job tidak ditemukan: {job_path}")
    outdir = Path(args.outdir).resolve()
    args.outdir = str(outdir)
    warnings = []
    try:
        raw_videos, defaults = load_job(job_path)
        default_voice = normalize_voice(args.default_voice, DEFAULT_VOICE, warnings.append)
        videos = [normalize_video(r, i, defaults, default_voice, warnings.append) for i, r in enumerate(raw_videos, 1)]
        selected = parse_only(args.only, len(videos)) if args.only else list(range(1, len(videos) + 1))
    except ValueError as exc:
        fail_fatal(str(exc))
    for w in warnings:
        log(f"WARNING: {w}")
    if not selected:
        fail_fatal("Tidak ada video yang dipilih.")

    emit("JOB", len(selected))
    for i in selected:
        v = videos[i - 1]
        log(f"  #{i} {v['title']} - {v['voice']} - {len(v['beats'])} beat")
    if args.check:
        log("Job valid.")
        return 0

    ffmpeg = need_tool("ffmpeg")
    try:
        from playwright.sync_api import sync_playwright
    except ImportError:
        fail_fatal("Paket playwright belum terpasang (pip install playwright).", 2)
    outdir.mkdir(parents=True, exist_ok=True)
    three = ensure_three(args.three)

    results, failed = [], 0
    with sync_playwright() as pw:
        ctx = {"ffmpeg": ffmpeg, "pw": pw, "three": three}
        for k, number in enumerate(selected, 1):
            video = videos[number - 1]
            try:
                res = render_video(video, k, len(selected), args, ctx)
                results.append(res)
                write_metadata(outdir, results)
                emit("VIDEO", number, "done", res["path"])
                log(f"[{k}/{len(selected)}] Selesai: {res['file']}")
            except KeyboardInterrupt:
                raise
            except Exception as exc:  # noqa: BLE001 - satu video gagal tidak menghentikan antrean
                failed += 1
                emit("VIDEO", number, "failed", str(exc)[:300])
                log(f"ERROR [{k}/{len(selected)}] {video['title']}: {exc}")
    emit("DONE", len(results), failed)
    log(f"Selesai: {len(results)} berhasil, {failed} gagal. Folder: {outdir}")
    return 0 if failed == 0 else 3


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(130)
    except SystemExit:
        raise
    except Exception as exc:  # noqa: BLE001
        log(f"ERROR: {exc}")
        sys.exit(1)
