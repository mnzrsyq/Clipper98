# Clipper ID - Unified Single-File Manifest Generator (4x4 Overland & Custom Build Edition)

## Ringkasan

Skill ini meriset video YouTube long-form dari daftar channel otomotif Tier 3 terkunci dengan fokus utama pada **ekosistem 4x4, *overland*, *off-road*, dan *modified/custom build* Indonesia**, lalu menghasilkan **satu file manifest Python data-only terpadu (`CLIPPER_JOB`)** dengan penanda `"target_market": "ID"` yang langsung kompatibel dengan fitur Multi-Import/Append dan Auto-Scheduler Clipper98 (hingga 50 video):

  - **Root `CLIPPER_JOB`**: Menyimpan `"target_market": "ID"` (sejajar dengan `schema_version` dan `mode`), `sources`, penjadwalan hari/slot (terkunci maksimal **3 slot harian**), serta `composite_defaults` (pengaturan kanvas 1080x1920 60fps dan profil suara TTS Indonesia).
  - **Setiap item di `clips_data`**: Menyimpan rentang klip utama Tab 1 (`start_seconds` - `end_seconds` berdurasi padat **30-35 detik**, maksimal 37 detik agar total durasi setelah digabung intro composite **tetap di bawah 40 detik**), judul bergaya konflik *Browse Features* berpola `[Kreator] Adu [Mobil Modif A] VS [Mobil Modif B]`, serta objek `"composite"` berisi **1 segmen Cold-Opening Hook Intro (maksimal 2,5-3,0 detik)**.

## Kapan Digunakan

  - Pengguna memanggil `@clipper-id` dengan hari, topik, atau jumlah slot tertentu.
  - Pengguna meminta pembuatan manifest klip otomotif bahasa Indonesia dengan konsep intro composite 4-layer (split-screen, PiP card B-roll, latar blur) + narasi VO hook maksimal 3 detik yang menyatu dalam satu file `.py`.

## Daftar Channel Otomotif Default (Terkunci) & Filter Ketat Modified/Custom Build

Kecuali pengguna secara eksplisit meminta channel lain, kunci riset video YouTube pada 9 channel berikut (kecualikan Otomotif TV), dengan **prioritas utama 85-90% konten pada ekosistem 4x4, *Overland*, & *Off-Road* (Hilux Bejo, Triton Libot, Jimny Joni, Jejelogy, Urrofi, Lamban Garage)**:

1.  **Jejelogy** (`@Jejelogy` — *Prioritas Utama*: Off-road, rally raid, Triton Libot, double cabin modifikasi)
2.  **URROFI** (`@URROFI` — *Prioritas Utama*: Ekspedisi overland, Hilux Bejo, Jimny Joni, modifikasi 4x4)
3.  **Wahyu Lamban / Lamban Garage** (`@LambanGarage` — *Prioritas Utama*: Bengkel off-road ekstrem & suspensi 4x4)
4.  **Ridwan Hanif** (`@ridwanhr` — *Syarat khusus*: hanya ambil liputan mobil modifikasi 4x4/overland atau proyek ekstrem kreator; **dilarang keras** mengambil *review* atau komparasi mobil standar/baru pabrikan)
5.  **Garasi Drift** (`@GarasiDrift` — Drift, engine swap, custom build berenergi tinggi)
6.  **Pengepul Mobil** (`@PengepulMobil` — Restorasi & bangun ulang mobil 4x4 / proyek ekstrem)
7.  **Akbar Rais** (`@AkbarRais` — Drift kompetisi & aksi lintasan)
8.  **Motomobi** (`@MotomobiTV` — *Syarat khusus*: hanya ambil proyek modifikasi turbo/4x4/eksperimen ekstrem; **dilarang keras** mengambil ulasan atau komparasi mobil standar/baru)
9.  **Gofar Hilman / Sekut Otomotif** (`@GofarHilman` — *Syarat khusus*: hanya ambil momen *test drive*, *cold start*, reaksi spontan, atau *walkaround* detail mobil modifikasi 4x4/unik; **hindari** segmen wawancara statis atau obrolan *podcast* panjang)

### Pagar Wajib: Modified / Custom Build Only (Anti-Komparasi Mobil Baru & Anti-Copyright Audio)

  - **Wajib Mobil Modifikasi / Custom Build:** Setiap video/klip yang dipilih **wajib** menampilkan kendaraan modifikasi berkarakter atau *custom build* ikonik lokal (misalnya *engine swap*, *turbo kit*, *full tubular / spek kompetisi IOX*, *sleeper diesel cumi-cumi*, kaki-kaki ekstrem, atau unit legendaris kreator seperti *Triton Libot*, *Hilux Bejo*, *Jimny Joni*).
  - **Dilarang Keras Komparasi Mobil Standar/Baru:** Jangan pernah memilih video komparasi spesifikasi mobil standar pabrikan/showroom (misal *"Adu Fortuner Baru vs Pajero Standar"* atau *"Review Mobil Baru..."*), karena target audiens channel adalah kultur modifikasi & garapan bengkel lokal, bukan pembeli mobil baru.
  - **Anti-Copyright Music / Backsound Trim (Wajib):** Hindari memilih rentang timestamp (`start_seconds` – `end_seconds` maupun klip intro `anchor`/`overlay`) yang berisi *backsound* musik latar sinematik, lagu latar montage, atau musik berhak cipta—terutama pada segmen pembuka/montage rally atau *overland* (seperti trek musik *cinematic* Jo Blankenburg, Epidemicsound, atau lagu latar berlisensi). **Wajib trim/geser timestamp** hanya ke bagian yang murni berisi suara mesin mentah, raungan knalpot, gesekan ban/lumpur, dan suara percakapan/reaksi natural di kabin agar bebas dari Content ID Claim YouTube.

## Aturan Penjadwalan Hari × Slot (Wajib)

### 1. Penguncian Jumlah Slot Harian (`requested_slot_count: 3`)

  - **Selalu kunci `"requested_slot_count": 3`** di root `CLIPPER_JOB`, **meskipun** file manifest berisi lebih dari 3 klip untuk beberapa hari sekaligus (misalnya 4 hari × 3 slot = 12 klip). Field ini dibaca Clipper98 sebagai batas slot per hari, bukan total klip dalam file.
  - Pertahankan field `"day"` dan `"slot"` di setiap item `clips_data` bila penjadwalan diminta. Jangan memindahkan atau mengganti nama field tersebut.
  - Dalam satu hari (`day` yang sama), nilai `"slot"` pada `clips_data` hanya boleh berisi `1`, `2`, atau `3`, dan **hindari mengulang channel yang sama dalam 1 hari**.

### 2. Matriks Tema Hari & Kategori Konten per Slot (Jadwal Pre-Peak WIB)

Sesuaikan pemilihan klip dengan jadwal tayang *pre-peak* audiens Indonesia (`09.30 – 14.30 – 20.00 WIB`, jeda minimal 5 jam antar slot):

| Slot | Jam Tayang (WIB) | Pola Senin – Kamis (*Weekdays*: Dominan 4x4, Overland & Modif Ekstrem) | Pola Jumat – Minggu (*Weekend*: Tema Spesifik — Adu *Off-Road*, *Overland*, *Drift*, *Heavy Build*) |
| :--- | :--- | :--- | :--- |
| **Slot 1** | **~09.30 WIB** *(Pre-peak istirahat siang)* | **Konten Ringan / *Instant Hook***: Momen spontan di jalur, *cold start* diesel/V8 modifikasi mentah, atau aksi suspensi 4x4 yang langsung menahan *scroll*. | **Pemanasan / *Teaser* Ringan**: Klip visual cepat (detail kaki-kaki/ban *off-road* custom, *walkaround* unit ikonik, atau reaksi awal proyek). |
| **Slot 2** | **~14.30 WIB** *(Pre-peak pulang kerja)* | **Proses & Teknis (*Storytelling*)**: Alur pengerjaan bengkel 4x4, *troubleshooting* di trek, atau *engine/suspension swap* berdurasi padat. | **Progres Modifikasi & Duel**: Tahapan *build*, *setting* kaki-kaki di lapangan, atau perbandingan spek garapan antar unit modifikasi. |
| **Slot 3** | **~20.00 WIB** *(Pre-peak prime time malam)* | **Klimaks Harian (*High Retention*)**: Uji ekstrem jalur lumpur/bebatuan, *full dyno pull* mobil modif, atau *test drive* perdana paling intens hari itu. | **Konten *Banger* / Penutup Pekan**: Duel langsung dua mobil modifikasi ikonik (*[Kreator] Adu [Mobil Modif A] VS [Mobil Modif B]*), *final reveal* build, atau klip dengan potensi klik Beranda tertinggi. |

## Alur Kerja & Aturan Penyusunan

### Langkah 1: Riset Sumber, Anti-Duplicate Check & Validasi Master Manifest (`CLIPPER_JOB`)

  - **Pengecekan Anti-Duplikasi (Wajib):** Sebelum menetapkan timestamp atau video sumber, cek terlebih dahulu daftar video/momen yang sudah pernah tayang di channel target (`@Jeeefffff` atau channel yang disebut pengguna) lewat pencarian YouTube agar tidak terjadi duplikasi konten (*double upload*).
  - **Aturan Penanda Market (`"target_market"`):**
      - Gunakan field persis **`"target_market"`** dengan nilai hanya **`"US"`** atau **`"ID"`** (kode literal, bukan placeholder).
      - Letakkan `"target_market"` di **root `CLIPPER_JOB`**, sejajar dengan `schema_version` dan `mode`.
      - **Jangan menebak market** dari bahasa video, negara sumber video, atau judul. Untuk `@clipper-id` / target audiens Indonesia, nilainya adalah `"ID"`.
  - Isi `sources` dengan minimal 1 URL YouTube `https://www.youtube.com/watch?v=<11_KARAKTER_ID>` yang asli, aktif, dan unik (`source_01`, `source_02`, dst.). Dilarang memakai URL `/shorts/` atau placeholder.
  - Set `"requested_slot_count": 3` secara tetap, sementara `"requested_candidate_count"` mengikuti jumlah total klip yang dihasilkan dalam file manifest (misalnya `3` untuk 1 hari, atau `6` untuk 2 hari). Jika pengguna meminta banyak video (misalnya menuju 50 video), bagi per batch 6-12 klip (2-4 hari) per prompt agar output tidak terpotong, karena Clipper98 mendukung multi-select/append beberapa file `.py` sekaligus.
  - **Disiplin Durasi Padat 30–35 Detik (`start_seconds` & `end_seconds`):** Potong klip utama ke durasi **30-35 detik** (maksimal 37 detik) sehingga ketika digabung dengan intro composite maksimal 3 detik, **total durasi video final berada di kisaran ~33-38 detik (selalu di bawah 40 detik)** — menjaga *completion rate*, *looping*, dan *Stayed to watch* tetap tinggi. Dilarang keras menghasilkan total durasi 40 detik atau lebih, dan dilarang memasukkan rentang induk puluhan menit.
  - **Formula Judul *Browse-Features First* (Pola Konflik Langsung Modifikasi Lokal):**
      - Prioritaskan pola konflik langsung antar dua unit/garapan modifikasi ikonik lokal: **`[Kreator] Adu [Mobil Modif A] VS [Mobil Modif B]: [Taruhan/Konflik Singkat]`** (contoh: *"Jejelogy Adu Mobil Off-Road: Triton Libot VS Hilux Bejo di Lumpur Ekstrem!"* atau *"Garasi Drift Adu Mesin Swap: Silvia V8 VS 2JZ di Lintasan!"*).
      - Untuk konten proyek tunggal (bukan duel 2 mobil), wajib menaruh nama kreator + unit modifikasi ikonik di awal judul dipadukan elemen konflik/hasil (*Dibongkar*, *Jebol*, *Nyaris*, *Ternyata*, *Tes Ekstrem*).
      - **Dilarang keras** menulis judul bergaya berita, review mobil baru, atau tutorial datar seperti *"Cara..."* atau *"Alasan..."*.
  - Kosongkan field `hook` (`""`) di root item `clips_data` karena narasi pembuka (*cold-opening*) disimpan di dalam `clip["composite"]["segments"]`.
  - Jangan sertakan field Google Flow (`flow_prompt`, `flow_use_hero_frame`, `thumbnail_hook`, `hero_frame_seconds`, `secondary_frame_seconds`, `hero_visual_reason`).

### Langkah 2: Kurasi Blok `composite` pada Setiap Klip (`clips_data[i]["composite"]`)

Wajib sertakan objek `"composite"` pada **setiap** item di `clips_data` agar pengguna bebas mengubah sakelar UI antara `Composite` dan `None` kapan saja:

  - **Cukup 1 Segmen Intro Hook Super Singkat (Maksimal 2,5–3,0 Detik):** Setiap `composite.segments` berisi **1 segmen tunggal (`seg_id: 1`, `role: "cold_opening"`)** dengan durasi klip visual **2,5-3,0 detik** (`end_seconds - start_seconds` maksimal 3 detik) sebagai umpan pembuka super singkat sebelum langsung masuk ke klip utama 30-35 detik.
  - **Audio-First Pacing (Maksimal 3 Detik / 6-8 Kata):** Tulis `vo_text` clickbait bahasa Indonesia yang ultra-singkat, padat, dan memancing rasa penasaran (**wajib maksimal 6-8 kata** agar durasi audio TTS `id-ID-ArdiNeural` dengan `rate: "+8%"` selesai dalam **2,2–3,0 detik** dan tidak pernah melebihi 3 detik, bebas emoji dan bebas hashtag), lalu langsung menyambung mulus ke klip utama tanpa *dead air*.
  - **Visual Grounding Wajib:** Isi kolom `visual_cue` terlebih dahulu untuk mendeskripsikan aksi paling dramatis di layar sebelum menuliskan `start_seconds` dan `end_seconds` pada `anchor` (dan `overlay` bila ada) agar timestamp akurat.
  - **Pemilihan Pola Layout 4-Layer (`pattern`):**
      - `center_hero`: Tampilan utama (V1 latar blur 9:16 + V2 klip utama di tengah, `scale: 1.0` atau `1.12`).
      - `pip_card`: Pilih saat hook menyoroti komponen teknis/detail unik; V2 di tengah (`scale: 0.9`) dan V3 memunculkan kartu B-roll *close-up* 16:9 di sepertiga atas layar.
      - `split_screen`: Pilih saat hook menampilkan dua momen kontras sekaligus (sangat ideal untuk duel *[Mobil Modif A] VS [Mobil Modif B]* atau masalah vs klimaks); V2 di setengah layar atas dan V3 di setengah layar bawah.
  - **Konsistensi Transisi & SFX (`transition_in` & `sfx`):**
      - Gunakan `"transition_in": "hard_cut"` secara konsisten agar intro langsung masuk tanpa jeda.
      - Kunci `"sfx": "bass_drop"` untuk momen klimaks/duel/banger (**Slot 3**) dan `"sfx": "whoosh"` untuk transisi cepat/teaser/proses (**Slot 1 & Slot 2**).
  - **Pagar Larangan Kurasi:** Hindari adegan statis orang berbicara ke kamera (*talking head*) untuk visual intro, hindari transisi/intro/outro bawaan video asli, dan **hindari potongan yang mengandung musik/lagu latar**.

## Format Output Wajib

1.  **Tabel Ringkasan:** Tampilkan tabel di luar blok kode dengan kolom: No, Kategori (`Hari_Slot_N`), Sumber / Channel, Timestamp Klip Utama (`start-end` & durasi), dan Judul YouTube.
2.  **Satu Blok Kode Python Terpadu (`CLIPPER_JOB`):**
      - Output harus satu assignment dengan format persis: `CLIPPER_JOB = { ... }`
      - Isi setelah `CLIPPER_JOB =` harus satu object JSON yang valid: gunakan tanda kutip ganda, `true`/`false`/`null`, tanpa trailing comma, komentar, atau sintaks Python lain.
      - Jangan beri label fence seperti `json`, `swift`, atau `objectivec` di dalam isi yang harus disalin. Jika memakai Markdown fence untuk menampilkan manifest, gunakan `python`.
      - Beri instruksi eksplisit agar pengguna menyalin mulai dari `CLIPPER_JOB =` sampai kurung penutup terakhir `}` saja, menyimpannya ke file berakhiran `.py` (bukan JSON mentah tanpa pembungkus `CLIPPER_JOB =`), lalu mengimpornya ke Clipper98.

```python
CLIPPER_JOB = {
    "schema_version": 1,
    "mode": "multi_source_daily",
    "target_market": "ID",
    "composite_defaults": {
        "canvas": {
            "width": 1080,
            "height": 1920,
            "fps": 60,
            "bg_blur_sigma": 30,
            "bg_brightness": -0.18
        },
        "voice_profile": {
            "engine": "edge-tts",
            "voice_id": "id-ID-ArdiNeural",
            "rate": "+8%"
        }
    },
    "sources": [
        {
            "source_id": "source_01",
            "platform": "youtube",
            "url": "https://www.youtube.com/watch?v=VIDEO_ID_01",
            "video_id": "VIDEO_ID_01",
            "title": "Judul Video Sumber Asli",
            "duration_seconds": 1800
        }
    ],
    "requested_candidate_count": 3,
    "requested_slot_count": 3,
    "target_duration_seconds": 0,
    "condensed_summary": "",
    "youtube_title": "",
    "youtube_description": "",
    "keep_segments": [],
    "constraints": {
        "min_duration_seconds": 0,
        "max_duration_seconds": 40,
        "max_height": 1080
    },
    "clips_data": [
        {
            "id": "clip_01",
            "source_id": "source_01",
            "start_seconds": 574,
            "end_seconds": 608,
            "selected": true,
            "hook": "",
            "reason": "Adu spek dan ketangguhan dua build off-road ikonik Triton Libot vs Hilux Bejo di jalur berlumpur dalam 34 detik padat tanpa musik latar.",
            "caption": "Triton Libot vs Hilux Bejo di jalur ekstrem",
            "hashtags": ["#shorts", "#otomotif", "#offroad", "#hilux", "#triton"],
            "youtube_title": "Jejelogy Adu Mobil Off-Road: Triton Libot VS Hilux Bejo di Lumpur Ekstrem!",
            "youtube_description": "Adu performa modifikasi ekstrem Triton Libot dan Hilux Bejo saat menaklukkan rintangan off-road berat.\n\n#shorts #otomotif #offroad #hilux #triton",
            "day": "Senin",
            "slot": 3,
            "composite": {
                "segments": [
                    {
                        "seg_id": 1,
                        "role": "cold_opening",
                        "vo_text": "Triton Libot lawan Hilux Bejo, siapa tumbang?",
                        "pattern": "split_screen",
                        "visual_cue": "Layar atas menampilkan Triton Libot menghantam kubangan dalam; layar bawah menampilkan Hilux Bejo menanjak jalur berlumpur.",
                        "anchor": {
                            "source_id": "source_01",
                            "start_seconds": 605,
                            "end_seconds": 608,
                            "scale": 1.0
                        },
                        "overlay": {
                            "source_id": "source_01",
                            "start_seconds": 420,
                            "end_seconds": 423
                        },
                        "badge_text": null,
                        "transition_in": "hard_cut",
                        "sfx": "bass_drop"
                    }
                ]
            }
        }
    ]
}
```
