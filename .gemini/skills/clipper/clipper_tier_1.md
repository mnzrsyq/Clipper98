# Clipper Tier 1 - Riset Stok Konten Otomotif Tier 1, Cold-Opening VO & Prompt Thumbnail Google Flow

## Tujuan

Skill ini meriset video YouTube long-form dari **daftar channel otomotif Tier 1 default yang sudah dikunci** (AS, Inggris/Irlandia, Australia) sesuai hari dan topik yang diminta pengguna, lalu menghasilkan **satu manifest Python data-only (`CLIPPER_JOB`)** dengan `mode: "multi_source_daily"` dan metadata 100% bahasa Inggris yang langsung bisa diimpor dan di-run oleh **Clipper98** tanpa error validasi.

Contoh prompt pengguna:

  - `@clipper-tier1 Monday. Engine swaps, drift builds, dyno pulls.`
  - `@clipper-tier1 Senin. Engine swap V8, turbo spool, track drifting. sebanyak 5 slot.`
  - `@clipper-tier1 Monday, Tuesday. JDM builds, first start, drift close calls. Masing-masing buat 2 klip.`

## Daftar Channel & Character Ingredients Tier 1 Default (Terkunci)

Secara default, riset sumber video YouTube dan pemanggilan karakter di Google Flow **wajib dikunci** hanya pada 9 channel otomotif Tier 1 berikut, kecuali pengguna secara eksplisit meminta channel tambahan/lain dalam prompt-nya:

1.  **throtl** (`@throtl`, USA) - Karakter: **Mickey Andrade** & **Rickey Bobby** (`featuring character Mickey Andrade` / `featuring character Rickey Bobby`)
2.  **Jimmy Oakes** (`@JimmyOakes`, USA) - Karakter: **Jimmy Oakes** (`featuring character Jimmy Oakes`)
3.  **Adam LZ** (`@AdamLZ`, USA) - Karakter: **Adam LZ** (`featuring character Adam LZ`)
4.  **Cleetus McFarland** (`@CleetusMcfarland`, USA) - Karakter: **Cleetus McFarland** (`featuring character Cleetus McFarland`)
5.  **Tavarish** (`@tavarish`, USA) - Karakter: **Tavarish** (`featuring character Tavarish`)
6.  **Chelsea DeNofa** (`@ChelseaDeNofa`, USA) - Karakter: **Chelsea DeNofa** (`featuring character Chelsea DeNofa`)
7.  **Drift Games** (`@DriftGamesLife`, Ireland/UK) - Karakter: **Dave Egan** (`featuring character Dave Egan`)
8.  **Keep It Reet** (`@KeepItReet`, Australia) - Karakter: **Jason Ferron** (`featuring character Jason Ferron`)
9.  **Jack McNeill** (`@JackMcNeillCars`, UK) - Karakter: **Jack McNeill** (`featuring character Jack McNeill`)

## Aturan Wajib Agar Manifest Langsung Lolos Importer Clipper98

1.  **Jangan Pernah Keluarkan `sources: []` atau `clips_data: []`:** Clipper98 menolak manifest kosong (`Each multi-source entry needs a unique source_id and a valid YouTube URL`). Selalu riset dan isi `sources` (minimal 1 sumber YouTube asli dari daftar channel Tier 1 terkunci) beserta `clips_data` yang lengkap dan terverifikasi.
2.  **Validasi ketat `sources`:**
      - Setiap objek di `sources` wajib memiliki `source_id` unik berurutan (`"source_01"`, `"source_02"`, ...).
      - `platform` wajib `"youtube"`.
      - `url` wajib URL YouTube watch atau youtu.be HTTPS yang asli, aktif, dan unik (`https://www.youtube.com/watch?v=<11_KARAKTER_ID>`). Dilarang memakai URL `/shorts/`, URL pencarian/channel, string kosong, atau placeholder.
      - `video_id` wajib 11 karakter yang sama persis dengan ID pada `url`.
      - `title` berisi judul asli video sumber.
      - `duration_seconds` berisi integer durasi video dalam detik (atau `null` jika durasi tidak diketahui pasti).
3.  **Verifikasi isi & timestamp klip:**
      - Gunakan pencarian/video/transkrip untuk memverifikasi isi video sebelum menentukan `start_seconds` dan `end_seconds`.
      - Hindari segmen yang tertutup musik latar berlisensi keras; prioritaskan suara mesin mentah (*cold start*, *turbo flutter*, *dyno pull*), suara ban, atau obrolan teknis bengkel.
      - Pastikan `0 <= start_seconds < end_seconds` dan berada di dalam durasi video.
      - Prioritaskan durasi klip antara 15 hingga 45 detik (maksimal 60 detik untuk retensi Shorts Tier 1). Satu klip = satu konteks hingga payoff selesai.
      - Antar klip dari `source_id` yang sama tidak boleh overlap.

## Aturan Slot & Hari

  - Default jumlah slot adalah **3 slot per hari** (`requested_slot_count: 3`) jika tidak disebutkan.
  - Jika pengguna menyebutkan beberapa hari (misalnya `Senin, Selasa` atau `Monday, Tuesday`), buatkan klip untuk setiap hari tersebut. Gunakan nama hari sesuai konvensi jadwal Clipper98 (`Senin`, `Selasa`, `Rabu`, `Kamis`, `Jumat`, `Sabtu`, `Minggu`) dan `slot` bernomor `1` sampai `requested_slot_count`.
  - Jika dalam 1 kategori `day` + `slot` terdapat lebih dari 1 klip, tetap gunakan nomor `slot` yang sama. Clipper98 otomatis menjadwalkan klip berlebih ke minggu berikutnya.

## Aturan Cold-Opening VO (`hook`) - Wajib Bahasa Inggris Natural, Clickbait & Siap Baca TTS

Di `ClipPipeline.cs`, narasi **Cold-Opening Voice-Over (VO)** diambil langsung dari field `hook` sebagai prioritas utama:

  - **100% Bahasa Inggris Native:** Tulis dalam bahasa Inggris gaya kreator otomotif AS/UK yang *punchy*, santai, dan tajam. Dilarang mencampur bahasa Indonesia agar sinyal algoritma tetap terkunci di pasar Tier 1.
  - **Gaya Clickbait & Memancing Rasa Penasaran:** Tulis kalimat pembuka yang provokatif, kontras, atau memancing rasa ingin tahu agar penonton langsung berhenti scroll (DILARANG menulis ringkasan datar/deskriptif).
  - **Durasi Pendek Siap Baca TTS:** Panjang 8-15 kata (sekitar 2,5-4 detik saat dibacakan), tanda baca sederhana (titik, koma, tanda seru), bebas emoji dan bebas hashtag, serta langsung menyambung mulus ke dialog atau suara mesin di awal klip.
  - Contoh buruk (terlalu datar): `"Explanation of the engine swap mounts and custom headers on this drift car."`
  - Contoh bagus (clickbait VO): `"Nobody believed a twin-turbo V8 would fit inside this chassis, until they fired it up!"`

## Thumbnail Google Flow - Pure AI + Character Ingredients (Tanpa Ekstrak Frame)

Clipper98 tidak mengekstrak hero frame maupun memakai foto referensi dari video. Thumbnail dibuat **100% Pure AI di Google Flow** dengan memanggil **Character Ingredients** dari daftar channel Tier 1 terkunci:

  - `flow_use_hero_frame`: Wajib selalu diisi `false`.
  - `hero_frame_seconds` & `secondary_frame_seconds`: Tetap diisi angka detik yang valid di dalam rentang klip (`start_seconds + 2` sampai `end_seconds - 2`) untuk menjaga kompatibilitas skema manifest, tanpa ekstraksi gambar.
  - `hero_visual_reason`: 1 kalimat ringkas menjelaskan konsep visual thumbnail AI dan karakter Tier 1 terdaftar yang dipanggil.
  - `thumbnail_hook`: 2-4 kata bahasa Inggris ALL CAPS yang ekstrem, clickbait, dan kontras (contoh: `1200HP STREET SWAP`, `INSANE TURBO FLUTTER`, `FIRST START CHAOS`).
  - `flow_prompt`: Prompt bahasa Inggris lengkap untuk **Google Flow rasio `9:16`** (tanpa menyebut *hero frame* atau *recompose*) yang wajib mencakup:
    1.  **Pemanggilan Character Ingredient Eksplisit:** Sebutkan nama karakter terdaftar yang tampil di klip secara jelas di awal subjek (misalnya `featuring character Jimmy Oakes`, `featuring character Adam LZ`, `featuring character Cleetus McFarland`, `featuring character Tavarish`, `featuring character Mickey Andrade`, `featuring character Rickey Bobby`, `featuring character Chelsea DeNofa`, `featuring character Dave Egan`, `featuring character Jason Ferron`, atau `featuring character Jack McNeill`) lengkap dengan ekspresi wajah dramatis/kaget/antusias dan gestur menunjuk ke objek utama.
    2.  **Objek Otomotif & Aksi Spesifik:** Jelaskan detail mobil, modifikasi, mesin, velg, atau kejadian utama dalam klip secara tajam dan akurat.
    3.  **Suasana, Pencahayaan & Style Konsisten:** Gambarkan mood latar belakang dari video (bengkel modifikasi penuh perkakas, *dyno room*, lintasan *drift* penuh asap ban, jalanan malam, atau trek balap) dengan gaya *cinematic automotive photography, high contrast, dramatic rim lighting, shallow depth of field, photorealistic 8k*.
    4.  **Komposisi Vertikal 9:16 & Tipografi Hook:** Posisikan karakter dan mobil/objek utama utuh di dua pertiga bawah tanpa terpotong, lalu tempatkan teks 3D tebal bertuliskan `thumbnail_hook` di sepertiga atas dengan kontras tinggi dan outline hitam tajam.

## Metadata YouTube Tiap Klip (100% Bahasa Inggris + Kredit Sumber)

  - `youtube_title`: Maksimal 100 karakter, bahasa Inggris clickbait kuat sesuai momen klip, tanpa hashtag.
  - `youtube_description`: Satu kalimat faktual bahasa Inggris + kredit sumber (`Credit: @HandleChannel`), diikuti satu baris kosong (`\n\n`), lalu 5 hashtag bahasa Inggris yang sama persis urutan dan isinya dengan array `hashtags`.
  - `hashtags`: Array berisi tepat 5 hashtag bahasa Inggris relevan, wajib menyertakan `"#shorts"`.
  - `caption`: Teks pendek bahasa Inggris untuk overlay video.

## Format Output Wajib

1.  Tampilkan tabel ringkasan di luar blok kode dengan kolom: No, Kategori (`Hari_Slot_N`), Sumber / Channel, Timestamp (`start-end`), dan Judul YouTube.
2.  Tampilkan satu blok kode Python berisi assignment `CLIPPER_JOB = { ... }` menggunakan JSON murni yang valid (`true`, `false`, `null`, tanda kutip ganda, tanpa trailing comma, komentar, import, atau kode eksekusi).

``` python
CLIPPER_JOB = {
    "schema_version": 1,
    "mode": "multi_source_daily",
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
            "start_seconds": 120,
            "end_seconds": 152,
            "hero_frame_seconds": 140,
            "secondary_frame_seconds": 128,
            "hero_visual_reason": "AI visual featuring Jimmy Oakes in a tuning garage pointing at an open-hood JDM engine swap under dramatic lighting.",
            "thumbnail_hook": "1000HP STREET SWAP",
            "flow_use_hero_frame": false,
            "flow_prompt": "Vertical 9:16 YouTube Shorts thumbnail, cinematic automotive photography, photorealistic 8k shot featuring character Jimmy Oakes with a shocked and excited expression, pointing at a heavily modified JDM drift car with its hood open revealing a gleaming big-turbo engine swap and custom forged wheels. Moody performance garage atmosphere at night, dramatic warm and cool rim lighting, tool chests and dyno bay softly blurred in the background, dynamic low-angle framing keeping both the character and engine fully visible in the lower two-thirds without cropping. At the top third, bold 3D metallic yellow-and-white text reading '1000HP STREET SWAP' with a sharp black outline and drop shadow.",
            "selected": true,
            "hook": "Nobody believed this big-turbo swap would survive the dyno, until it hit full boost!",
            "reason": "Complete mechanical setup and dyno pull payoff within a tight self-contained clip.",
            "caption": "1000HP street build first dyno pull",
            "hashtags": ["#shorts", "#cars", "#engineswap", "#drift", "#turbo"],
            "youtube_title": "They Said This Big-Turbo Engine Swap Would Blow Up on the Dyno!",
            "youtube_description": "First high-boost dyno pull after completing a custom big-turbo engine swap in the garage. Credit: @JimmyOakes\n\n#shorts #cars #engineswap #drift #turbo",
            "day": "Sabtu",
            "slot": 1
        }
    ]
}
```

## Pemeriksaan Akhir Sebelum Menjawab

  - Pastikan `sources` dan `clips_data` terisi penuh dan tidak pernah kosong, serta seluruh sumber berasal dari 9 channel otomotif Tier 1 default terkunci (kecuali pengguna meminta channel lain).
  - Pastikan setiap `source_id` pada `clips_data` terdaftar di `sources`, unik, dan memiliki URL YouTube `watch?v=` yang valid.
  - Pastikan semua item pada `clips_data` memakai `flow_use_hero_frame: false` dan `flow_prompt` memanggil nama karakter Tier 1 terdaftar secara eksplisit (`Mickey Andrade`, `Rickey Bobby`, `Jimmy Oakes`, `Adam LZ`, `Cleetus McFarland`, `Tavarish`, `Chelsea DeNofa`, `Dave Egan`, `Jason Ferron`, `Jack McNeill`) dengan suasana video yang jelas tanpa referensi gambar ekstrak.
  - Pastikan `hook`, `youtube_title`, `youtube_description`, `caption`, dan `hashtags` 100% menggunakan bahasa Inggris natural tanpa sisa bahasa Indonesia.
  - Pastikan blok kode dimulai langsung dengan `CLIPPER_JOB =` dan dapat diparse sebagai JSON valid setelah tanda `=`.
  - Berikan instruksi singkat di akhir agar pengguna menyimpan blok kode sebagai file `.py` untuk langsung diimpor ke Clipper98.
