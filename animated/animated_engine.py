#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
animated_engine.py - Clipper98 Animated Studio Engine (Unified KIT + UI Protocol Edition)
2D Flatten Stickman on Stylized 3D Environment + Procedural SFX + WordBoundary Subtitles

Mendukung:
  - Protokol UI Clipper98 (@@JOB, @@VIDEO, @@STAGE, @@PROGRESS, @@DONE) & METADATA_KONTEN.md
  - CLI lengkap: --outdir, --watermark, --default-voice, --only, --index, --fps, --preset, --three, --max-seconds, --check, --list
  - Edge-TTS berurutan + cache (.mp3 + WordBoundary .words.json) + retry anti-1006
  - Built-in KIT Studio Library di browser:
      * KIT.env(tema, opsi)   -> 12 environment 3D stylized + soft shadows (termasuk nordic & sunda)
      * KIT.stickman(opsi)    -> 2D flatten stickman (gender, outfit, facing, lip-sync, pose, expr)
      * KIT.fx                -> smokePuffs, skidMarks, arrow, popIn, shake
      * KIT.cam(...)          -> smoothstep beat camera transitions + wide-angle framing
      * KIT.sfx(name)         -> procedural / lokal SFX trigger
      * KIT.mat               -> prebuilt stylized Three.js materials
  - Pencahayaan 3 titik + HemisphereLight + ACESFilmicToneMapping + PCFSoftShadowMap
  - Subtitle rounded-bold dinamis (White / #FACC15 Yellow / #FB7185 Coral) tanpa HUD clutter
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
import site
import subprocess
import sys
import time
import urllib.request
import wave
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

__version__ = "2.1.0"

W, H, FPS = 1080, 1920, 30
THREE_VERSION = "0.149.0"
THREE_URLS = [
    f"https://cdn.jsdelivr.net/npm/three@{THREE_VERSION}/build/three.min.js",
    f"https://unpkg.com/three@{THREE_VERSION}/build/three.min.js",
    "https://cdnjs.cloudflare.com/ajax/libs/three.js/r128/three.min.js",
]
DEFAULT_VOICE = "id-ID-ArdiNeural"
VOICE_ALIASES = {"ardi": "id-ID-ArdiNeural", "gadis": "id-ID-GadisNeural"}
VOICE_RE = re.compile(r"^[a-z]{2,3}-[A-Z]{2}-[A-Za-z]+Neural$")

ENV_THEMES = [
    "sunda", "nordic", "hill_track", "road", "snow_town", "forest_mist",
    "space", "canal_city", "runway", "lab", "room", "workshop",
]
SCENE_ALIASES = {
    "planet": "space", "sphere": "space", "earth": "space", "galaxy": "space", "stars": "space",
    "fjord": "nordic", "pine": "nordic", "cabin": "nordic", "arctic": "nordic", "scandi": "nordic",
    "parahyangan": "sunda", "imah": "sunda", "kampung": "sunda", "village": "sunda",
    "atom": "lab", "molecule": "lab", "dna": "lab", "helix": "lab",
    "cube": "workshop", "crystal": "workshop", "knot": "workshop", "bars": "lab", "chart": "lab",
    "wave": "forest_mist", "network": "room", "mountain": "hill_track", "track": "hill_track",
}
PALETTE = ["#FACC15", "#38BDF8", "#9EC5AB", "#FB7185", "#C7B8EA", "#F2CC8F"]
LEAD, GAP, TAIL = 0.25, 0.30, 0.55

ENGINE_DIR = Path(__file__).resolve().parent
SFX_DIR = ENGINE_DIR / "sfx"
BGM_DIR = ENGINE_DIR / "bgm"


# --------------------------------------------------------------------------- optional numpy

def _load_numpy():
    try:
        import numpy as _np
        return _np
    except ImportError:
        try:
            user_sp = site.getusersitepackages()
            if user_sp and os.path.isdir(user_sp) and user_sp not in sys.path:
                sys.path.append(user_sp)
                import numpy as _np
                return _np
        except Exception:
            pass
    return None


np = _load_numpy()


# --------------------------------------------------------------------------- util & protokol UI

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


def slugify(text: str, limit: int = 56) -> str:
    clean = re.sub(r"#\w+", "", text).strip()
    s = re.sub(r"[^A-Za-z0-9]+", "_", clean).strip("_")
    return (s[:limit].strip("_") or "animated_short")


def valid_hex(h) -> bool:
    return isinstance(h, str) and re.fullmatch(r"#?[0-9a-fA-F]{6}|#?[0-9a-fA-F]{3}", h.strip() or "") is not None


def norm_hex(h: str) -> str:
    h = h.strip().lstrip("#")
    if len(h) == 3:
        h = "".join(c * 2 for c in h)
    return "#" + h.upper()


# --------------------------------------------------------------------------- job file (data-only AST)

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
        return "+4%"
    if isinstance(value, (int, float)):
        return f"{int(round(value)):+d}%"
    m = re.fullmatch(r"\s*([+-]?)(\d{1,3})\s*%?\s*", str(value))
    if not m:
        return "+4%"
    sign = "-" if m.group(1) == "-" else "+"
    return f"{sign}{m.group(2)}%"


def normalize_pitch(value) -> str:
    if value is None or value == "":
        return "+0Hz"
    if isinstance(value, (int, float)):
        return f"{int(round(value)):+d}Hz"
    m = re.fullmatch(r"\s*([+-]?)(\d{1,3})\s*(?:Hz|hz)?\s*", str(value))
    if not m:
        return "+0Hz"
    sign = "-" if m.group(1) == "-" else "+"
    return f"{sign}{m.group(2)}Hz"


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
    pitch = normalize_pitch(merged.get("pitch"))

    raw_beats = merged.get("beats") or merged.get("segments") or merged.get("scenes") or merged.get("sentences") or merged.get("kalimat")
    if not raw_beats:
        script = merged.get("script") or merged.get("narration") or merged.get("narasi")
        if isinstance(script, str) and script.strip():
            raw_beats = split_sentences(script)
    if not isinstance(raw_beats, list) or not raw_beats:
        raise ValueError(f"Video #{number} ('{title}') tidak punya beats/kalimat")

    accent = norm_hex(merged["accent"]) if valid_hex(merged.get("accent")) else PALETTE[(number - 1) % len(PALETTE)]
    default_env = str(merged.get("env") or merged.get("environment") or "").strip().lower()
    default_env = SCENE_ALIASES.get(default_env, default_env)
    if default_env not in ENV_THEMES:
        default_env = ""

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

        raw_scene = str(rb.get("scene") or rb.get("env") or rb.get("visual") or default_env or "").strip().lower()
        mapped_scene = SCENE_ALIASES.get(raw_scene, raw_scene)
        if mapped_scene not in ENV_THEMES:
            mapped_scene = default_env or ENV_THEMES[(i + number - 1) % len(ENV_THEMES)]

        sfx_list = []
        raw_sfx = rb.get("sfx")
        if isinstance(raw_sfx, str) and raw_sfx.strip():
            sfx_list.append({"at": 0.05, "name": raw_sfx.strip()})
        elif isinstance(raw_sfx, list):
            for ev in raw_sfx:
                if isinstance(ev, str) and ev.strip():
                    sfx_list.append({"at": 0.05, "name": ev.strip()})
                elif isinstance(ev, dict):
                    sfx_list.append({"at": float(ev.get("at", 0.05)), "name": str(ev.get("name", "whoosh"))})

        values = rb.get("values")
        values = [float(v) for v in values if isinstance(v, (int, float))] if isinstance(values, list) else []

        beats.append({
            "text": text,
            "scene": mapped_scene,
            "raw_scene": raw_scene,
            "label": str(rb.get("label") or rb.get("caption") or "").strip()[:48],
            "color": norm_hex(rb["color"]) if valid_hex(rb.get("color")) else "",
            "values": values,
            "pose": str(rb.get("pose") or "").strip().lower(),
            "expr": str(rb.get("expr") or rb.get("expression") or "").strip().lower(),
            "facing": str(rb.get("facing") or "").strip().lower(),
            "cam": rb.get("cam") if isinstance(rb.get("cam"), list) and len(rb.get("cam")) >= 3 else None,
            "sfx": sfx_list,
        })

    tags = merged.get("hashtags") or merged.get("tags") or ["#shorts", "#edukasi", "#kamuharustau"]
    if isinstance(tags, str):
        tags = tags.split()
    tags = [t if str(t).startswith("#") else "#" + str(t) for t in tags]
    desc = str(merged.get("description") or merged.get("youtube_description") or "").strip()
    if not desc:
        desc = " ".join(b["text"] for b in beats[:2])

    scene_js = merged.get("scene_js")
    if scene_js is not None and not isinstance(scene_js, str):
        scene_js = None

    return {
        "number": number,
        "title": title,
        "youtube_title": str(merged.get("youtube_title") or title).strip()[:100],
        "voice": voice,
        "rate": rate,
        "pitch": pitch,
        "accent": accent,
        "bgm": str(merged.get("bgm") or "none").strip().lower(),
        "target_market": str(merged.get("target_market") or "ID").strip(),
        "stickman": merged.get("stickman") if isinstance(merged.get("stickman"), dict) else {},
        "scene_js": scene_js,
        "beats": beats,
        "hashtags": tags,
        "description": desc[:4800],
    }


def build_manifest_list_json(videos: list) -> str:
    items = []
    for idx, vid in enumerate(videos):
        beats = vid["beats"]
        total_words = sum(len(b["text"].split()) for b in beats)
        est_dur = round(max(5.0, (total_words / 2.65) + len(beats) * 0.30), 2)
        slug = slugify(vid["title"])
        b_cnt = len(beats)
        items.append({
            "index": idx,
            "id": idx,
            "title": vid["title"],
            "voice": vid["voice"],
            "rate": vid["rate"],
            "pitch": vid["pitch"],
            "bgm": vid["bgm"],
            "accent": vid["accent"],
            "description": vid["description"],
            "tags": vid["hashtags"],
            "target_market": vid["target_market"],
            "market": vid["target_market"],
            "language": "id-ID" if vid["target_market"].upper() == "ID" else "en-US",
            "lang": vid["target_market"].lower(),
            "beats": b_cnt,
            "beat_count": b_cnt,
            "beats_count": b_cnt,
            "segments": b_cnt,
            "segment_count": b_cnt,
            "segments_count": b_cnt,
            "duration": est_dur,
            "duration_seconds": est_dur,
            "est_duration": est_dur,
            "estimated_duration": est_dur,
            "slug": slug,
            "filename": f"{idx + 1:02d}_{slug}.mp4",
            "status": "Ready",
        })
    return json.dumps(items, ensure_ascii=False)


# --------------------------------------------------------------------------- ffmpeg & ffprobe helpers

def find_ffmpeg_bins():
    ffmpeg = shutil.which("ffmpeg")
    ffprobe = shutil.which("ffprobe")
    if not ffmpeg:
        local_ff = Path(os.environ.get("LOCALAPPDATA", "")) / "Clipper98" / "ffmpeg" / "ffmpeg.exe"
        if local_ff.exists():
            ffmpeg = str(local_ff)
            fp_cand = local_ff.with_name("ffprobe.exe")
            if fp_cand.exists():
                ffprobe = str(fp_cand)
    if not ffmpeg:
        fail_fatal("FFmpeg tidak ditemukan di PATH. Pasang FFmpeg lewat tombol SETUP di Clipper98.", 2)
    return ffmpeg, ffprobe


def media_duration(path: Path, ffmpeg_bin: str, ffprobe_bin: str | None) -> float:
    if ffprobe_bin:
        r = subprocess.run(
            [ffprobe_bin, "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", str(path)],
            capture_output=True, text=True, **no_window()
        )
        try:
            d = float(r.stdout.strip())
            if d > 0:
                return d
        except ValueError:
            pass
    r = subprocess.run([ffmpeg_bin, "-hide_banner", "-i", str(path)], capture_output=True, text=True, **no_window())
    m = re.search(r"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", r.stderr)
    if not m:
        raise RuntimeError(f"Tidak bisa membaca durasi audio: {path.name}")
    return int(m.group(1)) * 3600 + int(m.group(2)) * 60 + float(m.group(3))


# --------------------------------------------------------------------------- edge-tts + WordBoundary + cache

def synth_all(beats, voice: str, rate: str, pitch: str, cache_dir: Path, work: Path, on_progress) -> list:
    try:
        import edge_tts
    except ImportError:
        fail_fatal("Paket edge-tts belum terpasang (pip install edge-tts).", 2)
    cache_dir.mkdir(parents=True, exist_ok=True)
    total = len(beats)
    all_word_events = [[] for _ in range(total)]

    async def run():
        sem = asyncio.Semaphore(1)
        done = 0

        async def one(i, b):
            nonlocal done
            tts_text = re.sub(r"\s+", " ", b["text"].replace(",", " ")).strip()
            key = hashlib.sha1(f"{voice}|{rate}|{pitch}|{tts_text}".encode("utf-8")).hexdigest()[:24]
            cached_mp3 = cache_dir / f"{key}.mp3"
            cached_words = cache_dir / f"{key}.words.json"

            if not (cached_mp3.exists() and cached_mp3.stat().st_size > 1024):
                async with sem:
                    last = None
                    for attempt in range(1, 5):
                        try:
                            tmp_mp3 = cache_dir / f"{key}.part"
                            word_events = []
                            comm = edge_tts.Communicate(text=tts_text, voice=voice, rate=rate, pitch=pitch)
                            with open(tmp_mp3, "wb") as f:
                                async for chunk in comm.stream():
                                    if chunk["type"] == "audio":
                                        f.write(chunk["data"])
                                    elif chunk["type"] == "WordBoundary":
                                        offset_s = chunk["offset"] / 10_000_000.0
                                        dur_s = chunk["duration"] / 10_000_000.0
                                        word_events.append({
                                            "word": chunk["text"],
                                            "start": offset_s,
                                            "end": offset_s + dur_s,
                                        })
                            if not tmp_mp3.exists() or tmp_mp3.stat().st_size < 1024:
                                raise RuntimeError("audio kosong")
                            tmp_mp3.replace(cached_mp3)
                            cached_words.write_text(json.dumps(word_events, ensure_ascii=False), encoding="utf-8")
                            last = None
                            await asyncio.sleep(0.35)
                            break
                        except Exception as exc:  # noqa: BLE001
                            last = exc
                            await asyncio.sleep(1.8 * attempt)
                    if last is not None:
                        raise RuntimeError(f"Edge-TTS gagal untuk kalimat {i + 1}: {last}")

            shutil.copyfile(cached_mp3, work / f"beat_{i:03d}.mp3")
            if cached_words.exists():
                try:
                    all_word_events[i] = json.loads(cached_words.read_text(encoding="utf-8"))
                except Exception:  # noqa: BLE001
                    all_word_events[i] = []
            done += 1
            on_progress(done, total)

        for i, b in enumerate(beats):
            await one(i, b)

    with ThreadPoolExecutor(max_workers=1) as pool:
        pool.submit(lambda: asyncio.run(run())).result()

    return all_word_events


# --------------------------------------------------------------------------- timeline + dynamic rounded subtitles

CORAL_KW = re.compile(
    r"^(\d+|satu|dua|tiga|empat|lima|enam|tujuh|delapan|sembilan|sepuluh|ratus|ribu|juta|persen|derajat|"
    r"meledak|gagal|hancur|bahaya|ekstrem|beku|salju|gempa|patah|selip|panas|meleleh|tanpa|tidak|bukan|tahan|lentur)$",
    re.IGNORECASE,
)


def build_word_chunks(text: str, word_events: list, beat_speak_dur: float, mode: str = "hud") -> list:
    raw_words = [w.strip() for w in text.split() if w.strip()]
    if not raw_words:
        return []

    timings = []
    if len(word_events) >= max(1, int(len(raw_words) * 0.6)):
        for idx, w in enumerate(raw_words):
            ev_idx = min(idx, len(word_events) - 1)
            st = word_events[ev_idx]["start"]
            en = word_events[ev_idx]["end"]
            if idx > 0 and st < timings[-1][1]:
                st = timings[-1][1]
            en = max(st + 0.12, en)
            timings.append((w, st, en))
        scale = beat_speak_dur / max(0.2, timings[-1][2])
        timings = [(w, st * scale, en * scale) for w, st, en in timings]
    else:
        weights = [max(2, len(re.sub(r"\W+", "", w))) for w in raw_words]
        total_w = float(sum(weights)) or 1.0
        cur = 0.0
        for w, wt in zip(raw_words, weights):
            seg = (wt / total_w) * beat_speak_dur
            timings.append((w, cur, cur + seg))
            cur += seg

    chunks = []
    i = 0
    while i < len(timings):
        if mode == "word":
            take = 1
        else:
            take = 2
            if i + 2 < len(timings) and len(timings[i][0]) + len(timings[i + 1][0]) + len(timings[i + 2][0]) <= 18:
                take = 3
            if re.search(r"[.!?]$", timings[i][0]):
                take = 1
            elif i + 1 < len(timings) and re.search(r"[.!?]$", timings[i + 1][0]):
                take = 2

        slice_items = timings[i: i + take]
        chunk_start = slice_items[0][1]
        chunk_end = slice_items[-1][2]
        words_meta = []
        has_highlight = False
        for idx_in_chunk, (w, wst, wen) in enumerate(slice_items):
            clean_tok = re.sub(r"[^\w\-]", "", w)
            if CORAL_KW.match(clean_tok):
                role = "coral"
                has_highlight = True
            elif not has_highlight and (len(clean_tok) >= 6 or idx_in_chunk == len(slice_items) - 1):
                role = "yellow"
                has_highlight = True
            else:
                role = "white"
            words_meta.append({"text": w, "start": round(wst, 4), "end": round(wen, 4), "role": role})

        chunks.append({
            "text": " ".join(w["text"] for w in words_meta),
            "start": round(chunk_start, 4),
            "end": round(chunk_end, 4),
            "words": words_meta,
        })
        i += take

    return chunks


def build_timeline(video: dict, durations: list, all_word_events: list, fps: int = FPS, sub_mode: str = "hud") -> dict:
    t, beats, preset_sfx = 0.0, [], []
    last = len(video["beats"]) - 1
    for i, (b, d) in enumerate(zip(video["beats"], durations)):
        lead = LEAD if i == 0 else 0.0
        s_start = t + lead
        s_end = s_start + d
        slot_end = s_end + (TAIL if i == last else GAP)

        chunks = build_word_chunks(b["text"], all_word_events[i], d, mode=sub_mode)
        for ch in chunks:
            ch["start"] = round(ch["start"] + s_start, 4)
            ch["end"] = round(ch["end"] + s_start, 4)
            for wm in ch["words"]:
                wm["start"] = round(wm["start"] + s_start, 4)
                wm["end"] = round(wm["end"] + s_start, 4)

        for ev in b.get("sfx", []):
            preset_sfx.append({
                "t": round(s_start + float(ev.get("at", 0.05)), 4),
                "name": str(ev.get("name", "whoosh")),
            })

        beats.append({
            "index": i,
            "text": b["text"],
            "scene": b["scene"],
            "raw_scene": b["raw_scene"],
            "label": b["label"],
            "color": b["color"],
            "values": b["values"],
            "pose": b["pose"],
            "expr": b["expr"],
            "facing": b["facing"],
            "cam": b["cam"],
            "audio": f"beat_{i:03d}.mp3",
            "audio_duration": round(d, 4),
            "start": round(t, 4),
            "speech_start": round(s_start, 4),
            "speech_end": round(s_end, 4),
            "end": round(slot_end, 4),
            "chunks": chunks,
        })
        t = slot_end

    total = round(t, 4)
    return {
        "version": 2,
        "title": video["title"],
        "voice": video["voice"],
        "rate": video["rate"],
        "pitch": video["pitch"],
        "accent": video["accent"],
        "stickman": video["stickman"],
        "width": W,
        "height": H,
        "fps": fps,
        "total_duration": total,
        "total_frames": int(math.ceil(total * fps)),
        "seed": video["number"] * 31,
        "beats": beats,
        "preset_sfx": preset_sfx,
    }


# --------------------------------------------------------------------------- PROCEDURAL SFX & AUDIO MIXING

def _synth_samples(name: str, sr: int = 44100) -> bytes:
    key = name.lower().strip()
    seed = abs(hash(key)) % (2**31)

    if np is not None:
        rng = np.random.default_rng(seed)
        if key in ("whoosh", "swipe"):
            dur = 0.34
            t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
            u = t / dur
            env = np.sin(np.pi * u) ** 1.6
            wn = rng.standard_normal(t.shape[0]).astype(np.float32)
            kernel = np.ones(18, dtype=np.float32) / 18.0
            lp = np.convolve(wn, kernel, mode="same")
            tone = 0.35 * np.sin(2.0 * np.pi * (140.0 + 420.0 * u) * t)
            sig = (lp * 2.2 + tone) * env * 0.42
        elif key in ("pop", "bubble"):
            dur = 0.14
            t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
            u = t / dur
            env = np.exp(-t * 28.0)
            sig = np.sin(2.0 * np.pi * (320.0 + 780.0 * u) * t) * env * 0.48
        elif key in ("thud", "bonk"):
            dur = 0.28
            t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
            env = np.exp(-t * 16.0)
            freq = 145.0 * np.exp(-t * 7.5) + 42.0
            sig = np.sin(2.0 * np.pi * freq * t) * env * 0.65
        elif key in ("crash", "boom", "quake"):
            dur = 0.65
            t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
            env = np.exp(-t * 5.5)
            wn = rng.standard_normal(t.shape[0]).astype(np.float32)
            sub = np.sin(2.0 * np.pi * (85.0 * np.exp(-t * 4.0) + 32.0) * t)
            sig = (wn * 0.55 + sub * 0.85) * env * 0.55
        elif key in ("saw", "ratchet", "hammer", "wood"):
            dur = 0.36
            t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
            pulse = (np.sin(2.0 * np.pi * 24.0 * t) > 0.0).astype(np.float32)
            env = np.exp(-t * 4.5) * (0.35 + 0.65 * pulse)
            sq = np.where(np.sin(2.0 * np.pi * 220.0 * t) >= 0.0, 1.0, -1.0).astype(np.float32)
            wn = rng.standard_normal(t.shape[0]).astype(np.float32)
            sig = (sq * 0.3 + wn * 0.35) * env * 0.38
        else:
            dur = 0.55
            t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
            env = np.exp(-t * 6.5)
            sig = (0.65 * np.sin(2.0 * np.pi * 1046.5 * t) + 0.35 * np.sin(2.0 * np.pi * 1567.98 * t)) * env * 0.42
        return np.clip(sig * 32767.0, -32768, 32767).astype(np.int16).tobytes()

    # Pure-Python fallback bila numpy belum terpasang
    dur = 0.35
    n = int(sr * dur)
    buf = bytearray()
    for i in range(n):
        t = i / float(sr)
        env = math.exp(-t * 8.0)
        val = (0.65 * math.sin(2.0 * math.pi * 880.0 * t) + 0.35 * math.sin(2.0 * math.pi * 1320.0 * t)) * env * 0.42
        iv = max(-32768, min(32767, int(round(val * 32767.0))))
        buf += iv.to_bytes(2, "little", signed=True)
    return bytes(buf)


def resolve_sfx_file(name: str, work_dir: Path) -> Path:
    clean = re.sub(r"[^a-zA-Z0-9_\-]", "", name.lower()) or "whoosh"
    if SFX_DIR.exists():
        for ext in (".wav", ".mp3", ".ogg"):
            cand = SFX_DIR / f"{clean}{ext}"
            if cand.exists():
                return cand
    gen = work_dir / f"sfx_{clean}.wav"
    if not gen.exists():
        pcm_bytes = _synth_samples(clean, 44100)
        with wave.open(str(gen), "wb") as wf:
            wf.setnchannels(1)
            wf.setsampwidth(2)
            wf.setframerate(44100)
            wf.writeframes(pcm_bytes)
    return gen


def build_mixed_audio(tl: dict, sfx_events: list, bgm_mood: str, work: Path, ffmpeg: str) -> Path:
    total_dur = tl["total_duration"]
    merged = sorted(sfx_events, key=lambda x: x["t"])
    dedup = []
    for ev in merged:
        if 0.0 <= ev["t"] <= total_dur - 0.1:
            if not dedup or abs(ev["t"] - dedup[-1]["t"]) >= 0.22 or ev["name"] != dedup[-1]["name"]:
                dedup.append(ev)
    dedup = dedup[:24]

    cmd = [ffmpeg, "-y", "-hide_banner", "-loglevel", "error"]
    for b in tl["beats"]:
        cmd += ["-i", b["audio"]]
    sfx_start_idx = len(tl["beats"])
    for ev in dedup:
        sfx_path = resolve_sfx_file(ev["name"], work)
        cmd += ["-i", sfx_path.name if sfx_path.parent == work else str(sfx_path)]

    bgm_file = None
    if bgm_mood and bgm_mood != "none" and BGM_DIR.exists():
        for ext in (".mp3", ".wav", ".ogg"):
            cand = BGM_DIR / f"{bgm_mood}{ext}"
            if cand.exists():
                bgm_file = cand
                break
    bgm_idx = sfx_start_idx + len(dedup)
    if bgm_file:
        cmd += ["-i", str(bgm_file)]

    fc = []
    for i, b in enumerate(tl["beats"]):
        lead_ms = int(round((b["speech_start"] - b["start"]) * 1000))
        slot = b["end"] - b["start"]
        chain = f"[{i}:a]aresample=44100,aformat=sample_fmts=fltp:channel_layouts=stereo"
        if lead_ms > 0:
            chain += f",adelay={lead_ms}|{lead_ms}"
        chain += f",apad=whole_dur={slot:.3f},atrim=0:{slot:.3f},asetpts=PTS-STARTPTS[a{i}]"
        fc.append(chain)
    fc.append("".join(f"[a{i}]" for i in range(len(tl["beats"]))) + f"concat=n={len(tl['beats'])}:v=0:a=1[vo_raw]")
    fc.append("[vo_raw]highpass=f=85,lowpass=f=9000,acompressor=threshold=-18dB:ratio=2.8:attack=10:release=120[vo]")

    mix_inputs = ["[vo]"]
    for j, ev in enumerate(dedup):
        in_idx = sfx_start_idx + j
        delay_ms = max(0, int(round(ev["t"] * 1000)))
        fc.append(f"[{in_idx}:a]aresample=44100,aformat=sample_fmts=fltp:channel_layouts=stereo,volume=0.32,adelay={delay_ms}|{delay_ms}[s{j}]")
        mix_inputs.append(f"[s{j}]")

    if bgm_file:
        fc.append(f"[{bgm_idx}:a]aresample=44100,aformat=sample_fmts=fltp:channel_layouts=stereo,aloop=loop=-1:size=2e+09,atrim=0:{total_dur:.3f},volume=0.11[bgm]")
        mix_inputs.append("[bgm]")

    fc.append(
        "".join(mix_inputs)
        + f"amix=inputs={len(mix_inputs)}:duration=first:normalize=0,loudnorm=I=-16:TP=-1.5:LRA=9[aout]"
    )

    out_wav = work / "final_mix.wav"
    cmd += ["-filter_complex", ";".join(fc), "-map", "[aout]", "-t", f"{total_dur:.3f}", "-ar", "44100", "-ac", "2", str(out_wav)]
    subprocess.run(cmd, cwd=str(work), check=True, **no_window())
    return out_wav


# --------------------------------------------------------------------------- KIT STUDIO LIBRARY + STAGE HTML

KIT_RUNTIME_JS = r"""
window.__SFX_EVENTS__ = [];
window.__CUR_TIME__ = 0.0;

function smoothstep(edge0, edge1, x) {
  var t = Math.max(0, Math.min(1, (x - edge0) / (edge1 - edge0)));
  return t * t * (3 - 2 * t);
}

function buildKIT(THREE, scene, root, camera) {
  var KIT = {};

  KIT.mat = {
    steel: new THREE.MeshStandardMaterial({ color: 0x94A3B8, metalness: 0.78, roughness: 0.25 }),
    darkSteel: new THREE.MeshStandardMaterial({ color: 0x334155, metalness: 0.72, roughness: 0.35 }),
    wood: new THREE.MeshStandardMaterial({ color: 0xB45309, roughness: 0.82, metalness: 0.05 }),
    darkWood: new THREE.MeshStandardMaterial({ color: 0x5C2D0C, roughness: 0.85, metalness: 0.05 }),
    bamboo: new THREE.MeshStandardMaterial({ color: 0xD9A05B, roughness: 0.76, metalness: 0.04 }),
    ijuk: new THREE.MeshStandardMaterial({ color: 0x1E242B, roughness: 0.92, metalness: 0.02 }),
    stone: new THREE.MeshStandardMaterial({ color: 0x64748B, roughness: 0.88, metalness: 0.06 }),
    concrete: new THREE.MeshStandardMaterial({ color: 0x64748B, roughness: 0.9, metalness: 0.05 }),
    glass: new THREE.MeshStandardMaterial({ color: 0x38BDF8, transparent: true, opacity: 0.36, roughness: 0.15 }),
    rubber: new THREE.MeshStandardMaterial({ color: 0x0F172A, roughness: 0.85, metalness: 0.05 }),
    gold: new THREE.MeshStandardMaterial({ color: 0xF59E0B, emissive: 0xD97706, emissiveIntensity: 0.3, metalness: 0.75, roughness: 0.22 }),
    red: new THREE.MeshStandardMaterial({ color: 0xEF4444, roughness: 0.55 }),
    blue: new THREE.MeshStandardMaterial({ color: 0x3B82F6, roughness: 0.55 }),
    green: new THREE.MeshStandardMaterial({ color: 0x10B981, roughness: 0.55 }),
    yellow: new THREE.MeshStandardMaterial({ color: 0xFACC15, roughness: 0.5 }),
    white: new THREE.MeshStandardMaterial({ color: 0xF8FAFC, roughness: 0.6 })
  };

  KIT.sfx = function (name) {
    window.__SFX_EVENTS__.push({ t: Number(window.__CUR_TIME__.toFixed(4)), name: String(name || "whoosh") });
  };

  KIT.cam = function (cam, camKeys, beat, beatT, t, lookAtPt) {
    if (!camKeys || !camKeys.length) return;
    var i1 = Math.min(beat, camKeys.length - 1);
    var i0 = Math.max(0, i1 - 1);
    var p0 = camKeys[i0];
    var p1 = camKeys[i1];
    var k = smoothstep(0, 0.95, beatT);
    var targetZ = p0[2] + (p1[2] - p0[2]) * k;
    var wideZ = Math.max(targetZ * 1.28, 5.4);
    cam.position.set(
      (p0[0] + (p1[0] - p0[0]) * k) * 1.12 + Math.sin(t * 0.72) * 0.06,
      (p0[1] + (p1[1] - p0[1]) * k) + 0.25 + Math.cos(t * 0.58) * 0.04,
      wideZ
    );
    var la = lookAtPt || [0, -0.15, -0.35];
    cam.lookAt(la[0], la[1], la[2]);
  };

  KIT.env = function (tema, opsi) {
    opsi = opsi || {};
    var envGroup = new THREE.Group();
    scene.add(envGroup);
    var floorY = -0.75;

    function addToonBox(w, h, d, colorHex, x, y, z, edgeHex) {
      var mesh = new THREE.Mesh(
        new THREE.BoxGeometry(w, h, d),
        new THREE.MeshStandardMaterial({ color: colorHex, roughness: 0.80, metalness: 0.06 })
      );
      mesh.position.set(x, y, z);
      mesh.castShadow = true;
      mesh.receiveShadow = true;
      if (edgeHex !== false) {
        var edges = new THREE.EdgesGeometry(mesh.geometry);
        var line = new THREE.LineSegments(edges, new THREE.LineBasicMaterial({ color: edgeHex || 0x0F172A }));
        mesh.add(line);
      }
      envGroup.add(mesh);
      return mesh;
    }

    var bgHex = 0x1E293B;
    var fogHex = 0x1E293B;
    var fogDensity = 0.05;

    if (tema === "sunda") {
      bgHex = 0x7DD3FC;
      fogHex = 0xBAE6FD;
      fogDensity = 0.036;
      addToonBox(10.0, 0.32, 11.0, 0x4ADE80, 0, floorY - 0.16, -1.5, 0x15803D);
      addToonBox(2.8, 0.04, 10.5, 0xD6B88D, 0, floorY + 0.01, -1.5, 0x78350F);

      /* Gunung Parahyangan di latar belakang */
      var mtnMat = new THREE.MeshStandardMaterial({ color: 0x16A34A, roughness: 0.88, flatShading: true });
      [[-2.5, 0.15, -5.2, 2.3, 3.2], [2.4, 0.0, -5.6, 2.1, 2.9], [0.1, 0.35, -6.5, 2.9, 3.8]].forEach(function (m) {
        var cone = new THREE.Mesh(new THREE.ConeGeometry(m[3], m[4], 7), mtnMat);
        cone.position.set(m[0], m[1], m[2]);
        cone.castShadow = true;
        cone.receiveShadow = true;
        envGroup.add(cone);
      });

      /* Imah Panggung Sunda (Batu Umpak + Tiang Kayu + Bilik Bambu + Atap Julang Ngapak/Ijuk) */
      var house = new THREE.Group();
      house.position.set(-0.62, floorY, -0.65);
      var umpakCoords = [[-0.85, -0.55], [0.85, -0.55], [-0.85, 0.55], [0.85, 0.55]];
      umpakCoords.forEach(function (uc) {
        var umpak = new THREE.Mesh(new THREE.CylinderGeometry(0.11, 0.15, 0.16, 8), KIT.mat.stone);
        umpak.position.set(uc[0], 0.08, uc[1]);
        umpak.castShadow = true;
        umpak.receiveShadow = true;
        house.add(umpak);

        var tiang = new THREE.Mesh(new THREE.BoxGeometry(0.11, 0.42, 0.11), KIT.mat.darkWood);
        tiang.position.set(uc[0], 0.35, uc[1]);
        tiang.castShadow = true;
        house.add(tiang);
      });

      var lantai = new THREE.Mesh(new THREE.BoxGeometry(2.05, 0.10, 1.45), KIT.mat.wood);
      lantai.position.set(0, 0.58, 0);
      lantai.castShadow = true;
      lantai.receiveShadow = true;
      house.add(lantai);

      var bilik = new THREE.Mesh(new THREE.BoxGeometry(1.85, 0.92, 1.25), KIT.mat.bamboo);
      bilik.position.set(0, 1.08, 0);
      bilik.castShadow = true;
      bilik.receiveShadow = true;
      var bilikEdges = new THREE.LineSegments(new THREE.EdgesGeometry(bilik.geometry), new THREE.LineBasicMaterial({ color: 0x451A03 }));
      bilik.add(bilikEdges);
      house.add(bilik);

      var pintu = new THREE.Mesh(new THREE.BoxGeometry(0.36, 0.68, 0.06), KIT.mat.darkWood);
      pintu.position.set(0.35, 0.98, 0.64);
      house.add(pintu);

      var atap = new THREE.Mesh(new THREE.ConeGeometry(1.58, 0.78, 4), KIT.mat.ijuk);
      atap.position.set(0, 1.92, 0);
      atap.rotation.y = Math.PI / 4;
      atap.castShadow = true;
      house.add(atap);

      envGroup.add(house);
      envGroup.userData.house = house;
    } else if (tema === "nordic") {
      bgHex = 0x162232;
      fogHex = 0x1E2F44;
      fogDensity = 0.042;
      addToonBox(10.0, 0.32, 11.0, 0xDCE6EF, 0, floorY - 0.16, -1.5, 0x94A3B8);
      var rockMat = new THREE.MeshStandardMaterial({ color: 0x3A4756, roughness: 0.85, flatShading: true });
      var pineMat = new THREE.MeshStandardMaterial({ color: 0x2F5E4E, roughness: 0.80, flatShading: true });
      [[-1.8, 0.3, -3.6, 1.3, 2.4], [1.9, 0.1, -4.0, 1.1, 2.0]].forEach(function (pk) {
        var m = new THREE.Mesh(new THREE.ConeGeometry(pk[3], pk[4], 6), rockMat);
        m.position.set(pk[0], pk[1], pk[2]);
        m.castShadow = true;
        m.receiveShadow = true;
        envGroup.add(m);
      });
      [[-1.4, -1.8], [1.45, -2.0], [-0.9, -3.2], [1.0, -3.4]].forEach(function (tp) {
        var tr = new THREE.Mesh(new THREE.CylinderGeometry(0.08, 0.11, 0.6, 6), KIT.mat.darkWood);
        tr.position.set(tp[0], floorY + 0.3, tp[1]);
        var cn = new THREE.Mesh(new THREE.ConeGeometry(0.48, 1.35, 7), pineMat);
        cn.position.set(tp[0], floorY + 1.1, tp[1]);
        tr.castShadow = true;
        cn.castShadow = true;
        envGroup.add(tr, cn);
      });
    } else if (tema === "hill_track" || tema === "road") {
      bgHex = 0x7DD3FC;
      fogHex = 0xBAE6FD;
      fogDensity = 0.04;
      addToonBox(9.0, 0.3, 10.0, 0x4ADE80, 0, floorY - 0.15, -1.5, 0x15803D);
      var trackColor = (tema === "hill_track") ? 0xD97706 : 0x334155;
      addToonBox(2.2, 0.04, 10.0, trackColor, 0, floorY + 0.01, -1.5, 0x0F172A);
      var hillMat = new THREE.MeshStandardMaterial({ color: 0x22C55E, roughness: 0.85 });
      [[-2.2, -0.2, -4.5, 1.8], [2.4, -0.1, -5.2, 2.1], [0.2, -0.35, -6.0, 2.4]].forEach(function (h) {
        var dome = new THREE.Mesh(new THREE.SphereGeometry(h[3], 14, 10), hillMat);
        dome.position.set(h[0], h[1], h[2]);
        dome.receiveShadow = true;
        envGroup.add(dome);
      });
    } else if (tema === "snow_town") {
      bgHex = 0x1E293B;
      fogHex = 0x334155;
      fogDensity = 0.055;
      addToonBox(8.5, 0.3, 10.0, 0xF1F5F9, 0, floorY - 0.15, -1.5, 0x94A3B8);
      addToonBox(2.2, 0.04, 10.0, 0x1E293B, 0, floorY + 0.01, -1.5, 0x0F172A);
      [[-1.85, -0.15, -3.2, 0xDC2626], [1.9, -0.1, -3.6, 0x2563EB]].forEach(function (hs) {
        addToonBox(1.1, 1.2, 1.1, hs[3], hs[0], hs[1], hs[2], 0x0F172A);
        var roof = new THREE.Mesh(
          new THREE.ConeGeometry(0.95, 0.65, 4),
          new THREE.MeshStandardMaterial({ color: 0xF8FAFC, roughness: 0.7 })
        );
        roof.position.set(hs[0], hs[1] + 0.92, hs[2]);
        roof.rotation.y = Math.PI / 4;
        roof.castShadow = true;
        envGroup.add(roof);
      });
    } else if (tema === "forest_mist") {
      bgHex = 0x162629;
      fogHex = 0x1E3A3A;
      fogDensity = 0.075;
      addToonBox(8.5, 0.3, 10.0, 0x1F3A2E, 0, floorY - 0.15, -1.5, 0x0F172A);
      var trunkMat = new THREE.MeshStandardMaterial({ color: 0x292524, roughness: 0.9 });
      var leafMat = new THREE.MeshStandardMaterial({ color: 0x14532D, roughness: 0.85 });
      [[-1.6, -2.5], [1.65, -2.8], [-1.1, -4.4], [1.25, -4.6], [0.0, -5.5]].forEach(function (tp) {
        var tr = new THREE.Mesh(new THREE.CylinderGeometry(0.14, 0.2, 3.6, 10), trunkMat);
        tr.position.set(tp[0], 1.0, tp[1]);
        tr.castShadow = true;
        var cn = new THREE.Mesh(new THREE.ConeGeometry(0.75, 2.2, 8), leafMat);
        cn.position.set(tp[0], 2.1, tp[1]);
        cn.castShadow = true;
        envGroup.add(tr, cn);
      });
    } else if (tema === "space") {
      bgHex = 0x050816;
      fogHex = 0x050816;
      fogDensity = 0.02;
      addToonBox(4.2, 0.22, 4.2, 0x334155, 0, floorY - 0.11, -0.3, 0x0F172A);
      var starGeo = new THREE.BufferGeometry();
      var starPts = [];
      for (var s = 0; s < 160; s++) {
        starPts.push(Math.sin(s * 12.989) * 6.5, Math.cos(s * 78.233) * 5.0 + 1.0, -3.5 - (s % 7));
      }
      starGeo.setAttribute("position", new THREE.Float32BufferAttribute(starPts, 3));
      envGroup.add(new THREE.Points(starGeo, new THREE.PointsMaterial({ color: 0xF8FAFC, size: 0.04 })));
      var earth = new THREE.Mesh(
        new THREE.SphereGeometry(2.2, 24, 24),
        new THREE.MeshStandardMaterial({ color: 0x0284C7, emissive: 0x0369A1, emissiveIntensity: 0.35 })
      );
      earth.position.set(1.4, -1.6, -5.5);
      envGroup.add(earth);
    } else if (tema === "canal_city") {
      bgHex = 0x93C5FD;
      fogHex = 0xBFDBFE;
      fogDensity = 0.04;
      addToonBox(3.2, 0.28, 8.0, 0x9A3412, -1.6, floorY - 0.14, -1.0, 0x0F172A);
      addToonBox(4.5, 0.16, 8.0, 0x0284C7, 1.5, floorY - 0.22, -1.0, false);
      addToonBox(1.3, 2.2, 1.4, 0xB91C1C, -1.8, 0.35, -3.2, 0x0F172A);
      addToonBox(1.2, 2.5, 1.4, 0xD97706, -0.6, 0.5, -3.8, 0x0F172A);
    } else if (tema === "runway") {
      bgHex = 0x0F172A;
      fogHex = 0x1E293B;
      fogDensity = 0.05;
      addToonBox(4.2, 0.24, 9.5, 0x1E293B, 0, floorY - 0.12, -1.2, 0x0F172A);
      addToonBox(0.06, 0.02, 9.0, 0xF59E0B, -1.25, floorY + 0.01, -1.2, false);
      addToonBox(0.06, 0.02, 9.0, 0xF59E0B, 1.25, floorY + 0.01, -1.2, false);
    } else if (tema === "lab") {
      bgHex = 0xE2E8F0;
      fogHex = 0xE2E8F0;
      fogDensity = 0.03;
      addToonBox(4.8, 0.25, 4.5, 0xCBD5E1, 0, floorY - 0.125, -0.4, 0x475569);
      addToonBox(6.5, 4.5, 0.2, 0xF8FAFC, 0, 1.4, -2.6, 0x94A3B8);
    } else if (tema === "room") {
      bgHex = 0x334155;
      fogHex = 0x334155;
      fogDensity = 0.035;
      addToonBox(5.2, 0.24, 5.2, 0x78350F, 0, floorY - 0.12, -0.5, 0x0F172A);
      addToonBox(5.6, 4.2, 0.2, 0x475569, 0, 1.3, -2.5, 0x0F172A);
    } else {
      bgHex = 0x1E293B;
      fogHex = 0x1E293B;
      fogDensity = 0.045;
      addToonBox(5.2, 0.26, 4.8, 0x92400E, 0, floorY - 0.13, -0.4, 0x0F172A);
      addToonBox(6.0, 4.2, 0.2, 0x334155, 0, 1.3, -2.5, 0x0F172A);
    }

    scene.background = new THREE.Color(bgHex);
    scene.fog = new THREE.FogExp2(fogHex, fogDensity);
    return { group: envGroup, floorY: floorY };
  };

  KIT.stickman = function (opsi) {
    opsi = opsi || {};
    var gender = opsi.gender || "male";
    var outfit = opsi.outfit || "casual";
    var shirtColor = opsi.color || "#F97316";
    var hairColor = opsi.hairColor || "#1E293B";
    var scale = opsi.scale || 1.0;
    var facing = opsi.facing || "front";
    var curExpr = "normal";

    var canvas = document.createElement("canvas");
    canvas.width = 512;
    canvas.height = 640;
    var ctx = canvas.getContext("2d");
    var tex = new THREE.CanvasTexture(canvas);
    tex.encoding = THREE.sRGBEncoding;

    var plane = new THREE.Mesh(
      new THREE.PlaneGeometry(0.92 * scale, 1.15 * scale),
      new THREE.MeshBasicMaterial({ map: tex, transparent: true, side: THREE.DoubleSide, alphaTest: 0.05 })
    );
    var posX = (opsi.x !== undefined) ? opsi.x : 0.62;
    var posY = (opsi.y !== undefined) ? opsi.y : -0.18;
    var posZ = (opsi.z !== undefined) ? opsi.z : 0.35;
    plane.position.set(posX, posY, posZ);
    root.add(plane);

    var shC = document.createElement("canvas");
    shC.width = 128; shC.height = 128;
    var shCtx = shC.getContext("2d");
    var grad = shCtx.createRadialGradient(64, 64, 6, 64, 64, 58);
    grad.addColorStop(0, "rgba(15, 23, 42, 0.72)");
    grad.addColorStop(1, "rgba(15, 23, 42, 0.0)");
    shCtx.fillStyle = grad;
    shCtx.fillRect(0, 0, 128, 128);
    var shadow = new THREE.Mesh(
      new THREE.PlaneGeometry(0.54 * scale, 0.30 * scale),
      new THREE.MeshBasicMaterial({ map: new THREE.CanvasTexture(shC), transparent: true, depthWrite: false })
    );
    shadow.rotation.x = -Math.PI / 2;
    shadow.position.set(posX, -0.74, posZ);
    root.add(shadow);

    function strokeLimb(pts, w) {
      ctx.lineCap = "round";
      ctx.lineJoin = "round";
      ctx.strokeStyle = "#0F172A";
      ctx.lineWidth = w || 14;
      ctx.beginPath();
      ctx.moveTo(pts[0][0], pts[0][1]);
      for (var i = 1; i < pts.length; i++) ctx.lineTo(pts[i][0], pts[i][1]);
      ctx.stroke();
    }

    function drawGlove(x, y) {
      ctx.fillStyle = "#FFFFFF";
      ctx.strokeStyle = "#0F172A";
      ctx.lineWidth = 6;
      ctx.beginPath();
      ctx.arc(x, y, 16, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();
    }

    function drawShoe(x, y) {
      ctx.fillStyle = "#334155";
      ctx.strokeStyle = "#0F172A";
      ctx.lineWidth = 6;
      ctx.beginPath();
      ctx.ellipse(x + (facing === "side" ? 10 : 4), y, 22, 10, 0, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();
    }

    function renderPose(pose, t, isSpeaking) {
      ctx.clearRect(0, 0, 512, 640);
      ctx.save();

      var bob = Math.sin(t * 5.5) * 4;
      var jumpY = 0;
      if (pose === "celebrate") jumpY = -Math.abs(Math.sin(t * 7.5)) * 28;
      if (pose === "fall") jumpY = 34;

      var headY = 175 + bob + jumpY;
      var neckY = 232 + bob + jumpY;
      var hipY = 392 + bob + jumpY;

      var lFoot = [226, 576], rFoot = [286, 576];
      var lKnee = [228, 484], rKnee = [284, 484];
      var lElbow = [176, 315 + jumpY], rElbow = [336, 315 + jumpY];
      var lHand = [166, 392 + jumpY], rHand = [346, 392 + jumpY];

      if (pose === "point") {
        lElbow = [148, 255 + jumpY]; lHand = [96, 225 + jumpY];
      } else if (pose === "work" || pose === "hammer" || pose === "saw") {
        var swing = Math.sin(t * 14) * 28;
        lElbow = [156, 285 + jumpY]; lHand = [120, 260 + swing + jumpY];
        rElbow = [336, 310 + jumpY]; rHand = [330, 380 + jumpY];
      } else if (pose === "drive") {
        lElbow = [165, 295 + jumpY]; lHand = [125, 285 + jumpY];
        rElbow = [215, 305 + jumpY]; rHand = [145, 295 + jumpY];
      } else if (pose === "brace") {
        lElbow = [175, 215 + jumpY]; lHand = [215, 175 + jumpY];
        rElbow = [337, 215 + jumpY]; rHand = [297, 175 + jumpY];
      } else if (pose === "panic") {
        var wig = Math.sin(t * 18) * 12;
        lElbow = [160, 205 + jumpY]; lHand = [145 + wig, 138 + jumpY];
        rElbow = [352, 205 + jumpY]; rHand = [367 - wig, 138 + jumpY];
      } else if (pose === "celebrate") {
        lElbow = [165, 205 + jumpY]; lHand = [155, 135 + jumpY];
        rElbow = [347, 205 + jumpY]; rHand = [357, 135 + jumpY];
      } else if (pose === "thumbs_up") {
        lElbow = [158, 275 + jumpY]; lHand = [142, 222 + jumpY];
      } else if (pose === "inspect") {
        lElbow = [152, 268 + jumpY]; lHand = [110, 248 + jumpY];
      }

      shadow.scale.setScalar(Math.max(0.55, 1.0 + jumpY * 0.01));

      if (gender === "female" && facing !== "back") {
        ctx.fillStyle = hairColor;
        ctx.strokeStyle = "#0F172A";
        ctx.lineWidth = 7;
        ctx.beginPath();
        ctx.moveTo(202, headY - 10);
        ctx.quadraticCurveTo(182, headY + 95, 196, headY + 150);
        ctx.lineTo(316, headY + 150);
        ctx.quadraticCurveTo(330, headY + 95, 310, headY - 10);
        ctx.closePath();
        ctx.fill();
        ctx.stroke();
      }

      strokeLimb([[236, hipY], lKnee, lFoot], 13);
      strokeLimb([[276, hipY], rKnee, rFoot], 13);
      drawShoe(lFoot[0], lFoot[1]);
      drawShoe(rFoot[0], rFoot[1]);

      strokeLimb([[212, neckY + 22], lElbow, lHand], 12);
      strokeLimb([[300, neckY + 22], rElbow, rHand], 12);

      var bodyColor = shirtColor;
      if (outfit === "police") bodyColor = "#1D4ED8";
      else if (outfit === "worker") bodyColor = "#FACC15";
      else if (outfit === "astronaut") bodyColor = "#F8FAFC";
      else if (outfit === "prisoner") bodyColor = "#FB923C";
      else if (outfit === "labcoat") bodyColor = "#F1F5F9";
      else if (outfit === "sunda" || outfit === "pangsi") bodyColor = "#1E293B";

      ctx.fillStyle = bodyColor;
      ctx.strokeStyle = "#0F172A";
      ctx.lineWidth = 7;
      ctx.beginPath();
      ctx.moveTo(214, neckY + 6);
      ctx.lineTo(298, neckY + 6);
      ctx.lineTo(314, hipY + 14);
      ctx.lineTo(198, hipY + 14);
      ctx.closePath();
      ctx.fill();
      ctx.stroke();

      if (outfit === "hoodie" || outfit === "winter") {
        ctx.beginPath();
        ctx.moveTo(256, neckY + 14);
        ctx.lineTo(256, hipY + 12);
        ctx.stroke();
      } else if (outfit === "worker") {
        ctx.fillStyle = "#EA580C";
        ctx.fillRect(204, neckY + 55, 104, 18);
        ctx.fillRect(202, neckY + 95, 108, 18);
      } else if (outfit === "police" || outfit === "cowboy" || outfit === "sunda" || outfit === "pangsi") {
        ctx.fillStyle = (outfit === "sunda" || outfit === "pangsi") ? "#B45309" : "#0F172A";
        ctx.fillRect(202, hipY - 12, 108, 16);
      } else if (outfit === "prisoner") {
        ctx.fillStyle = "#0F172A";
        for (var st = 0; st < 3; st++) ctx.fillRect(205, neckY + 32 + st * 38, 102, 12);
      }

      drawGlove(lHand[0], lHand[1]);
      drawGlove(rHand[0], rHand[1]);

      ctx.fillStyle = "#FFFFFF";
      ctx.strokeStyle = "#0F172A";
      ctx.lineWidth = 8;
      ctx.beginPath();
      ctx.arc(256, headY, 52, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();

      if (facing === "back") {
        ctx.fillStyle = (outfit === "hoodie" || outfit === "winter") ? bodyColor : hairColor;
        ctx.beginPath();
        ctx.arc(256, headY, 53, 0, Math.PI * 2);
        ctx.fill();
        ctx.stroke();
      } else {
        ctx.fillStyle = hairColor;
        ctx.strokeStyle = "#0F172A";
        ctx.lineWidth = 6;
        if (gender === "female") {
          ctx.beginPath();
          ctx.arc(256, headY - 6, 53, Math.PI * 1.02, Math.PI * 1.98);
          ctx.quadraticCurveTo(275, headY - 24, 256, headY - 34);
          ctx.quadraticCurveTo(235, headY - 24, 203, headY - 6);
          ctx.fill();
          ctx.stroke();
        } else {
          ctx.beginPath();
          ctx.moveTo(234, headY - 48);
          ctx.lineTo(224, headY - 70);
          ctx.moveTo(254, headY - 51);
          ctx.lineTo(256, headY - 76);
          ctx.moveTo(274, headY - 48);
          ctx.lineTo(286, headY - 68);
          ctx.stroke();
        }

        if (outfit === "sunda" || outfit === "pangsi") {
          /* Iket kepala Sunda */
          ctx.fillStyle = "#1E293B";
          ctx.beginPath();
          ctx.arc(256, headY - 14, 53, Math.PI * 1.05, Math.PI * 1.95);
          ctx.fill();
          ctx.stroke();
          ctx.fillStyle = "#B45309";
          ctx.fillRect(204, headY - 34, 104, 14);
          ctx.strokeRect(204, headY - 34, 104, 14);
        } else if (outfit === "worker" || outfit === "mechanic") {
          ctx.fillStyle = "#FACC15";
          ctx.beginPath();
          ctx.arc(256, headY - 16, 53, Math.PI, 0);
          ctx.lineTo(322, headY - 16);
          ctx.lineTo(190, headY - 16);
          ctx.closePath();
          ctx.fill();
          ctx.stroke();
        } else if (outfit === "police") {
          ctx.fillStyle = "#1E3A8A";
          ctx.beginPath();
          ctx.ellipse(256, headY - 44, 58, 18, 0, 0, Math.PI * 2);
          ctx.fill();
          ctx.stroke();
        }

        var shiftX = (facing === "side") ? -14 : 0;
        ctx.fillStyle = "#0F172A";
        ctx.strokeStyle = "#0F172A";
        ctx.lineWidth = 5;
        ctx.beginPath(); ctx.arc(236 + shiftX, headY - 2, 6.5, 0, Math.PI * 2); ctx.fill();
        ctx.beginPath(); ctx.arc(276 + shiftX, headY - 2, 6.5, 0, Math.PI * 2); ctx.fill();

        ctx.beginPath();
        ctx.arc(255 + shiftX, headY + 9, 4.5, -0.4 * Math.PI, 0.5 * Math.PI);
        ctx.stroke();

        if (curExpr === "angry") {
          ctx.beginPath(); ctx.moveTo(224 + shiftX, headY - 18); ctx.lineTo(246 + shiftX, headY - 10); ctx.stroke();
          ctx.beginPath(); ctx.moveTo(288 + shiftX, headY - 18); ctx.lineTo(266 + shiftX, headY - 10); ctx.stroke();
        } else if (curExpr === "shock" || curExpr === "panic" || curExpr === "amazed") {
          ctx.beginPath(); ctx.arc(236 + shiftX, headY - 16, 10, Math.PI, 0); ctx.stroke();
          ctx.beginPath(); ctx.arc(276 + shiftX, headY - 16, 10, Math.PI, 0); ctx.stroke();
        }

        var talkOpen = isSpeaking ? (0.35 + 0.65 * Math.abs(Math.sin(t * 21.0))) : 0.0;
        if (curExpr === "panic" || curExpr === "shock" || curExpr === "amazed") {
          ctx.beginPath();
          ctx.ellipse(256 + shiftX, headY + 25, 11, 13 + talkOpen * 4, 0, 0, Math.PI * 2);
          ctx.fill();
        } else if (talkOpen > 0.25) {
          ctx.beginPath();
          ctx.ellipse(256 + shiftX, headY + 24, 11, 4 + talkOpen * 9, 0, 0, Math.PI * 2);
          ctx.fill();
        } else if (curExpr === "calm" || curExpr === "smug") {
          ctx.beginPath();
          ctx.arc(256 + shiftX, headY + 16, 14, 0.15 * Math.PI, 0.85 * Math.PI);
          ctx.stroke();
        } else {
          ctx.beginPath();
          ctx.moveTo(242 + shiftX, headY + 24);
          ctx.lineTo(270 + shiftX, headY + 24);
          ctx.stroke();
        }
      }

      ctx.restore();
      tex.needsUpdate = true;
    }

    renderPose("idle", 0, false);

    return {
      mesh: plane,
      shadow: shadow,
      setFacing: function (dir) { facing = dir; },
      expr: function (e) { curExpr = e; },
      pose: function (p, t, isSpeaking) { renderPose(p, t, !!isSpeaking); },
      setPos: function (x, y, z) {
        plane.position.set(x, y, z);
        shadow.position.set(x, -0.74, z);
      }
    };
  };

  KIT.fx = {
    smokePuffs: function (pos, active, colorHex) {
      var grp = new THREE.Group();
      grp.position.set(pos[0], pos[1], pos[2]);
      root.add(grp);
      var mat = new THREE.MeshBasicMaterial({ color: colorHex || 0xF8FAFC, transparent: true, opacity: 0.7 });
      var items = [];
      for (var i = 0; i < 10; i++) {
        var m = new THREE.Mesh(new THREE.SphereGeometry(0.085, 12, 12), mat.clone());
        grp.add(m);
        items.push({ mesh: m, phase: i / 10 });
      }
      return {
        group: grp,
        update: function (t, isOn) {
          grp.visible = (isOn !== undefined) ? !!isOn : !!active;
          if (!grp.visible) return;
          items.forEach(function (it, idx) {
            var f = (t * 0.95 + it.phase) % 1.0;
            it.mesh.position.set(Math.sin(idx * 2.3) * 0.16 * f, f * 0.55, Math.cos(idx * 1.7) * 0.16 * f);
            it.mesh.scale.setScalar(0.55 + f * 1.45);
            it.mesh.material.opacity = (1.0 - f) * 0.65;
          });
        }
      };
    },
    skidMarks: function (colorHex) {
      var mat = new THREE.MeshBasicMaterial({
        color: colorHex || 0x38BDF8, side: THREE.DoubleSide, transparent: true, opacity: 0.75
      });
      var mesh = new THREE.Mesh(new THREE.RingGeometry(0.55, 0.72, 32, 1, 0.2, Math.PI * 0.75), mat);
      mesh.rotation.x = -Math.PI / 2;
      mesh.position.set(0, -0.735, 0.1);
      root.add(mesh);
      return mesh;
    },
    arrow: function (colorHex, dir) {
      var grp = new THREE.Group();
      var mat = new THREE.MeshStandardMaterial({
        color: colorHex || 0xEF4444, emissive: colorHex || 0xEF4444, emissiveIntensity: 0.55
      });
      var shaft = new THREE.Mesh(new THREE.CylinderGeometry(0.045, 0.045, 0.44, 14), mat);
      var head = new THREE.Mesh(new THREE.ConeGeometry(0.115, 0.2, 14), mat);
      head.position.y = 0.3;
      grp.add(shaft, head);
      if (dir === "down") grp.rotation.z = Math.PI;
      else if (dir === "left") grp.rotation.z = Math.PI / 2;
      else if (dir === "right") grp.rotation.z = -Math.PI / 2;
      root.add(grp);
      return grp;
    },
    popIn: function (mesh, progress) {
      var p = Math.max(0, Math.min(1, progress));
      if (p <= 0.001) {
        mesh.visible = false;
        return;
      }
      mesh.visible = true;
      var c1 = 1.70158;
      var c3 = c1 + 1;
      var s = 1 + c3 * Math.pow(p - 1, 3) + c1 * Math.pow(p - 1, 2);
      mesh.scale.setScalar(Math.max(0.01, s));
    },
    shake: function (targetGroup, intensity, beatT) {
      if (beatT > 0.65) {
        targetGroup.position.x = 0;
        targetGroup.position.y = 0;
        return;
      }
      var decay = 1.0 - (beatT / 0.65);
      targetGroup.position.x = Math.sin(beatT * 68.0) * intensity * decay;
      targetGroup.position.y = Math.cos(beatT * 54.0) * intensity * 0.6 * decay;
    }
  };

  return KIT;
}

/* Auto-director default bila video tidak menyediakan scene_js khusus */
function createDefaultDirector(THREE, scene, root, camera, data, smoothstep, KIT) {
  var beats = (data && data.beats) || [];
  var firstEnv = (beats[0] && beats[0].scene) || "sunda";
  var envObj = KIT.env(firstEnv);
  var stickCfg = Object.assign({ gender: "male", outfit: firstEnv === "sunda" ? "sunda" : "casual", x: 0.72, y: -0.18, z: 0.42 }, data.stickman || {});
  var actor = KIT.stickman(stickCfg);
  var pointerArrow = KIT.fx.arrow(0xFACC15, "down");
  pointerArrow.position.set(-0.62, 0.55, -0.15);

  var defaultCamKeys = beats.map(function (b, idx) {
    if (b.cam) return b.cam;
    var presets = [
      [0.0, 0.48, 4.4],
      [-0.65, 0.62, 4.2],
      [0.55, 0.45, 4.5],
      [0.0, 0.85, 4.3],
      [-0.45, 0.35, 4.1],
    ];
    return presets[idx % presets.length];
  });

  var lastBeat = -1;
  var defaultPoses = ["point", "inspect", "point", "work", "thumbs_up", "point", "inspect", "celebrate"];
  var defaultExprs = ["amazed", "normal", "calm", "normal", "smug", "normal", "calm", "amazed"];

  return function (t, beatIdx, beatT, isLastBeat, isSpeaking) {
    var b = beats[beatIdx] || {};
    if (beatIdx !== lastBeat) {
      lastBeat = beatIdx;
      KIT.sfx(beatIdx === 0 ? "pop" : "whoosh");
    }

    var pose = b.pose || defaultPoses[beatIdx % defaultPoses.length];
    var expr = b.expr || defaultExprs[beatIdx % defaultExprs.length];
    var facing = b.facing || (beatIdx % 3 === 1 ? "side" : "front");

    actor.setFacing(facing);
    actor.expr(expr);
    actor.pose(pose, t, isSpeaking);

    pointerArrow.position.y = 0.52 + Math.sin(t * 4.5) * 0.08;
    if (envObj.group && envObj.group.userData.house && (b.raw_scene === "wave" || b.raw_scene === "knot" || beatIdx === 4)) {
      /* Simulasi getaran lentur di atas batu umpak tanpa merusak bangunan */
      envObj.group.userData.house.position.x = -0.62 + Math.sin(t * 28.0) * 0.035;
    } else if (envObj.group && envObj.group.userData.house) {
      envObj.group.userData.house.position.x = -0.62;
    }

    KIT.cam(camera, defaultCamKeys, beatIdx, beatT, t, [0.0, -0.10, -0.35]);
  };
}
"""


def build_stage_html(video_spec: dict, timeline: dict, three_js_code: str, watermark: str) -> str:
    payload = json.dumps({
        "video": video_spec,
        "timeline": timeline,
        "width": W,
        "height": H,
        "watermark": watermark,
    })
    return f"""<!DOCTYPE html>
<html>
<head>
<meta charset="utf-8" />
<style>
  html, body {{
    margin: 0; padding: 0; width: {W}px; height: {H}px;
    overflow: hidden; background: #0F172A;
  }}
  canvas {{
    position: absolute; left: 0; top: 0; width: {W}px; height: {H}px;
  }}
</style>
</head>
<body>
<canvas id="gl" width="{W}" height="{H}"></canvas>
<canvas id="hud" width="{W}" height="{H}"></canvas>
<script>
{three_js_code}
</script>
<script>
{KIT_RUNTIME_JS}
</script>
<script>
(function() {{
  var PAYLOAD = {payload};
  var W = PAYLOAD.width;
  var H = PAYLOAD.height;
  var glCanvas = document.getElementById("gl");
  var hudCanvas = document.getElementById("hud");
  var hctx = hudCanvas.getContext("2d");

  var renderer = new THREE.WebGLRenderer({{
    canvas: glCanvas,
    antialias: true,
    preserveDrawingBuffer: true
  }});
  renderer.setSize(W, H, false);
  renderer.outputEncoding = THREE.sRGBEncoding;
  if (THREE.ACESFilmicToneMapping !== undefined) {{
    renderer.toneMapping = THREE.ACESFilmicToneMapping;
    renderer.toneMappingExposure = 1.06;
  }}
  renderer.shadowMap.enabled = true;
  renderer.shadowMap.type = THREE.PCFSoftShadowMap;

  var scene = new THREE.Scene();
  var root = new THREE.Group();
  scene.add(root);

  var camera = new THREE.PerspectiveCamera(54, W / H, 0.1, 120);
  camera.position.set(0, 0.55, 5.8);
  camera.lookAt(0, -0.15, -0.4);

  var hemiLight = new THREE.HemisphereLight(0xE0F2FE, 0x334155, 0.52);
  var amb = new THREE.AmbientLight(0xFFFFFF, 0.36);
  var keyLight = new THREE.DirectionalLight(0xFFFBEB, 1.08);
  keyLight.position.set(3.2, 5.5, 4.2);
  keyLight.castShadow = true;
  keyLight.shadow.mapSize.width = 1024;
  keyLight.shadow.mapSize.height = 1024;
  keyLight.shadow.camera.near = 0.5;
  keyLight.shadow.camera.far = 22;
  keyLight.shadow.camera.left = -5;
  keyLight.shadow.camera.right = 5;
  keyLight.shadow.camera.top = 5;
  keyLight.shadow.camera.bottom = -5;
  keyLight.shadow.bias = -0.0005;
  if (keyLight.shadow.normalBias !== undefined) {{
    keyLight.shadow.normalBias = 0.02;
  }}

  var rimLight = new THREE.DirectionalLight(0x93C5FD, 0.45);
  rimLight.position.set(-3.2, 2.4, -2.8);
  scene.add(hemiLight, amb, keyLight, rimLight);

  var KIT = buildKIT(THREE, scene, root, camera);
  var updateScene = null;
  if (PAYLOAD.video.scene_js && PAYLOAD.video.scene_js.trim()) {{
    var factory = new Function("THREE", "scene", "root", "camera", "data", "smoothstep", "KIT", PAYLOAD.video.scene_js);
    updateScene = factory(THREE, scene, root, camera, PAYLOAD.video, smoothstep, KIT);
  }} else {{
    updateScene = createDefaultDirector(THREE, scene, root, camera, PAYLOAD.video, smoothstep, KIT);
  }}

  function drawRoundedSubtitles(t) {{
    hctx.clearRect(0, 0, W, H);
    if (PAYLOAD.watermark) {{
      hctx.save();
      hctx.font = "700 32px 'Segoe UI', Arial, sans-serif";
      hctx.textAlign = "right";
      hctx.fillStyle = "rgba(255, 255, 255, 0.55)";
      hctx.strokeStyle = "rgba(15, 23, 42, 0.7)";
      hctx.lineWidth = 6;
      hctx.strokeText(PAYLOAD.watermark, W - 48, H - 56);
      hctx.fillText(PAYLOAD.watermark, W - 48, H - 56);
      hctx.restore();
    }}

    var beats = PAYLOAD.timeline.beats;
    var activeChunk = null;
    for (var b = 0; b < beats.length; b++) {{
      var chunks = beats[b].chunks;
      for (var c = 0; c < chunks.length; c++) {{
        if (t >= chunks[c].start - 0.03 && t <= chunks[c].end + 0.08) {{
          activeChunk = chunks[c];
          break;
        }}
      }}
      if (activeChunk) break;
    }}
    if (!activeChunk) return;

    var fontSize = 74;
    hctx.font = "900 " + fontSize + "px 'Arial Rounded MT Bold', 'Nunito', 'Segoe UI', sans-serif";
    hctx.textBaseline = "middle";
    hctx.lineJoin = "round";
    hctx.lineCap = "round";

    var words = activeChunk.words;
    var spaceW = 22;
    var totalW = 0;
    for (var i = 0; i < words.length; i++) {{
      var m = hctx.measureText(words[i].text.toUpperCase());
      totalW += m.width + (i > 0 ? spaceW : 0);
    }}

    var lines = [];
    if (totalW > W - 130 && words.length >= 2) {{
      var mid = Math.ceil(words.length / 2);
      lines.push(words.slice(0, mid));
      lines.push(words.slice(mid));
    }} else {{
      lines.push(words);
    }}

    var baseY = H * 0.77;
    var lineHeight = 88;
    for (var l = 0; l < lines.length; l++) {{
      var lineWords = lines[l];
      var lw = 0;
      var lWidths = [];
      for (var j = 0; j < lineWords.length; j++) {{
        var wm = hctx.measureText(lineWords[j].text.toUpperCase()).width;
        lWidths.push(wm);
        lw += wm + (j > 0 ? spaceW : 0);
      }}
      var curX = (W - lw) * 0.5;
      var curY = baseY + (l - (lines.length - 1) * 0.5) * lineHeight;

      for (var k = 0; k < lineWords.length; k++) {{
        var item = lineWords[k];
        var txt = item.text.toUpperCase();
        var active = (t >= item.start - 0.04 && t <= item.end + 0.08);
        var popScale = active ? (1.0 + 0.09 * Math.sin(Math.min(1, Math.max(0, (t - item.start) / 0.16)) * Math.PI)) : 1.0;

        var fillHex = "#FFFFFF";
        if (item.role === "coral") fillHex = "#FB7185";
        else if (item.role === "yellow" || active) fillHex = "#FACC15";

        hctx.save();
        hctx.translate(curX + lWidths[k] * 0.5, curY);
        hctx.scale(popScale, popScale);

        hctx.shadowColor = "rgba(2, 6, 23, 0.78)";
        hctx.shadowBlur = 14;
        hctx.shadowOffsetY = 6;
        hctx.strokeStyle = "#0F172A";
        hctx.lineWidth = 18;
        hctx.strokeText(txt, -lWidths[k] * 0.5, 0);

        hctx.shadowColor = "transparent";
        hctx.fillStyle = fillHex;
        hctx.fillText(txt, -lWidths[k] * 0.5, 0);
        hctx.restore();

        curX += lWidths[k] + spaceW;
      }}
    }}
  }}

  window.renderAt = function(t) {{
    window.__CUR_TIME__ = t;
    var beats = PAYLOAD.timeline.beats;
    var beatIdx = 0;
    for (var i = 0; i < beats.length; i++) {{
      if (t >= beats[i].start) beatIdx = i;
    }}
    var bObj = beats[beatIdx];
    var beatT = Math.max(0, t - bObj.start);
    var isLastBeat = (beatIdx === beats.length - 1);
    var isSpeaking = (t >= bObj.speech_start && t <= bObj.speech_end);

    if (typeof updateScene === "function") {{
      updateScene(t, beatIdx, beatT, isLastBeat, isSpeaking);
    }}
    renderer.render(scene, camera);
    drawRoundedSubtitles(t);
    return beatIdx;
  }};

  window.__getSfxEvents = function() {{
    return window.__SFX_EVENTS__;
  }};
}})();
</script>
</body>
</html>
"""


# --------------------------------------------------------------------------- Three.js & Playwright

def ensure_three(explicit: str | None) -> Path:
    if explicit:
        p = Path(explicit)
        if not p.exists():
            fail_fatal(f"File three.js tidak ditemukan: {p}")
        return p
    for cand in (ENGINE_DIR / "three.r128.min.js", ENGINE_DIR / "vendor" / "three.min.js"):
        if cand.exists() and cand.stat().st_size > 100_000:
            return cand
    cached = cache_root() / f"three-{THREE_VERSION}.min.js"
    if cached.exists() and cached.stat().st_size > 100_000:
        return cached
    cached.parent.mkdir(parents=True, exist_ok=True)
    last = None
    for url in THREE_URLS:
        try:
            log(f"Mengunduh Three.js ...")
            with urllib.request.urlopen(url, timeout=60) as r:
                data = r.read()
            if len(data) < 100_000 or b"REVISION" not in data:
                raise RuntimeError("file three.js tidak valid")
            cached.write_bytes(data)
            return cached
        except Exception as exc:  # noqa: BLE001
            last = exc
    fail_fatal(f"Gagal mengunduh Three.js ({last}). Taruh three.min.js di {cached} atau pakai --three PATH.")


def launch_browser(pw, swiftshader: bool):
    args = ["--ignore-gpu-blocklist", "--enable-webgl", "--hide-scrollbars", "--force-device-scale-factor=1", "--no-sandbox"]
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


def open_scene(pw, html_path: Path):
    for swift in (False, True):
        browser = launch_browser(pw, swift)
        try:
            page = browser.new_page(viewport={"width": W, "height": H}, device_scale_factor=1)
            page.on("pageerror", lambda e: log(f"[browser] {e}"))
            page.goto(html_path.as_uri(), wait_until="load")
            page.evaluate("t => window.renderAt(t)", 0.0)
            if swift:
                log("WebGL berjalan dengan renderer software (SwiftShader).")
            return browser, page
        except Exception as exc:  # noqa: BLE001
            browser.close()
            is_gl = any(k in str(exc).lower() for k in ("webgl", "context", "gl_"))
            if swift or not is_gl:
                raise RuntimeError(f"Scene 3D gagal dibuka: {exc}")
            log(f"WebGL GPU tidak tersedia ({str(exc)[:120]}); mencoba renderer software...")
    raise RuntimeError("tidak bisa membuka scene")


# --------------------------------------------------------------------------- render single video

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

    # 1) Edge-TTS per kalimat (berurutan + cache + WordBoundary)
    emit("STAGE", f"{label} Edge-TTS: menyintesis suara...")
    word_events = synth_all(
        video["beats"], video["voice"], video["rate"], video["pitch"],
        Path(args.outdir) / "_work" / "_tts_cache", work,
        lambda d, t: (log(f"{label} TTS kalimat {d}/{t}"), prog(0.12 * d / t, f"{label} TTS {d}/{t}")),
    )

    # 2) Durasi via ffprobe -> timeline.json
    durations = [media_duration(work / f"beat_{i:03d}.mp3", ctx["ffmpeg"], ctx["ffprobe"]) for i in range(len(video["beats"]))]
    tl = build_timeline(video, durations, word_events, args.fps, sub_mode=args.sub_mode)
    if args.max_seconds and tl["total_duration"] > args.max_seconds:
        tl["total_frames"] = int(args.max_seconds * tl["fps"])
        tl["total_duration"] = round(tl["total_frames"] / tl["fps"], 3)
    (work / "timeline.json").write_text(json.dumps(tl, ensure_ascii=False, indent=2), encoding="utf-8")
    log(f"{label} Timeline: {tl['total_duration']:.2f} dtk, {tl['total_frames']} frame")

    # 3) Tulis stage.html dengan inline Three.js + KIT
    stage_html = work / "stage.html"
    stage_html.write_text(build_stage_html(video, tl, ctx["three_code"], args.watermark), encoding="utf-8")

    # 4) Render frame 3D + HUD ke video sementara
    raw_mp4 = work / "video_silent.mp4"
    ff_vid_cmd = [
        ctx["ffmpeg"], "-y", "-hide_banner", "-loglevel", "error",
        "-f", "image2pipe", "-framerate", str(tl["fps"]), "-c:v", "mjpeg", "-i", "-",
        "-c:v", "libx264", "-preset", args.preset, "-crf", "19", "-pix_fmt", "yuv420p", "-r", str(tl["fps"]),
        str(raw_mp4),
    ]

    emit("STAGE", f"{label} Render 3D KIT Studio (Playwright + Chromium)...")
    total = tl["total_frames"]
    ff_log = open(work / "ffmpeg_vid.log", "wb")
    proc = subprocess.Popen(ff_vid_cmd, cwd=str(work), stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=ff_log, **no_window())
    browser = None
    runtime_sfx = []
    try:
        browser, page = open_scene(ctx["pw"], stage_html)
        t0 = time.time()
        for f in range(total):
            page.evaluate("t => window.renderAt(t)", f / tl["fps"])
            proc.stdin.write(page.screenshot(type="jpeg", quality=93))
            if f % 10 == 0 or f == total - 1:
                prog(0.12 + 0.80 * (f + 1) / total, f"{label} Render frame {f + 1}/{total}")
            if f % 30 == 0 or f == total - 1:
                eta = (time.time() - t0) / (f + 1) * (total - f - 1)
                log(f"{label} Render frame {f + 1}/{total}  (sisa ~{int(eta)} dtk)")
        runtime_sfx = page.evaluate("() => window.__getSfxEvents()") or []
        proc.stdin.close()
        rc = proc.wait()
    except (BrokenPipeError, OSError):
        rc = proc.wait()
        ff_log.close()
        raise RuntimeError("FFmpeg berhenti: " + (work / "ffmpeg_vid.log").read_text(errors="replace")[-600:])
    finally:
        if browser is not None:
            try:
                browser.close()
            except Exception:  # noqa: BLE001
                pass
        if proc.poll() is None:
            proc.kill()
        ff_log.close()

    if rc != 0 or not raw_mp4.exists():
        raise RuntimeError("FFmpeg video gagal: " + (work / "ffmpeg_vid.log").read_text(errors="replace")[-600:])

    # 5) Mix audio VO + procedural SFX + BGM + loudnorm
    emit("STAGE", f"{label} Mixing audio VO + SFX + loudnorm...")
    prog(0.94, f"{label} Mixing audio...")
    all_sfx = tl["preset_sfx"] + runtime_sfx
    final_wav = build_mixed_audio(tl, all_sfx, video["bgm"], work, ctx["ffmpeg"])

    out_final = Path(args.outdir) / f"{slug}.mp4"
    out_part = Path(args.outdir) / f"{slug}.partial.mp4"
    out_meta = Path(args.outdir) / f"{slug}.json"

    subprocess.run(
        [
            ctx["ffmpeg"], "-y", "-hide_banner", "-loglevel", "error",
            "-i", str(raw_mp4),
            "-i", str(final_wav),
            "-c:v", "copy",
            "-c:a", "aac", "-b:a", "192k", "-ar", "44100",
            "-movflags", "+faststart",
            "-shortest",
            str(out_part),
        ],
        check=True,
        **no_window(),
    )
    out_part.replace(out_final)
    out_meta.write_text(
        json.dumps(
            {
                "title": video["title"],
                "youtube_title": video["youtube_title"],
                "description": video["description"],
                "tags": video["hashtags"],
                "target_market": video["target_market"],
                "mp4_path": str(out_final),
                "duration_seconds": tl["total_duration"],
            },
            ensure_ascii=False,
            indent=2,
        ),
        encoding="utf-8",
    )

    prog(1.0, f"{label} Selesai")
    return {
        "video": video,
        "file": out_final.name,
        "path": str(out_final),
        "duration": tl["total_duration"],
        "narration": [b["text"] for b in video["beats"]],
    }


def write_metadata(outdir: Path, results: list) -> None:
    lines = [
        "# METADATA KONTEN - Video Edukasi 3D (KIT Studio)",
        "",
        f"Dibuat: {_dt.datetime.now().strftime('%Y-%m-%d %H:%M')}  |  engine v{__version__}",
        "",
    ]
    for r in results:
        v = r["video"]
        lines += [
            f"## {v['number']}. {v['title']}",
            "",
            f"- File: `{r['file']}`",
            f"- Durasi: {r['duration']:.1f} detik",
            f"- Voice: {v['voice']} ({v['rate']})",
            f"- Jumlah beat: {len(v['beats'])}",
            "",
            f"**Judul YouTube:** {v['youtube_title']}",
            "",
            "**Deskripsi:**",
            "",
            v["description"],
            "",
            f"**Hashtag:** {' '.join(v['hashtags'])}",
            "",
            "**Narasi:**",
            "",
        ]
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

    ap = argparse.ArgumentParser(description="Clipper98 Animated Engine (Unified KIT + UI Protocol)")
    ap.add_argument("job", nargs="?", help="file job .py berisi VIDEOS = [...]")
    ap.add_argument("--job", "-j", dest="job_opt", default=None, help="path alternatif file job .py")
    ap.add_argument("--outdir", "--out-dir", "-o", default="output_animated", help="folder output .mp4 dan METADATA_KONTEN.md")
    ap.add_argument("--watermark", default="", help="mis. @NamaChannel (kosong = tanpa watermark)")
    ap.add_argument("--default-voice", default=DEFAULT_VOICE, help="voice Edge-TTS default")
    ap.add_argument("--only", default="", help="nomor video 1-based, mis. 1,3-4")
    ap.add_argument("--index", type=int, default=-1, help="indeks video 0-based (opsional)")
    ap.add_argument("--fps", type=int, default=FPS)
    ap.add_argument("--preset", default="medium", help="preset x264 (ultrafast..veryslow)")
    ap.add_argument("--three", default=None, help="path three.min.js lokal")
    ap.add_argument("--max-seconds", type=float, default=0, help="batasi durasi render (uji cepat)")
    ap.add_argument("--sub-mode", choices=["hud", "word"], default="hud", help="pola subtitle: hud (2-3 kata dinamis) atau word (1 kata)")
    ap.add_argument("--list", action="store_true", dest="list_videos", help="cetak JSON manifest untuk import UI")
    ap.add_argument("--json", action="store_true", dest="json_out", help="kompatibilitas flag JSON")
    ap.add_argument("--check", "--check-deps", action="store_true", dest="check_deps", help="validasi job / dependensi")
    args = ap.parse_args(argv)

    raw_job = args.job or args.job_opt
    if not raw_job and args.check_deps:
        ffmpeg, _ = find_ffmpeg_bins()
        log(f"[OK] Python : {sys.executable}")
        log(f"[OK] NumPy  : {np.__version__ if np is not None else 'fallback pure-python'}")
        log(f"[OK] FFmpeg : {ffmpeg}")
        return 0
    if not raw_job:
        fail_fatal("Path file job_*.py wajib diberikan.")

    job_path = Path(raw_job)
    if not job_path.exists():
        fail_fatal(f"File job tidak ditemukan: {job_path}")

    warnings = []
    try:
        raw_videos, defaults = load_job(job_path)
        default_voice = normalize_voice(args.default_voice, DEFAULT_VOICE, warnings.append)
        videos = [normalize_video(r, i, defaults, default_voice, warnings.append) for i, r in enumerate(raw_videos, 1)]
    except ValueError as exc:
        fail_fatal(str(exc))

    if args.list_videos:
        print(build_manifest_list_json(videos), flush=True)
        return 0

    for w in warnings:
        log(f"WARNING: {w}")

    if args.index >= 0:
        if args.index >= len(videos):
            fail_fatal(f"Indeks {args.index} di luar jumlah video ({len(videos)}).")
        selected = [args.index + 1]
    elif args.only:
        selected = parse_only(args.only, len(videos))
    else:
        selected = list(range(1, len(videos) + 1))

    if not selected:
        fail_fatal("Tidak ada video yang dipilih.")

    emit("JOB", len(selected))
    for i in selected:
        v = videos[i - 1]
        log(f"  #{i} {v['title']} - {v['voice']} - {len(v['beats'])} beat")
    if args.check_deps:
        log("Job valid.")
        return 0

    ffmpeg, ffprobe = find_ffmpeg_bins()
    try:
        from playwright.sync_api import sync_playwright
    except ImportError:
        fail_fatal("Paket playwright belum terpasang (pip install playwright).", 2)

    outdir = Path(args.outdir).resolve()
    args.outdir = str(outdir)
    outdir.mkdir(parents=True, exist_ok=True)
    three_path = ensure_three(args.three)
    three_code = three_path.read_text(encoding="utf-8")

    results, failed = [], 0
    with sync_playwright() as pw:
        ctx = {"ffmpeg": ffmpeg, "ffprobe": ffprobe, "pw": pw, "three_code": three_code}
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
            except Exception as exc:  # noqa: BLE001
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
