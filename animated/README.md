# Animated 3D Lab

Tab **Animated** di Clipper98 membuat video edukasi vertikal 3D (1080x1920, 30 fps) dari satu file job `.py`.

## Alur
1. **IMPORT JOB (.PY)** - pilih file yang berisi `VIDEOS = [...]` (lihat `job_animated_example.py`).
2. Isi **Channel Watermark** (opsional), pilih voice default, dan folder output.
3. **START RENDER**. Progress bar dan log berjalan real-time; **STOP** menghentikan proses.

Run pertama memasang Python, `edge-tts`, `playwright` dan Chromium (sekali saja, sekitar 200 MB) dan mengunduh Three.js.

## CLI
    python animated_engine.py "<job.py>" --outdir "<folder>" --watermark "@NamaChannel"
Opsi lain: `--default-voice`, `--only 1,3-4`, `--fps`, `--preset`, `--three <three.min.js>`, `--max-seconds N`, `--check`.
Dependensi: `pip install edge-tts playwright` lalu `python -m playwright install chromium`; `ffmpeg` (dan idealnya `ffprobe`) di PATH.

## Aturan engine
- Hanya **edge-tts**, satu panggilan per kalimat. Voice non-Edge ditolak; nama voice tidak valid diganti voice default.
- Durasi tiap kalimat diukur dengan ffprobe dan disimpan ke `_work/<video>/timeline.json`. Animasi 3D dan subtitle `.ass` dibuat dari timeline yang sama, jadi sinkron.
- Output: `NN_judul.mp4` (H.264 yuv420p, CRF 20, AAC 44.1 kHz, subtitle burned-in) dan `METADATA_KONTEN.md`.
- Satu video gagal tidak menghentikan antrean.

## Protokol progres (untuk UI)
    @@JOB|n   @@VIDEO|no|running|done|failed|info   @@STAGE|pesan   @@PROGRESS|persen|pesan   @@DONE|ok|gagal
Baris lain adalah log biasa, mis. `[2/5] Render frame 240/1200`. Exit code: 0 ok, 3 sebagian gagal, 1 fatal, 2 dependensi kurang.

## Offline / kustomisasi
Letakkan `three.min.js` (r149) di `animated/vendor/` bila PC tidak bisa mengunduhnya. Adegan 3D ada di string `SCENE_JS` dalam `animated_engine.py`.
