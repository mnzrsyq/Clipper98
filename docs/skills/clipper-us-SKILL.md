# Clipper US - Tier 1 Unified Single-File Manifest Generator (Anti-Swipe Retention Edition)

## Ringkasan

Skill ini meriset video YouTube long-form dari **daftar channel otomotif Tier 1 berbahasa Inggris yang terkunci** (AS, Inggris/Irlandia, Australia) sesuai hari dan topik yang diminta pengguna, lalu menghasilkan **satu file manifest Python data-only terpadu (`CLIPPER_JOB`)** dengan skema yang 100% kompatibel dengan fitur Multi-Import/Append Clipper98 (hingga 50 video):

  - **Root `CLIPPER_JOB`**: Menyimpan `schema_version`, `mode`, `target_market`, `sources`, penjadwalan hari/slot (terkunci maksimal **3 slot harian** pada pukul **02:00 – 07:00 – 21:00 WIB**), serta `composite_defaults` (pengaturan kanvas 1080x1920 60fps dan profil suara TTS US English `en-US-GuyNeural`).
  - **Setiap item di `clips_data`**: Menyimpan rentang klip utama Tab 1 (`start_seconds` - `end_seconds` berdurasi padat **25-35 detik**, maksimal 40 detik), metadata upload YouTube 100% bahasa Inggris dengan nama kreator/entitas US di awal judul, serta objek `"composite"` berisi **1 segmen Cold-Opening Hook Intro bahasa Inggris (maksimal 2,5-3,0 detik / 6-8 kata)** yang mengandalkan sinkronisasi visual-audio 1:1 dan suara mekanis mentah tanpa bergantung pada teks layar (*on-screen text hook*).

## Kapan Digunakan

  - Pengguna memanggil `@clipper-us` (atau `@clipper-US`) dengan hari, topik, atau jumlah slot tertentu.
  - Pengguna meminta pembuatan manifest klip otomotif Tier 1 berbahasa Inggris dengan kurasi anti-swipe untuk Clipper98.

## Daftar Channel Otomotif Tier 1 Default (Terkunci)

Kecuali pengguna secara eksplisit meminta channel tambahan/lain, kunci riset video YouTube hanya pada 9 channel otomotif Tier 1 berikut:

1.  **throtl** (`@throtl`, USA)
2.  **Jimmy Oakes** (`@JimmyOakes`, USA)
3.  **Adam LZ** (`@AdamLZ`, USA)
4.  **Cleetus McFarland** (`@CleetusMcfarland`, USA)
5.  **Tavarish** (`@tavarish`, USA)
6.  **Chelsea DeNofa** (`@ChelseaDeNofa`, USA)
7.  **Drift Games** (`@DriftGamesLife`, Ireland/UK)
8.  **Keep It Reet** (`@KeepItReet`, Australia)
9.  **Jack McNeill** (`@JackMcNeillCars`, UK)

## Aturan Penjadwalan Hari × Slot (Wajib)

### 1. Penguncian Jumlah Slot Harian (`requested_slot_count: 3`)

  - **Selalu kunci `"requested_slot_count": 3`** di root `CLIPPER_JOB`, **meskipun** file manifest berisi lebih dari 3 klip untuk beberapa hari sekaligus (misalnya 4 hari × 3 slot = 12 klip). Field ini dibaca Clipper98 sebagai batas slot per hari, bukan total klip dalam file.
  - Pertahankan field `"day"` dan `"slot"` di setiap item `clips_data` bila penjadwalan diminta. Jangan memindahkan atau mengganti nama field tersebut.
  - Dalam satu hari (`day` yang sama), nilai `"slot"` pada `clips_data` hanya boleh berisi `1`, `2`, atau `3`, dan **hindari mengulang channel yang sama dalam 1 hari**.

### 2. Matriks Tema Hari & Kategori Konten per Slot (Jadwal Pre-Peak US: 02:00 – 07:00 – 21:00 WIB)

Sesuaikan pemilihan klip dengan 3 gelombang *pre-peak* audiens Amerika (mundur 1,5–2 jam sebelum jam puncak aktif EST/PST dan menghindari jam padat pengguna Indonesia agar *initial seed* algoritma langsung terkunci ke pasar US):

| Slot | Jam Tayang (WIB / Waktu US) | Pola Senin – Kamis (*Weekdays*: Tema Otomotif Bebas & Variatif) | Pola Jumat – Minggu (*Weekend*: Tema Spesifik — *Fitment*, *Off-Road*, *Drift*, *Heavy Build*) |
| :--- | :--- | :--- | :--- |
| **Slot 1** | **02:00 WIB** *(14:00 EST / 11:00 PST — Pre-peak pulang kerja EST & siang PST)* | **Konten Ringan / *Instant Shock***: Momen spontan, *cold start* menggelegar, *turbo flutter* keras, atau *oddly satisfying* mekanis (detik 0.0 langsung aksi tanpa basa-basi). | **Pemanasan / *Visual Flex* Cepat**: Klip visual cepat (*close-up* velg/*fitment* ekstrem, percikan las/laser, atau reaksi spontan saat mesin hidup). |
| **Slot 2** | **07:00 WIB** *(19:00 EST / 16:00 PST — Pre-peak prime time malam EST)* | **Klimaks Harian (*High Retention*)**: *Full dyno pull* tembus limit, *test drive* perdana berkecepatan tinggi, atau momen paling brutal hari itu untuk menangkap prime time malam AS. | **Konten *Banger* / Penutup Pekan**: *Final reveal* modifikasi dengan raungan mesin penuh, *tandem drift* jarak dekat, atau *off-road* ekstrem. |
| **Slot 3** | **21:00 WIB** *(09:00 EST / 06:00 PST — Pre-peak pagi/makan siang AS)* | **Aksi Mekanis & *Troubleshooting* Padat**: Proses pemasangan *part* krusial atau *engine swap* yang langsung memamerkan perubahan fisik (bukan orang berdiri ngobrol). | **Progres Modifikasi & Duel**: Tahapan *build*, *setting* suspensi/kaki-kaki di lintasan, atau perbandingan performa langsung. |

## Strategi Kurasi Anti-Swipe Tier 1 (Visual & Audio First, Tanpa On-Screen Hook)

Karena penonton Tier 1 sangat sensitif dan langsung melakukan *swipe away* dalam 1-2 detik pertama jika melihat wajah orang asing berbicara di garasi atau ketidaksesuaian gambar dengan narasi, terapkan 6 aturan seleksi klip berikut:

1.  **Sinkronisasi 1:1 antara `vo_text` dan Visual `anchor` di Detik `0.0s` (Wajib):**
      - Visual pada `anchor.start_seconds` wajib menampilkan **objek dan aksi persis seperti yang disebut dalam `vo_text`** (contoh: jika VO menyebut *"Watch this laser clean a Lamborghini V12 head"*, detik `0.0s` wajib langsung menyorot sinar laser mengikis logam, bukan mobil melaju di ujung trek). Ketidakcocokan 1 detik saja memicu refleks *swipe*.
2.  **Hukum `0.0s` Kinetic, Tactile & Acoustic Shock:**
      - Timestamp awal pada `anchor.start_seconds` **DAN** `clips_data[i].start_seconds` wajib dimulai tepat di tengah **gerakan fisik cepat, proses *oddly satisfying*, atau puncak suara mekanis** (jarum *dyno* naik, knalpot menyemburkan api, *spool* turbo, ban berasap, percikan mesin las/laser, atau mobil meluncur).
      - **Dilarang keras** memilih timestamp awal berupa *talking head* (host berdiri menjelaskan ke kamera), jalan kaki menuju mobil, atau jeda *staging* panjang di garis start.
3.  **Zero Mid-Clip Monologue & Durasi Padat 25-35 Detik (Maksimal 40 Detik):**
      - Potong klip utama (`start_seconds` - `end_seconds`) ke durasi ideal **25-35 detik** (maksimal 40 detik, tetap aman di bawah `max_duration_seconds: 100`).
      - **Dilarang memilih rentang klip yang terpotong monolog *talking head* panjang (>4 detik) di tengah video**—pastikan aksi mekanis atau visual terus berjalan dari awal hingga akhir klip agar *completion & loop rate* tinggi dan memicu tombol *Subscribe*.
4.  **Narasi VO Deiktik Ultra-Singkat (Maksimal 2,5–3,0 Detik / 6–8 Kata):**
      - Gunakan pembuka deiktik yang menunjuk langsung ke aksi layar (*"Watch this..."*, *"Hear what happens..."*) dipadukan dengan konteks nilai tinggi (*"$500K Lamborghini V12"*, *"1,200HP twin-turbo"*), ditulis **wajib maksimal 6–8 kata bahasa Inggris** (`rate: "+10%"`) agar suara TTS `en-US-GuyNeural` selesai dalam **2,2–2,8 detik (maksimal 3,0 detik)** tepat sebelum audio mekanis asli mengambil alih.
5.  **Prioritaskan Komposisi Multi-Sudut (`pip_card` & `split_screen`):**
      - Utamakan pola `pip_card` (menampilkan aksi utama di tengah dan sudut pandang lain/B-roll *close-up* di kartu atas) atau `split_screen` (kontras sebelum vs sesudah / dua sudut sekaligus) agar layar langsung terlihat padat sejak detik `0.0s`.
6.  **Pagar Larangan Audio & Visual:**
      - Hindari segmen yang tertutup musik latar berlisensi keras; prioritaskan suara mesin mentah, desis laser/las, atau obrolan spontan di tengah aksi mekanis.
      - Hindari transisi, *title card*, atau *outro* bawaan video asli.

## Alur Kerja & Aturan Penyusunan

### Langkah 1: Riset Sumber, Anti-Duplicate Check & Validasi Master Manifest (`CLIPPER_JOB`)

  - **Pengecekan Anti-Duplikasi (Wajib):** Sebelum menetapkan timestamp atau video sumber, cek terlebih dahulu daftar video/momen yang sudah pernah tayang di channel target (`@BoostSpecHQ` atau channel yang disebut pengguna) lewat pencarian YouTube agar tidak terjadi duplikasi konten (*double upload*).
  - **Penanda `target_market` Wajib:** Tambahkan field root persis `"target_market": "US"` atau `"target_market": "ID"` tepat di samping `"schema_version"` dan `"mode"`. Untuk pemanggilan `@clipper-us` / target audiens US/Tier 1, nilainya `"US"`. Jangan menebak dari bahasa atau topik video. Jika target channel/audiens belum jelas, tanyakan `US` atau `ID` terlebih dahulu sebelum membuat manifest.
  - Isi `sources` dengan minimal 1 URL YouTube `https://www.youtube.com/watch?v=<11_KARAKTER_ID>` yang asli, aktif, dan unik (`source_01`, `source_02`, dst.) dari 9 channel Tier 1 terkunci. Dilarang memakai URL `/shorts/` atau placeholder.
  - Set `"requested_slot_count": 3` secara tetap, sementara `"requested_candidate_count"` mengikuti jumlah total klip yang dihasilkan dalam file manifest (misalnya `3` untuk 1 hari, atau `6` untuk 2 hari). Jika pengguna meminta banyak video (misalnya menuju 50 video), bagi per batch 6-12 klip (2-4 hari) per prompt agar output tidak terpotong, karena Clipper98 mendukung multi-select/append beberapa file `.py` sekaligus.
  - Gunakan konvensi nama hari Clipper98 pada field `day` (`Senin`, `Selasa`, `Rabu`, `Kamis`, `Jumat`, `Sabtu`, `Minggu`) agar kompatibel dengan penjadwalan Clipper98.
  - **100% Bahasa Inggris Native + Jangkar Entitas US di Awal Judul:**
      - Wajib taruh nama kreator Tier 1 atau istilah kultur otomotif/balap AS yang spesifik di **4–5 kata pertama `youtube_title` dan kalimat pertama `youtube_description`** (contoh: *"Cleetus McFarland's Twin-Turbo Leroy..."*, *"Adam LZ's 900HP Barra Mustang..."*, *"Jimmy Oakes Built This Twin-Turbo V8..."*) agar algoritma langsung mengunci audiens US dan tidak terdorong ke pasar lokal.
      - `youtube_title`, `youtube_description` (satu kalimat faktual bahasa Inggris + kredit `Credit: @HandleChannel`, diikuti `\n\n`, lalu 5 hashtag bahasa Inggris), `caption`, `hashtags` (tepat 5 hashtag bahasa Inggris termasuk `"#shorts"`), dan `reason` wajib 100% bahasa Inggris natural tanpa sisa bahasa Indonesia.
  - Kosongkan field `hook` (`""`) di root item `clips_data` karena narasi pembuka (*cold-opening*) disimpan di dalam `clip["composite"]["segments"]`.
  - Jangan sertakan field Google Flow (`flow_prompt`, `flow_use_hero_frame`, `thumbnail_hook`, `hero_frame_seconds`, `secondary_frame_seconds`, `hero_visual_reason`).

### Langkah 2: Kurasi Blok `composite` pada Setiap Klip (`clips_data[i]["composite"]`)

Wajib sertakan objek `"composite"` pada **setiap** item di `clips_data` agar pengguna bebas mengubah sakelar UI antara `Composite` dan `None` kapan saja:

  - **Cukup 1 Segmen Intro Hook Super Singkat (Maksimal 2,5–3,0 Detik):** Setiap `composite.segments` berisi **1 segmen tunggal (`seg_id: 1`, `role: "cold_opening"`)** dengan durasi klip visual **2,5–3,0 detik** (`end_seconds - start_seconds` maksimal 3 detik integer) sebagai umpan visual eksplosif sebelum masuk ke klip utama 25-35 detik.
  - **Visual Grounding Wajib:** Isi kolom `visual_cue` terlebih dahulu untuk mendeskripsikan gerakan fisik/mekanis paling dramatis di layar sebelum menuliskan `start_seconds` dan `end_seconds` pada `anchor` (dan `overlay` bila ada) agar timestamp akurat dan sinkron 1:1 dengan `vo_text`.
  - **Pemilihan Pola Layout 4-Layer (`pattern`):**
      - `pip_card`: Pilihan utama saat hook menyoroti komponen teknis/proses detail; V2 di tengah (`scale: 0.9`) dan V3 memunculkan kartu B-roll *close-up* atau sudut lebar bengkel di sepertiga atas layar.
      - `split_screen`: Pilihan utama saat hook menampilkan dua momen kontras sekaligus (misalnya kondisi rusak/standar di atas vs aksi ekstrem/hasil akhir di bawah).
      - `center_hero`: Gunakan hanya jika satu sudut kamera penuh sudah sangat dramatis dan bergerak cepat (V1 latar blur 9:16 + V2 klip utama 4:3 di tengah, `scale: 1.0` atau `1.12`).
  - **Konsistensi Transisi & SFX (`transition_in` & `sfx`):**
      - Gunakan `"transition_in": "hard_cut"` secara konsisten agar visual langsung masuk tanpa jeda.
      - Kunci `"sfx": "bass_drop"` untuk momen klimaks/dyno/duel (**Slot 2**) dan `"sfx": "whoosh"` untuk transisi cepat/hook awal/proses (**Slot 1 & Slot 3**).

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
    "target_market": "US",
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
            "voice_id": "en-US-GuyNeural",
            "rate": "+10%"
        }
    },
    "sources": [
        {
            "source_id": "source_01",
            "platform": "youtube",
            "url": "https://www.youtube.com/watch?v=VIDEO_ID_01",
            "video_id": "VIDEO_ID_01",
            "title": "Original English Video Title",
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
        "max_duration_seconds": 100,
        "max_height": 1080
    },
    "clips_data": [
        {
            "id": "clip_01",
            "source_id": "source_01",
            "start_seconds": 580,
            "end_seconds": 612,
            "selected": true,
            "hook": "",
            "reason": "Starts immediately on full-throttle dyno spool with exhaust flames in a tight 32-second loop with zero talking-head interruption.",
            "caption": "1000HP twin-turbo swap first full dyno pull",
            "hashtags": ["#shorts", "#cars", "#engineswap", "#turbo", "#dyno"],
            "youtube_title": "Jimmy Oakes' Twin-Turbo V8 Spits Flames at Full Boost on the Dyno!",
            "youtube_description": "Jimmy Oakes runs the first full-boost dyno pull after finishing a custom twin-turbo V8 swap in the shop. Credit: @JimmyOakes\n\n#shorts #cars #engineswap #turbo #dyno",
            "day": "Senin",
            "slot": 2,
            "composite": {
                "segments": [
                    {
                        "seg_id": 1,
                        "role": "cold_opening",
                        "vo_text": "Watch this twin-turbo V8 spit flames on dyno!",
                        "pattern": "pip_card",
                        "visual_cue": "Center frame shows the car shooting exhaust flames on the dyno at full throttle while the top PiP card shows the glowing turbo manifold.",
                        "anchor": {
                            "source_id": "source_01",
                            "start_seconds": 607,
                            "end_seconds": 610,
                            "scale": 0.9
                        },
                        "overlay": {
                            "source_id": "source_01",
                            "start_seconds": 595,
                            "end_seconds": 598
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
