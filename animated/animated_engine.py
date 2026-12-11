#!/usr/bin/env python3
"""
Clipper98 - Animated Studio Engine v2 (2D Stickman on glTF-powered 3D: shadows, IBL sky, bloom, shot director)
Full NumPy DSP Edition (NumPy + edge-tts + playwright + FFmpeg)

Features:
  - Pure literal VIDEOS manifest parser (ast.literal_eval)
  - --list JSON manifest inspection for Clipper98 UI queue import
  - Strict edge-tts voiceover with WordBoundary timing capture
  - Vectorized NumPy procedural SFX synthesis, soft-ducking & multi-track audio mixing
  - Built-in KIT Studio Library for scene_js:
      * KIT.env(tema, opsi)      -> 10 lightweight stylized 3D environments
      * KIT.stickman(opsi)       -> 2D flatten stickman (gender hair, outfits, 3 facings, lip-sync, poses, expressions)
      * KIT.fx                   -> smokePuffs, skidMarks, arrow, popIn, shake
      * KIT.cam(...)             -> smoothstep beat camera transitions + micro-breathing
      * KIT.sfx(name)            -> procedural + local sfx/ audio event triggers
      * KIT.mat                  -> prebuilt stylized Three.js materials
  - Clean rounded-bold dynamic subtitles (White / #FACC15 Yellow / #FB7185 Coral) with zero HUD clutter
  - Direct RGBA pipe to FFmpeg (H.264 CRF 18 + AAC 44.1kHz loudnorm) + sidecar metadata JSON
"""

import argparse
import ast
import asyncio
import base64
import json
import math
import os
import re
import shutil
import site
import subprocess
import sys
import tempfile
import urllib.request
import urllib.parse
import http.server
import socketserver
import threading
import wave
from pathlib import Path


def _ensure_numpy():
    """Import numpy, auto-enabling user site-packages or auto-installing into sys.executable if missing."""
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

        print(f"[SETUP] Memasang numpy ke Python Clipper98 ({sys.executable})...", file=sys.stderr, flush=True)
        for cmd in (
            [sys.executable, "-m", "pip", "install", "numpy"],
            [sys.executable, "-m", "pip", "install", "--user", "numpy"],
        ):
            res = subprocess.run(cmd, capture_output=True, text=True)
            if res.returncode == 0:
                try:
                    user_sp = site.getusersitepackages()
                    if user_sp and os.path.isdir(user_sp) and user_sp not in sys.path:
                        sys.path.append(user_sp)
                except Exception:
                    pass
                try:
                    import numpy as _np
                    print(f"[SETUP] Berhasil memasang numpy {_np.__version__}!", file=sys.stderr, flush=True)
                    return _np
                except ImportError:
                    pass

        print(f"[ERROR] Gagal memasang 'numpy' secara otomatis di: {sys.executable}", file=sys.stderr)
        print(f"Jalankan manual di PowerShell: \"{sys.executable}\" -m pip install numpy", file=sys.stderr)
        sys.exit(1)


np = _ensure_numpy()

def _require_render_deps():
    try:
        import edge_tts as _edge_tts
    except ImportError:
        print(f"[ERROR] Module 'edge-tts' belum terpasang di Python ({sys.executable}).", file=sys.stderr)
        print(f"Jalankan: \"{sys.executable}\" -m pip install edge-tts", file=sys.stderr)
        sys.exit(1)

    try:
        from playwright.sync_api import sync_playwright as _sync_playwright
    except ImportError:
        print(f"[ERROR] Module 'playwright' belum terpasang di Python ({sys.executable}).", file=sys.stderr)
        print(f"Jalankan: \"{sys.executable}\" -m pip install playwright && \"{sys.executable}\" -m playwright install chromium", file=sys.stderr)
        sys.exit(1)

    return _edge_tts, _sync_playwright


ENGINE_DIR = Path(__file__).resolve().parent
SFX_DIR = ENGINE_DIR / "sfx"
BGM_DIR = ENGINE_DIR / "bgm"
THREE_CACHE_PATH = ENGINE_DIR / "three.r128.min.js"
THREE_CDN_URL = "https://cdnjs.cloudflare.com/ajax/libs/three.js/r128/three.min.js"

LIB_DIR = ENGINE_DIR / "lib"
ASSETS_DIR = ENGINE_DIR / "assets"
KIT_V2_PATH = ENGINE_DIR / "kit_v2.js"
KIT_STUDIO_V3_PATH = ENGINE_DIR / "kit_studio_v3.js"
STAGE_TEMPLATE_PATH = ENGINE_DIR / "stage_template.html"
# addon three.js r128 (non-module) -> path di paket npm three@0.128.0/examples/js/
LIB_FILES = [
    ("GLTFLoader.js", "loaders/GLTFLoader.js"),
    ("RGBELoader.js", "loaders/RGBELoader.js"),
    ("SkeletonUtils.js", "utils/SkeletonUtils.js"),
    ("BufferGeometryUtils.js", "utils/BufferGeometryUtils.js"),
    ("RoundedBoxGeometry.js", "geometries/RoundedBoxGeometry.js"),
    ("CopyShader.js", "shaders/CopyShader.js"),
    ("LuminosityHighPassShader.js", "shaders/LuminosityHighPassShader.js"),
    ("EffectComposer.js", "postprocessing/EffectComposer.js"),
    ("RenderPass.js", "postprocessing/RenderPass.js"),
    ("ShaderPass.js", "postprocessing/ShaderPass.js"),
    ("MaskPass.js", "postprocessing/MaskPass.js"),
    ("UnrealBloomPass.js", "postprocessing/UnrealBloomPass.js"),
]
LIB_CDN = "https://cdn.jsdelivr.net/npm/three@0.128.0/examples/js/"


# ==============================================================================
# 1. SAFE STATIC JOB PARSER (ast.literal_eval) & --list INSPECTOR
# ==============================================================================
def load_videos_from_job(job_path: Path) -> list:
    source = job_path.read_text(encoding="utf-8")
    tree = ast.parse(source, filename=str(job_path))
    for node in tree.body:
        if isinstance(node, ast.Assign):
            for target in node.targets:
                if isinstance(target, ast.Name) and target.id == "VIDEOS":
                    videos = ast.literal_eval(node.value)
                    if not isinstance(videos, list):
                        raise ValueError("Variabel VIDEOS harus berupa list of dict.")
                    return videos
    raise ValueError(f"Variabel top-level 'VIDEOS' tidak ditemukan di {job_path}")


def build_manifest_list_json(videos: list) -> str:
    items = []
    for idx, vid in enumerate(videos):
        beats = vid.get("beats") or vid.get("segments") or vid.get("scenes") or []
        total_words = sum(len(str(b.get("text", "")).split()) for b in beats if isinstance(b, dict))
        est_dur = round(max(5.0, (total_words / 2.65) + len(beats) * 0.30), 2)
        title = str(vid.get("title", f"Video_{idx + 1}"))
        voice = str(vid.get("voice", "id-ID-ArdiNeural"))
        rate = str(vid.get("rate", "+6%"))
        pitch = str(vid.get("pitch", "+1Hz"))
        bgm = str(vid.get("bgm", "curious"))
        accent = str(vid.get("accent", "#FACC15"))
        market = str(vid.get("target_market", "ID"))
        slug = sanitize_filename(title)
        b_cnt = len(beats)
        items.append({
            "index": idx,
            "id": idx,
            "title": title,
            "voice": voice,
            "rate": rate,
            "pitch": pitch,
            "bgm": bgm,
            "accent": accent,
            "description": str(vid.get("description", "")),
            "tags": list(vid.get("tags", [])),
            "target_market": market,
            "market": market,
            "language": "id-ID" if market.upper() == "ID" else "en-US",
            "lang": market.lower(),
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


def sanitize_filename(name: str) -> str:
    clean = re.sub(r"#\w+", "", name).strip()
    clean = re.sub(r'[\\/*?:"<>|]+', "", clean)
    clean = re.sub(r"\s+", "_", clean).strip("_")
    return clean[:72] or "animated_short"


def ensure_three_js() -> str:
    if THREE_CACHE_PATH.exists() and THREE_CACHE_PATH.stat().st_size > 100_000:
        return THREE_CACHE_PATH.read_text(encoding="utf-8")
    print("[KIT] Mengunduh Three.js r128 untuk cache lokal...")
    urllib.request.urlretrieve(THREE_CDN_URL, str(THREE_CACHE_PATH))
    return THREE_CACHE_PATH.read_text(encoding="utf-8")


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
        raise FileNotFoundError("FFmpeg tidak ditemukan di PATH maupun folder Clipper98.")
    return ffmpeg, ffprobe


def probe_duration(media_path: Path, ffmpeg_bin: str, ffprobe_bin: str | None) -> float:
    if ffprobe_bin:
        cmd = [
            ffprobe_bin, "-v", "error",
            "-show_entries", "format=duration",
            "-of", "default=noprint_wrappers=1:nokey=1",
            str(media_path),
        ]
        res = subprocess.run(cmd, capture_output=True, text=True)
        if res.returncode == 0 and res.stdout.strip():
            try:
                return float(res.stdout.strip())
            except ValueError:
                pass
    res = subprocess.run([ffmpeg_bin, "-i", str(media_path)], capture_output=True, text=True)
    m = re.search(r"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", res.stderr)
    if m:
        return int(m.group(1)) * 3600 + int(m.group(2)) * 60 + float(m.group(3))
    return 3.0


# ==============================================================================
# 2. STRICT EDGE-TTS SYNTHESIS + WORD BOUNDARY TIMING
# ==============================================================================
async def _synth_beat_async(text: str, voice: str, rate: str, pitch: str, out_mp3: Path):
    edge_tts, _ = _require_render_deps()
    communicate = edge_tts.Communicate(text=text, voice=voice, rate=rate, pitch=pitch)
    word_events = []
    with open(out_mp3, "wb") as f:
        async for chunk in communicate.stream():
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
    return word_events


def build_word_chunks(text: str, word_events: list, beat_speak_dur: float) -> list:
    """Group words into crisp 2-3 word rounded subtitle chunks with highlight roles."""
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
            en = max(st + 0.14, en)
            timings.append((w, st, en))
        scale = beat_speak_dur / max(0.2, timings[-1][2])
        timings = [(w, st * scale, en * scale) for w, st, en in timings]
    else:
        weights = [max(2, len(re.sub(r"\W+", "", w))) for w in raw_words]
        total_w = sum(weights)
        cur = 0.0
        for w, wt in zip(raw_words, weights):
            seg = (wt / total_w) * beat_speak_dur
            timings.append((w, cur, cur + seg))
            cur += seg

    coral_kw = re.compile(
        r"^(\d+|satu|dua|tiga|empat|lima|enam|tujuh|delapan|sembilan|sepuluh|ratus|ribu|juta|persen|derajat|"
        r"meledak|gagal|hancur|bahaya|ekstrem|beku|salju|bunker|terjebak|patah|selip|panas|meleleh|tanpa|tidak|bukan)$",
        re.IGNORECASE,
    )

    chunks = []
    i = 0
    while i < len(timings):
        take = 2
        if i + 2 < len(timings) and len(timings[i][0]) + len(timings[i + 1][0]) + len(timings[i + 2][0]) <= 18:
            take = 3
        if re.search(r"[.!?]$", timings[i][0]):
            take = 1
        elif i + 1 < len(timings) and re.search(r"[.!?]$", timings[i + 1][0]):
            take = 2

        slice_items = timings[i : i + take]
        chunk_start = slice_items[0][1]
        chunk_end = slice_items[-1][2]
        words_meta = []
        has_highlight = False
        for idx_in_chunk, (w, wst, wen) in enumerate(slice_items):
            clean_tok = re.sub(r"[^\w\-]", "", w)
            if coral_kw.match(clean_tok):
                role = "coral"
                has_highlight = True
            elif not has_highlight and (len(clean_tok) >= 6 or idx_in_chunk == len(slice_items) - 1):
                role = "yellow"
                has_highlight = True
            else:
                role = "white"
            words_meta.append({"text": w, "start": round(wst, 4), "end": round(wen, 4), "role": role})

        chunks.append({
            "start": round(chunk_start, 4),
            "end": round(chunk_end, 4),
            "words": words_meta,
        })
        i += take

    return chunks


def generate_voiceover_timeline(video_spec: dict, work_dir: Path, ffmpeg_bin: str, ffprobe_bin: str | None) -> dict:
    voice = video_spec.get("voice", "id-ID-ArdiNeural")
    rate = video_spec.get("rate", "+6%")
    pitch = video_spec.get("pitch", "+1Hz")
    beats = video_spec.get("beats") or video_spec.get("segments") or video_spec.get("scenes") or []

    loop = asyncio.new_event_loop()
    asyncio.set_event_loop(loop)

    timeline_beats = []
    cursor_t = 0.0
    preset_sfx = []

    for idx, beat in enumerate(beats):
        clean_text = beat["text"].replace(",", " ").strip()
        clean_text = re.sub(r"\s+", " ", clean_text)
        mp3_path = work_dir / f"beat_{idx:02d}.mp3"

        word_events = loop.run_until_complete(_synth_beat_async(clean_text, voice, rate, pitch, mp3_path))
        speak_dur = probe_duration(mp3_path, ffmpeg_bin, ffprobe_bin)
        pad_after = 0.48 if idx == len(beats) - 1 else 0.28
        beat_dur = speak_dur + pad_after

        chunks = build_word_chunks(clean_text, word_events, speak_dur)
        for ch in chunks:
            ch["start"] = round(ch["start"] + cursor_t, 4)
            ch["end"] = round(ch["end"] + cursor_t, 4)
            for wm in ch["words"]:
                wm["start"] = round(wm["start"] + cursor_t, 4)
                wm["end"] = round(wm["end"] + cursor_t, 4)

        for ev in beat.get("sfx", []):
            preset_sfx.append({
                "t": round(cursor_t + float(ev.get("at", 0.05)), 4),
                "name": str(ev.get("name", "whoosh")),
            })

        timeline_beats.append({
            "index": idx,
            "start": round(cursor_t, 4),
            "speak_end": round(cursor_t + speak_dur, 4),
            "end": round(cursor_t + beat_dur, 4),
            "duration": round(beat_dur, 4),
            "mp3": str(mp3_path),
            "chunks": chunks,
        })
        cursor_t += beat_dur

    loop.close()
    return {
        "total_duration": round(cursor_t, 4),
        "beats": timeline_beats,
        "preset_sfx": preset_sfx,
    }


# ==============================================================================
# 3. NUMPY VECTORIZED PROCEDURAL SFX & AUDIO MIXING
# ==============================================================================
def synth_procedural_sfx(name: str, out_wav: Path, sr: int = 44100):
    """Generate clean deterministic cartoon/mechanical SFX WAVs using NumPy vectorization."""
    rng = np.random.default_rng(abs(hash(name)) % (2**31))
    key = name.lower().strip()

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
        freq = 320.0 + 780.0 * u
        sig = np.sin(2.0 * np.pi * freq * t) * env * 0.48
    elif key in ("thud", "bonk"):
        dur = 0.28
        t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
        env = np.exp(-t * 16.0)
        freq = 145.0 * np.exp(-t * 7.5) + 42.0
        sig = np.sin(2.0 * np.pi * freq * t) * env * 0.65
    elif key in ("crash", "boom"):
        dur = 0.65
        t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
        env = np.exp(-t * 5.5)
        wn = rng.standard_normal(t.shape[0]).astype(np.float32)
        sub = np.sin(2.0 * np.pi * (85.0 * np.exp(-t * 4.0) + 32.0) * t)
        sig = (wn * 0.55 + sub * 0.85) * env * 0.55
    elif key in ("saw", "ratchet", "hammer"):
        dur = 0.36
        t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
        pulse = (np.sin(2.0 * np.pi * 24.0 * t) > 0.0).astype(np.float32)
        env = np.exp(-t * 4.5) * (0.35 + 0.65 * pulse)
        sq = np.where(np.sin(2.0 * np.pi * 220.0 * t) >= 0.0, 1.0, -1.0).astype(np.float32)
        wn = rng.standard_normal(t.shape[0]).astype(np.float32)
        sig = (sq * 0.3 + wn * 0.35) * env * 0.38
    elif key in ("sizzle", "steam", "spark"):
        dur = 0.48
        t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
        u = t / dur
        env = np.sin(np.pi * u) ** 0.7
        wn = rng.standard_normal(t.shape[0]).astype(np.float32)
        hi = np.diff(wn, prepend=0.0)
        sig = hi * env * 0.32
    else:  # "ding", "success", default
        dur = 0.55
        t = np.linspace(0.0, dur, int(sr * dur), endpoint=False, dtype=np.float32)
        env = np.exp(-t * 6.5)
        sig = (
            0.65 * np.sin(2.0 * np.pi * 1046.5 * t)
            + 0.35 * np.sin(2.0 * np.pi * 1567.98 * t)
        ) * env * 0.42

    pcm = np.clip(sig * 32767.0, -32768, 32767).astype(np.int16)
    with wave.open(str(out_wav), "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(sr)
        wf.writeframes(pcm.tobytes())


def resolve_sfx_file(name: str, work_dir: Path) -> Path:
    clean = re.sub(r"[^a-zA-Z0-9_\-]", "", name.lower()) or "whoosh"
    if SFX_DIR.exists():
        for ext in (".wav", ".mp3", ".ogg"):
            cand = SFX_DIR / f"{clean}{ext}"
            if cand.exists():
                return cand
    gen = work_dir / f"sfx_{clean}.wav"
    if not gen.exists():
        synth_procedural_sfx(clean, gen)
    return gen


def _write_float_mono_wav(samples: np.ndarray, out_wav: Path, sr: int = 44100):
    pcm = np.clip(samples * 32767.0, -32768, 32767).astype(np.int16)
    with wave.open(str(out_wav), "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(sr)
        wf.writeframes(pcm.tobytes())


def build_mixed_audio(
    timeline: dict,
    sfx_events: list,
    bgm_mood: str,
    work_dir: Path,
    ffmpeg_bin: str,
) -> Path:
    total_dur = timeline["total_duration"]
    sr = 44100
    total_samples = int(math.ceil(total_dur * sr)) + sr
    master_vo = np.zeros(total_samples, dtype=np.float32)

    for b in timeline["beats"]:
        raw_pcm = work_dir / f"beat_{b['index']:02d}.f32"
        subprocess.run(
            [
                ffmpeg_bin, "-y", "-v", "error",
                "-i", b["mp3"],
                "-ac", "1", "-ar", str(sr), "-f", "f32le",
                str(raw_pcm),
            ],
            check=True,
        )
        arr = np.fromfile(str(raw_pcm), dtype=np.float32)
        start_idx = int(round(b["start"] * sr))
        end_idx = min(total_samples, start_idx + arr.shape[0])
        if end_idx > start_idx:
            master_vo[start_idx:end_idx] += arr[: end_idx - start_idx]

    vo_wav = work_dir / "master_vo.wav"
    _write_float_mono_wav(master_vo, vo_wav, sr)

    merged_sfx = sorted(sfx_events, key=lambda x: x["t"])
    dedup_sfx = []
    for ev in merged_sfx:
        if 0.0 <= ev["t"] <= total_dur - 0.1:
            if not dedup_sfx or abs(ev["t"] - dedup_sfx[-1]["t"]) >= 0.18 or ev["name"] != dedup_sfx[-1]["name"]:
                dedup_sfx.append(ev)

    master_sfx = np.zeros(total_samples, dtype=np.float32)
    for idx_s, ev in enumerate(dedup_sfx[:36]):
        sfx_src = resolve_sfx_file(ev["name"], work_dir)
        sfx_f32 = work_dir / f"sfx_dec_{idx_s}.f32"
        subprocess.run(
            [
                ffmpeg_bin, "-y", "-v", "error",
                "-i", str(sfx_src),
                "-ac", "1", "-ar", str(sr), "-f", "f32le",
                str(sfx_f32),
            ],
            check=True,
        )
        s_arr = np.fromfile(str(sfx_f32), dtype=np.float32)
        st = int(round(ev["t"] * sr))
        en = min(total_samples, st + s_arr.shape[0])
        span = en - st
        if span > 0:
            rms_vo = float(np.sqrt(np.mean(master_vo[st:en] ** 2)))
            gain = 0.24 if rms_vo > 0.02 else 0.42
            master_sfx[st:en] += s_arr[:span] * gain

    sfx_wav = work_dir / "master_sfx.wav"
    _write_float_mono_wav(master_sfx, sfx_wav, sr)

    final_wav = work_dir / "final_mix.wav"
    bgm_file = None
    if bgm_mood and bgm_mood != "none" and BGM_DIR.exists():
        for ext in (".mp3", ".wav", ".ogg"):
            cand = BGM_DIR / f"{bgm_mood}{ext}"
            if cand.exists():
                bgm_file = cand
                break

    if bgm_file:
        filter_complex = (
            "[0:a]highpass=f=85,lowpass=f=8500,acompressor=threshold=-18dB:ratio=3:attack=10:release=120[vo];"
            "[1:a]volume=0.85[sfx];"
            f"[2:a]aloop=loop=-1:size=2e+09,atrim=0:{total_dur:.3f},volume=0.11[bgm];"
            "[vo][sfx][bgm]amix=inputs=3:duration=first:normalize=0,"
            "loudnorm=I=-16:TP=-1.5:LRA=9[out]"
        )
        cmd = [
            ffmpeg_bin, "-y", "-v", "error",
            "-i", str(vo_wav),
            "-i", str(sfx_wav),
            "-i", str(bgm_file),
            "-filter_complex", filter_complex,
            "-map", "[out]", "-ar", str(sr), "-ac", "2",
            str(final_wav),
        ]
    else:
        filter_complex = (
            "[0:a]highpass=f=85,lowpass=f=8500,acompressor=threshold=-18dB:ratio=3:attack=10:release=120[vo];"
            "[1:a]volume=0.85[sfx];"
            "[vo][sfx]amix=inputs=2:duration=first:normalize=0,"
            "loudnorm=I=-16:TP=-1.5:LRA=9[out]"
        )
        cmd = [
            ffmpeg_bin, "-y", "-v", "error",
            "-i", str(vo_wav),
            "-i", str(sfx_wav),
            "-filter_complex", filter_complex,
            "-map", "[out]", "-ar", str(sr), "-ac", "2",
            str(final_wav),
        ]

    subprocess.run(cmd, check=True)
    return final_wav


# ==============================================================================
# 4. BUILT-IN KIT STUDIO LIBRARY (JS) + BROWSER STAGE HTML
# ==============================================================================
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
    var k = smoothstep(0, 1.05, beatT);
    var targetZ = p0[2] + (p1[2] - p0[2]) * k;
    // Pastikan jarak Z tidak terlalu dekat agar framing vertikal 9:16 tetap wide
    var wideZ = Math.max(targetZ * 1.32, 5.2);
    cam.position.set(
      (p0[0] + (p1[0] - p0[0]) * k) * 1.15 + Math.sin(t * 0.75) * 0.06,
      (p0[1] + (p1[1] - p0[1]) * k) + 0.24 + Math.cos(t * 0.62) * 0.04,
      wideZ
    );
    var la = lookAtPt || [0, -0.18, -0.35];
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
        new THREE.MeshStandardMaterial({ color: colorHex, roughness: 0.78, metalness: 0.08 })
      );
      mesh.position.set(x, y, z);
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
    var fogDensity = 0.06;

    if (tema === "hill_track" || tema === "road") {
      bgHex = 0x7DD3FC;
      fogHex = 0xBAE6FD;
      fogDensity = 0.045;
      addToonBox(9.0, 0.3, 10.0, 0x4ADE80, 0, floorY - 0.15, -1.5, 0x15803D);
      var trackColor = (tema === "hill_track") ? 0xD97706 : 0x334155;
      addToonBox(2.2, 0.04, 10.0, trackColor, 0, floorY + 0.01, -1.5, 0x0F172A);
      var hillMat = new THREE.MeshStandardMaterial({ color: 0x22C55E, roughness: 0.85 });
      [[-2.2, -0.2, -4.5, 1.8], [2.4, -0.1, -5.2, 2.1], [0.2, -0.35, -6.0, 2.4]].forEach(function (h) {
        var dome = new THREE.Mesh(new THREE.SphereGeometry(h[3], 14, 10), hillMat);
        dome.position.set(h[0], h[1], h[2]);
        envGroup.add(dome);
      });
      var cloudMat = new THREE.MeshBasicMaterial({ color: 0xFFFFFF });
      [[-1.3, 1.55, -4.2], [1.2, 1.75, -4.8]].forEach(function (c) {
        var cg = new THREE.Group();
        [0, 0.25, -0.24].forEach(function (ox, idx) {
          var puff = new THREE.Mesh(new THREE.SphereGeometry(idx === 0 ? 0.26 : 0.19, 10, 10), cloudMat);
          puff.position.x = ox;
          cg.add(puff);
        });
        cg.position.set(c[0], c[1], c[2]);
        envGroup.add(cg);
      });
    } else if (tema === "snow_town") {
      bgHex = 0x1E293B;
      fogHex = 0x334155;
      fogDensity = 0.065;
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
        envGroup.add(roof);
      });
    } else if (tema === "forest_mist") {
      bgHex = 0x162629;
      fogHex = 0x1E3A3A;
      fogDensity = 0.095;
      addToonBox(8.5, 0.3, 10.0, 0x1F3A2E, 0, floorY - 0.15, -1.5, 0x0F172A);
      var trunkMat = new THREE.MeshStandardMaterial({ color: 0x292524, roughness: 0.9 });
      var leafMat = new THREE.MeshStandardMaterial({ color: 0x14532D, roughness: 0.85 });
      [[-1.6, -2.5], [1.65, -2.8], [-1.1, -4.4], [1.25, -4.6], [0.0, -5.5]].forEach(function (tp) {
        var tr = new THREE.Mesh(new THREE.CylinderGeometry(0.14, 0.2, 3.6, 10), trunkMat);
        tr.position.set(tp[0], 1.0, tp[1]);
        var cn = new THREE.Mesh(new THREE.ConeGeometry(0.75, 2.2, 8), leafMat);
        cn.position.set(tp[0], 2.1, tp[1]);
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
      fogDensity = 0.045;
      addToonBox(3.2, 0.28, 8.0, 0x9A3412, -1.6, floorY - 0.14, -1.0, 0x0F172A);
      addToonBox(4.5, 0.16, 8.0, 0x0284C7, 1.5, floorY - 0.22, -1.0, false);
      addToonBox(1.3, 2.2, 1.4, 0xB91C1C, -1.8, 0.35, -3.2, 0x0F172A);
      addToonBox(1.2, 2.5, 1.4, 0xD97706, -0.6, 0.5, -3.8, 0x0F172A);
    } else if (tema === "runway") {
      bgHex = 0x0F172A;
      fogHex = 0x1E293B;
      fogDensity = 0.055;
      addToonBox(4.2, 0.24, 9.5, 0x1E293B, 0, floorY - 0.12, -1.2, 0x0F172A);
      addToonBox(0.06, 0.02, 9.0, 0xF59E0B, -1.25, floorY + 0.01, -1.2, false);
      addToonBox(0.06, 0.02, 9.0, 0xF59E0B, 1.25, floorY + 0.01, -1.2, false);
    } else if (tema === "lab") {
      bgHex = 0xE2E8F0;
      fogHex = 0xE2E8F0;
      fogDensity = 0.035;
      addToonBox(4.8, 0.25, 4.5, 0xCBD5E1, 0, floorY - 0.125, -0.4, 0x475569);
      addToonBox(6.5, 4.5, 0.2, 0xF8FAFC, 0, 1.4, -2.6, 0x94A3B8);
    } else if (tema === "room") {
      bgHex = 0x334155;
      fogHex = 0x334155;
      fogDensity = 0.04;
      addToonBox(5.2, 0.24, 5.2, 0x78350F, 0, floorY - 0.12, -0.5, 0x0F172A);
      addToonBox(5.6, 4.2, 0.2, 0x475569, 0, 1.3, -2.5, 0x0F172A);
    } else {
      bgHex = 0x1E293B;
      fogHex = 0x1E293B;
      fogDensity = 0.05;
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
    var posX = (opsi.x !== undefined) ? opsi.x : 0.45;
    var posY = (opsi.y !== undefined) ? opsi.y : -0.18;
    var posZ = (opsi.z !== undefined) ? opsi.z : 0.22;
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
      } else if (outfit === "police" || outfit === "cowboy") {
        ctx.fillStyle = "#0F172A";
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
        if (gender === "female" && outfit !== "hoodie") {
          ctx.beginPath();
          ctx.moveTo(203, headY);
          ctx.lineTo(195, headY + 145);
          ctx.lineTo(317, headY + 145);
          ctx.lineTo(309, headY);
          ctx.closePath();
          ctx.fill();
          ctx.stroke();
        }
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

        if (outfit === "worker" || outfit === "mechanic") {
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
        } else if (outfit === "cowboy") {
          ctx.fillStyle = "#92400E";
          ctx.beginPath();
          ctx.ellipse(256, headY - 38, 76, 13, 0, 0, Math.PI * 2);
          ctx.fill();
          ctx.stroke();
          ctx.beginPath();
          ctx.arc(256, headY - 40, 40, Math.PI, 0);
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
"""


def ensure_libs() -> str:
    """Pastikan addon three r128 (GLTFLoader, composer, bloom, dll) ada di lib/. Auto-download bila belum."""
    LIB_DIR.mkdir(exist_ok=True)
    chunks = []
    for fname, rel in LIB_FILES:
        fp = LIB_DIR / fname
        if not fp.exists() or fp.stat().st_size < 500:
            print(f"[KIT] Mengunduh addon {fname} ...")
            urllib.request.urlretrieve(LIB_CDN + rel, str(fp))
        chunks.append(fp.read_text(encoding="utf-8"))
    return "\n;\n".join(chunks)


def _norm_key(s: str) -> str:
    return re.sub(r"[^a-z0-9]+", "", s.lower())


def scan_assets() -> dict:
    """Index semua .glb/.gltf di assets/ -> {kunci_normal: relpath}. Kunci: nama file, 'folder/nama'."""
    index = {}
    if not ASSETS_DIR.exists():
        return index
    for fp in sorted(ASSETS_DIR.rglob("*")):
        if fp.suffix.lower() not in (".glb", ".gltf") or "_zips" in fp.parts:
            continue
        rel = fp.relative_to(ASSETS_DIR).as_posix()
        stem = _norm_key(fp.stem)
        index.setdefault(stem, rel)
        index.setdefault(_norm_key(fp.parent.name + "/" + fp.stem), rel)
        parts = fp.relative_to(ASSETS_DIR).with_suffix("").parts
        for n in range(2, len(parts) + 1):
            index.setdefault(_norm_key("/".join(parts[-n:])), rel)
    return index


def collect_asset_names(video_spec: dict) -> list:
    names = list(video_spec.get("assets", []) or [])
    for m in re.finditer(r"KIT\.(?:asset|hasAsset)\(\s*[\"']([^\"']+)[\"']", video_spec.get("scene_js", "")):
        names.append(m.group(1))
    seen, out = set(), []
    for n in names:
        if n.lower() not in seen:
            seen.add(n.lower())
            out.append(n)
    return out


def resolve_assets(names: list, base_url: str) -> list:
    index = scan_assets()
    resolved = []
    for name in names:
        key = _norm_key(name)
        rel = index.get(key)
        if rel is None:  # substring match (pilih yang paling pendek = paling spesifik)
            cands = sorted([k for k in index if key and key in k], key=len)
            rel = index[cands[0]] if cands else None
        if rel is None:
            print(f"  [ASSET] '{name}' tidak ada di assets/ -> pakai fallback prosedural")
            continue
        resolved.append({"name": name, "url": f"{base_url}/assets/" + urllib.parse.quote(rel)})
    return resolved


class _StageHandler(http.server.SimpleHTTPRequestHandler):
    routes: dict = {}

    def translate_path(self, path):
        path = urllib.parse.unquote(path.split("?", 1)[0])
        for prefix, root in self.routes.items():
            if path.startswith(prefix):
                return str(Path(root) / path[len(prefix):])
        return str(Path(self.routes.get("/work/", ".")) / "__missing__")

    def end_headers(self):
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Cache-Control", "no-store")
        super().end_headers()

    def log_message(self, *a, **k):
        pass


def start_stage_server(work_dir: Path):
    handler = type("StageHandler", (_StageHandler,), {"routes": {"/work/": str(work_dir), "/assets/": str(ASSETS_DIR)}})
    srv = http.server.ThreadingHTTPServer(("127.0.0.1", 0), handler)
    th = threading.Thread(target=srv.serve_forever, daemon=True)
    th.start()
    return srv, f"http://127.0.0.1:{srv.server_address[1]}"


def build_stage_html(video_spec: dict, timeline: dict, three_js_code: str, width: int, height: int, assets: list | None = None, watermark: str = "") -> str:
    payload = json.dumps({
        "video": video_spec,
        "timeline": timeline,
        "width": width,
        "height": height,
        "assets": assets or [],
        "watermark": watermark or video_spec.get("watermark", ""),
    })
    tpl = STAGE_TEMPLATE_PATH.read_text(encoding="utf-8")
    return (tpl.replace("__W__", str(width)).replace("__H__", str(height))
            .replace("__THREE__", three_js_code)
            .replace("__ADDONS__", ensure_libs())
            .replace("__KIT_RUNTIME__", KIT_RUNTIME_JS)
            .replace("__KIT_V2__", KIT_V2_PATH.read_text(encoding="utf-8"))
            .replace("__PAYLOAD__", payload))


def estimate_timeline(video_spec: dict) -> dict:
    """Timeline perkiraan TANPA edge-tts (untuk --preview). ~2.65 kata/detik."""
    beats = video_spec.get("beats") or video_spec.get("segments") or video_spec.get("scenes") or []
    tl_beats, cur, preset = [], 0.0, []
    for idx, beat in enumerate(beats):
        text = re.sub(r"\s+", " ", beat["text"].replace(",", " ").strip())
        n = len(text.split())
        speak = max(1.2, n / 2.65)
        pad = 0.48 if idx == len(beats) - 1 else 0.28
        chunks = build_word_chunks(text, [], speak)
        for ch in chunks:
            ch["start"] = round(ch["start"] + cur, 4); ch["end"] = round(ch["end"] + cur, 4)
            for wm in ch["words"]:
                wm["start"] = round(wm["start"] + cur, 4); wm["end"] = round(wm["end"] + cur, 4)
        for ev in beat.get("sfx", []):
            preset.append({"t": round(cur + float(ev.get("at", 0.05)), 4), "name": str(ev.get("name", "whoosh"))})
        tl_beats.append({"index": idx, "start": round(cur, 4), "speak_end": round(cur + speak, 4),
                         "end": round(cur + speak + pad, 4), "duration": round(speak + pad, 4), "mp3": "", "chunks": chunks})
        cur += speak + pad
    return {"total_duration": round(cur, 4), "beats": tl_beats, "preset_sfx": preset}


# ==============================================================================
# 5. CLIPPER98 UI PROTOCOL & RENDER PIPELINE (CHROMIUM -> FFMPEG H.264 + AAC)
# ==============================================================================
import datetime as _dt

DEFAULT_VOICE = "id-ID-ArdiNeural"
VOICE_ALIASES = {"ardi": "id-ID-ArdiNeural", "gadis": "id-ID-GadisNeural"}
VOICE_RE = re.compile(r"^[a-z]{2,3}-[A-Z]{2}-[A-Za-z]+Neural$")

CHROMIUM_ARGS = [
    "--use-angle=swiftshader",
    "--enable-unsafe-swiftshader",
    "--ignore-gpu-blocklist",
    "--no-sandbox",
]


def emit(kind: str, *fields) -> None:
    text = "|".join(str(f).replace("|", "/").replace("\r", " ").replace("\n", " ") for f in fields)
    print(f"@@{kind}|{text}" if text else f"@@{kind}", flush=True)


def normalize_voice(value, default: str = DEFAULT_VOICE) -> str:
    if not value:
        return default
    v = str(value).strip()
    v = VOICE_ALIASES.get(v.lower(), v)
    return v if VOICE_RE.match(v) else default


def parse_only(spec: str, count: int) -> list[int]:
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


def _open_stage(p, video_spec, timeline, three_js_code, work_dir, width, height, watermark="", progress=None):
    """Tulis stage.html, nyalakan server lokal (stage + assets), buka di Chromium, tunggu aset termuat."""
    def stage(message):
        print(f"  -> {message}", flush=True)
        if progress:
            progress(message)

    stage("Menyiapkan scene 3D dan memeriksa aset...")
    if KIT_STUDIO_V3_PATH.exists():
        shutil.copy2(KIT_STUDIO_V3_PATH, work_dir / KIT_STUDIO_V3_PATH.name)
    else:
        raise FileNotFoundError(f"Library KIT Studio V3 tidak ditemukan: {KIT_STUDIO_V3_PATH}")
    srv, base = start_stage_server(work_dir)
    names = collect_asset_names(video_spec)
    assets = resolve_assets(names, base) if names else []
    if names:
        print(f"  -> Aset glTF: {len(assets)}/{len(names)} ditemukan", flush=True)
    (work_dir / "stage.html").write_text(
        build_stage_html(video_spec, timeline, three_js_code, width, height, assets, watermark=watermark),
        encoding="utf-8",
    )
    stage("Membuka Chromium headless untuk memuat scene...")
    browser = p.chromium.launch(headless=True, args=CHROMIUM_ARGS)
    page = browser.new_page(viewport={"width": width, "height": height}, device_scale_factor=1)
    logs = []
    page.on("console", lambda m: logs.append(m.text) if m.type in ("error", "warning") else None)
    page.on("pageerror", lambda e: logs.append("PAGEERROR " + str(e)))
    stage("Memuat stage dan aset 3D di Chromium...")
    page.goto(base + "/work/stage.html", wait_until="load")
    try:
        page.wait_for_function("window.__ready === true", timeout=60_000)
    except Exception as exc:
        details = page.evaluate("({ready: window.__ready, error: window.__error || null, scripts: Array.from(document.scripts).map(s => ({src: s.src, loaded: !!s.textContent}))})")
        for line in logs[:12]:
            print(f"  [browser] {line}", flush=True)
        raise RuntimeError(f"Scene tidak siap dalam 60 detik. Status browser: {json.dumps(details, ensure_ascii=False)}. {exc}") from exc
    err = page.evaluate("window.__error || null")
    if err:
        raise RuntimeError("scene_js gagal: " + err)
    for l in logs[:8]:
        print("  [browser]", l, flush=True)
    return srv, browser, page


def render_preview(video_spec: dict, idx: int, out_dir: Path, three_js_code: str, times: list, width: int, height: int, watermark: str = ""):
    """Render beberapa still (PNG) pada waktu t tertentu, tanpa TTS. Cepat untuk iterasi visual."""
    title = video_spec.get("title", f"Video_{idx + 1}")
    slug = sanitize_filename(title)
    timeline = estimate_timeline(video_spec)
    print(f"[preview {idx + 1}] {title}  (durasi perkiraan {timeline['total_duration']:.1f}s)", flush=True)
    _, sync_playwright = _require_render_deps()
    outs = []
    with tempfile.TemporaryDirectory(prefix="clipper98_prev_") as tmp:
        with sync_playwright() as p:
            srv, browser, page = _open_stage(p, video_spec, timeline, three_js_code, Path(tmp), width, height, watermark=watermark)
            try:
                for t in times:
                    b64 = page.evaluate("window.__renderFrame", float(t))
                    fp = out_dir / f"preview_{idx + 1:02d}_{slug[:24]}_t{t:06.2f}.png"
                    fp.write_bytes(base64.b64decode(b64))
                    outs.append(fp)
                    print("  ->", fp.name, flush=True)
            finally:
                browser.close()
                srv.shutdown()
    return outs


def render_single_video(
    video_spec: dict,
    idx: int,
    queue_pos: int,
    queue_total: int,
    out_dir: Path,
    three_js_code: str,
    ffmpeg_bin: str,
    ffprobe_bin: str | None,
    width: int = 1080,
    height: int = 1920,
    fps: int = 30,
    preset: str = "medium",
    watermark: str = "",
    max_seconds: float = 0.0,
) -> dict:
    number = idx + 1
    title = video_spec.get("title", f"Video_{number}")
    slug = sanitize_filename(title)
    out_mp4 = out_dir / f"{number:02d}_{slug}.mp4"
    out_meta = out_dir / f"{number:02d}_{slug}.json"
    label = f"[{queue_pos}/{queue_total}]"

    def report_prog(frac: float, msg: str):
        overall = ((queue_pos - 1) + max(0.0, min(1.0, frac))) / max(1, queue_total) * 100.0
        emit("PROGRESS", f"{overall:.1f}", f"{label} {msg}")

    emit("VIDEO", number, "running")
    emit("STAGE", f"{label} Memulai produksi: {title}")
    report_prog(0.02, "Sintesis suara Edge-TTS...")

    with tempfile.TemporaryDirectory(prefix="clipper98_anim_") as tmp:
        work_dir = Path(tmp)

        print("  -> Sintesis suara edge-tts & mengukur timeline...", flush=True)
        report_prog(0.04, "Menyintesis narasi dengan Edge-TTS dan mengukur durasi...")
        timeline = generate_voiceover_timeline(video_spec, work_dir, ffmpeg_bin, ffprobe_bin)
        total_dur = timeline["total_duration"]
        if max_seconds and max_seconds > 0:
            total_dur = min(total_dur, float(max_seconds))
        total_frames = int(math.ceil(total_dur * fps))
        print(f"  -> Total durasi: {total_dur:.2f}s ({total_frames} frame @ {fps} fps)", flush=True)
        report_prog(0.15, f"Menyiapkan panggung 3D ({total_frames} frame)...")

        raw_video_mp4 = work_dir / "video_silent.mp4"
        ff_vid_cmd = [
            ffmpeg_bin, "-y", "-v", "error",
            "-f", "image2pipe", "-vcodec", "png", "-r", str(fps),
            "-i", "-",
            "-c:v", "libx264", "-crf", "17", "-preset", preset,
            "-pix_fmt", "yuv420p",
            str(raw_video_mp4),
        ]

        _, sync_playwright = _require_render_deps()
        with sync_playwright() as p:
            def stage_progress(message):
                report_prog(0.15, message)

            srv, browser, page = _open_stage(p, video_spec, timeline, three_js_code, work_dir, width, height,
                                             watermark=watermark, progress=stage_progress)
            report_prog(0.15, "Memulai FFmpeg untuk encoding video...")
            print("  -> Memulai encoding video H.264...", flush=True)
            ff_proc = subprocess.Popen(ff_vid_cmd, stdin=subprocess.PIPE)
            last_logged_pct = -1
            try:
                for f in range(total_frames):
                    t_sec = f / float(fps)
                    b64_png = page.evaluate("window.__renderFrame", t_sec)
                    ff_proc.stdin.write(base64.b64decode(b64_png))
                    if f % max(1, fps) == 0 or f == total_frames - 1:
                        frac = (f + 1) / max(1, total_frames)
                        pct = int(frac * 100)
                        report_prog(0.15 + 0.72 * frac, f"Render frame {f + 1}/{total_frames} ({pct}%)")
                        if pct != last_logged_pct:
                            print(f"  -> Render visual: {pct}% ({f + 1}/{total_frames})", flush=True)
                            last_logged_pct = pct
            finally:
                if ff_proc.stdin:
                    ff_proc.stdin.close()
                ff_proc.wait()

            if ff_proc.returncode != 0:
                raise RuntimeError("FFmpeg gagal meng-encode stream frame visual.")

            runtime_sfx = page.evaluate("window.__getSfxEvents()")
            browser.close()
            srv.shutdown()

        report_prog(0.90, "Mixing audio Edge-TTS + SFX + loudnorm...")
        print("  -> Mixing audio edge-tts + SFX + loudnorm...", flush=True)
        all_sfx = timeline["preset_sfx"] + (runtime_sfx or [])
        print(f"  -> Menyiapkan {len(timeline['beats'])} narasi, {len(all_sfx)} efek suara, dan musik latar...", flush=True)
        final_wav = build_mixed_audio(
            timeline=timeline,
            sfx_events=all_sfx,
            bgm_mood=video_spec.get("bgm", "curious"),
            work_dir=work_dir,
            ffmpeg_bin=ffmpeg_bin,
        )

        report_prog(0.96, "Menggabungkan video & audio final...")
        print("  -> Menggabungkan video dan audio, lalu menulis MP4 final...", flush=True)
        subprocess.run(
            [
                ffmpeg_bin, "-y", "-v", "error",
                "-i", str(raw_video_mp4),
                "-i", str(final_wav),
                "-c:v", "copy",
                "-c:a", "aac", "-b:a", "192k", "-ar", "44100",
                "-movflags", "+faststart",
                "-shortest",
                str(out_mp4),
            ],
            check=True,
        )

    beats = video_spec.get("beats") or video_spec.get("segments") or video_spec.get("scenes") or []
    tags = video_spec.get("hashtags") or video_spec.get("tags") or ["#shorts", "#edukasi", "#kamuharustau"]
    if isinstance(tags, str):
        tags = tags.split()
    tags = [t if str(t).startswith("#") else "#" + str(t) for t in tags]

    meta_payload = {
        "number": number,
        "title": title,
        "youtube_title": str(video_spec.get("youtube_title") or title)[:100],
        "description": video_spec.get("description", ""),
        "tags": tags,
        "target_market": video_spec.get("target_market", "ID"),
        "mp4_path": str(out_mp4),
        "file": out_mp4.name,
        "duration_seconds": total_dur,
        "voice": video_spec.get("voice", DEFAULT_VOICE),
        "rate": video_spec.get("rate", "+6%"),
        "narration": [b.get("text", "") for b in beats if isinstance(b, dict)],
    }
    out_meta.write_text(json.dumps(meta_payload, ensure_ascii=False, indent=2), encoding="utf-8")
    report_prog(1.0, "Selesai")
    print(f"  -> SELESAI: {out_mp4}", flush=True)
    return meta_payload


def write_metadata_md(outdir: Path, results: list[dict]) -> None:
    lines = [
        "# METADATA KONTEN - Video Edukasi 3D (KIT Studio v2)",
        "",
        f"Dibuat: {_dt.datetime.now().strftime('%Y-%m-%d %H:%M')}",
        "",
    ]
    for r in results:
        lines += [
            f"## {r['number']}. {r['title']}",
            "",
            f"- File: `{r['file']}`",
            f"- Durasi: {r['duration_seconds']:.1f} detik",
            f"- Voice: {r['voice']} ({r['rate']})",
            f"- Jumlah beat: {len(r['narration'])}",
            "",
            f"**Judul YouTube:** {r['youtube_title']}",
            "",
            "**Deskripsi:**",
            "",
            r["description"],
            "",
            f"**Hashtag:** {' '.join(r['tags'])}",
            "",
            "**Narasi:**",
            "",
        ]
        lines += [f"{i}. {t}" for i, t in enumerate(r["narration"], 1)]
        lines.append("")
    (outdir / "METADATA_KONTEN.md").write_text("\n".join(lines), encoding="utf-8")


def run_dependency_check():
    _require_render_deps()
    print(f"[OK] Python executable : {sys.executable}", flush=True)
    print(f"[OK] numpy             : {np.__version__}", flush=True)
    print("[OK] edge-tts          : tersedia", flush=True)
    print("[OK] playwright        : tersedia", flush=True)
    ffmpeg_bin, _ = find_ffmpeg_bins()
    print(f"[OK] FFmpeg            : {ffmpeg_bin}", flush=True)
    print("[OK] Semua dependensi Animated Engine v2 siap digunakan!", flush=True)


def main() -> int:
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except Exception:
            pass

    parser = argparse.ArgumentParser(description="Clipper98 Animated Engine v2 (Clipper98 UI Compatible)")
    parser.add_argument("job_file", nargs="?", help="Path ke file job_*.py yang berisi list VIDEOS")
    parser.add_argument("--job", "-j", dest="job_opt", default=None, help="Path alternatif ke file job_*.py")
    parser.add_argument("--list", action="store_true", dest="list_videos", help="Cetak daftar video manifest sebagai JSON tanpa render")
    parser.add_argument("--json", action="store_true", dest="json_out", help="Format output JSON")
    parser.add_argument("--check", "--check-deps", action="store_true", dest="check_deps", help="Cek kesiapan dependensi")
    parser.add_argument("--outdir", "--out-dir", "-o", dest="outdir", default="output_animated", help="Folder output .mp4")
    parser.add_argument("--default-voice", default=DEFAULT_VOICE, help="Voice Edge-TTS default dari UI Clipper98")
    parser.add_argument("--watermark", default="", help="Teks watermark channel dari UI Clipper98")
    parser.add_argument("--only", default="", help="Nomor video 1-based dari UI Clipper98, mis. 1,3-4")
    parser.add_argument("--index", type=int, default=-1, help="Render indeks video tertentu saja (0-based)")
    parser.add_argument("--fps", type=int, default=30, help="Frame rate output (default: 30)")
    parser.add_argument("--preset", default="medium", help="Preset x264 (default: medium)")
    parser.add_argument("--three", default=None, help="Path manual three.min.js lokal (opsional)")
    parser.add_argument("--max-seconds", type=float, default=0.0, help="Batasi durasi render (uji cepat)")
    parser.add_argument("--width", type=int, default=1080, help="Lebar video (default: 1080)")
    parser.add_argument("--height", type=int, default=1920, help="Tinggi video (default: 1920)")
    parser.add_argument("--preview", default=None, help="Render still PNG pada detik tertentu tanpa TTS, mis. --preview 0.5,4,9,14")
    args = parser.parse_args()

    raw_job = args.job_file or args.job_opt

    if args.check_deps or (not raw_job and not args.list_videos):
        run_dependency_check()
        return 0

    if not raw_job:
        print("ERROR: Path file job_*.py wajib diberikan.", file=sys.stderr, flush=True)
        return 1

    job_path = Path(raw_job).resolve()
    if not job_path.exists():
        print(f"ERROR: File job tidak ditemukan: {job_path}", file=sys.stderr, flush=True)
        return 1

    videos = load_videos_from_job(job_path)
    default_voice = normalize_voice(args.default_voice, DEFAULT_VOICE)

    # Terapkan default_voice bila item video di job tidak menuliskan voice eksplisit
    normalized_videos = []
    for vid in videos:
        v_copy = dict(vid)
        if not v_copy.get("voice") and not v_copy.get("voice_id"):
            v_copy["voice"] = default_voice
        else:
            v_copy["voice"] = normalize_voice(v_copy.get("voice") or v_copy.get("voice_id"), default_voice)
        normalized_videos.append(v_copy)

    if args.list_videos:
        print(build_manifest_list_json(normalized_videos), flush=True)
        return 0

    out_dir = Path(args.outdir).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    ffmpeg_bin, ffprobe_bin = find_ffmpeg_bins()
    if args.three and Path(args.three).exists():
        three_js_code = Path(args.three).read_text(encoding="utf-8")
    else:
        three_js_code = ensure_three_js()

    if args.index >= 0:
        if args.index >= len(normalized_videos):
            print(f"ERROR: Indeks {args.index} di luar jumlah video ({len(normalized_videos)}).", file=sys.stderr, flush=True)
            return 1
        targets = [(args.index, normalized_videos[args.index])]
    elif args.only:
        picked = parse_only(args.only, len(normalized_videos))
        targets = [(n - 1, normalized_videos[n - 1]) for n in picked]
    else:
        targets = list(enumerate(normalized_videos))

    if not targets:
        print("ERROR: Tidak ada video yang dipilih.", file=sys.stderr, flush=True)
        return 1

    if args.preview:
        times = [float(x) for x in args.preview.split(",") if x.strip()]
        for idx, vid in targets:
            render_preview(vid, idx, out_dir, three_js_code, times, args.width, args.height, watermark=args.watermark)
        return 0

    emit("JOB", len(targets))
    results, failed = [], 0
    for q_pos, (idx, vid) in enumerate(targets, 1):
        number = idx + 1
        try:
            meta = render_single_video(
                video_spec=vid,
                idx=idx,
                queue_pos=q_pos,
                queue_total=len(targets),
                out_dir=out_dir,
                three_js_code=three_js_code,
                ffmpeg_bin=ffmpeg_bin,
                ffprobe_bin=ffprobe_bin,
                width=args.width,
                height=args.height,
                fps=args.fps,
                preset=args.preset,
                watermark=args.watermark,
                max_seconds=args.max_seconds,
            )
            results.append(meta)
            write_metadata_md(out_dir, results)
            emit("VIDEO", number, "done", meta["mp4_path"])
        except KeyboardInterrupt:
            raise
        except Exception as exc:
            failed += 1
            emit("VIDEO", number, "failed", str(exc)[:300])
            print(f"ERROR [{q_pos}/{len(targets)}] {vid.get('title', number)}: {exc}", flush=True)

    emit("DONE", len(results), failed)
    return 0 if failed == 0 else 3


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(130)
