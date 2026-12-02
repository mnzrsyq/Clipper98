# Clipper Tier 3 - Riset Stok Konten Harian, Cold-Opening VO Clickbait & Prompt Thumbnail Google Flow (Character Ingredients)

## Tujuan

Skill ini meriset video YouTube long-form dari **daftar channel otomotif default yang sudah dikunci** sesuai hari dan topik yang diminta pengguna, lalu menghasilkan **satu manifest Python data-only (`CLIPPER_JOB`)** dengan `mode: "multi_source_daily"` yang langsung bisa diimpor dan di-run oleh **Clipper98** tanpa error validasi.

Contoh prompt pengguna:

  - `@clipper-tier3 Senin. Review modif mobil drift, Swap Engine, Off-road tipis tipis.`
  - `@clipper-tier3 Senin. Review modif mobil drift, Swap Engine, Off-road tipis tipis. sebanyak 5 slot.`
  - `@clipper-tier3 Senin, Selasa. Review modif mobil drift, Swap Engine. Masing-masing buat 2 klip.`

## Daftar Channel & Character Ingredients Default (Terkunci)

Secara default, riset sumber video YouTube dan pemanggilan karakter di Google Flow **wajib dikunci** hanya pada 7 channel (8 karakter) berikut, kecuali pengguna secara eksplisit meminta channel tambahan/lain dalam prompt-nya:

1.  **Garasi Drift** — Karakter: **Ziko Harnadi** & **Dipo Dwiki** (`featuring character Ziko Harnadi` / `featuring character Dipo Dwiki`)
2.  **Motomobi** — Karakter: **Om Mobi** (`featuring character Om Mobi`)
3.  **Fitra Eri** — Karakter: **Fitra Eri** (`featuring character Fitra Eri`)
4.  **Ridwan Hanif** — Karakter: **Ridwan Hanif** (`featuring character Ridwan Hanif`)
5.  **Gofar Hilman (Sekut Otomotif)** — Karakter: **Gofar Hilman** (`featuring character Gofar Hilman`)
6.  **Jejelogy** — Karakter: **Julian Johan (Jeje)** (`featuring character Julian Johan` / `Jeje`)
7.  **Pengepul Mobil** — Karakter: **Jacki Suwandi (Jack)** (`featuring character Jacki Suwandi` / `Jack`)

## Aturan Wajib Agar Manifest Langsung Lolos Importer Clipper98

1.  **Jangan Pernah Keluarkan `sources: []` atau `clips_data: []`:** Clipper98 menolak manifest kosong (`Each multi-source entry needs a unique source_id and a valid YouTube URL`). Selalu riset dan isi `sources` (minimal 1 sumber YouTube asli dari daftar channel terkunci) beserta `clips_data` yang lengkap dan terverifikasi.
2.  **Validasi ketat `sources`:**
      - Setiap objek di `sources` wajib memiliki `source_id` unik berurutan (`"source_01"`, `"source_02"`, ...).
      - `platform` wajib `"youtube"`.
      - `url` wajib URL YouTube watch atau youtu.be HTTPS yang asli, aktif, dan unik (`https://www.youtube.com/watch?v=<11_KARAKTER_ID>`). Dilarang memakai URL `/shorts/`, URL pencarian/channel, string kosong, atau placeholder.
      - `video_id` wajib 11 karakter yang sama persis dengan ID pada `url`.
      - `title` berisi judul asli video sumber.
      - `duration_seconds` berisi integer durasi video dalam detik (atau `null` jika durasi tidak diketahui pasti).
3.  **Verifikasi isi & timestamp klip:**
      - Gunakan pencarian/video/transkrip untuk memverifikasi isi video sebelum menentukan `start_seconds` dan `end_seconds`.
      - Pastikan `0 <= start_seconds < end_seconds` dan berada di dalam durasi video.
      - Prioritaskan durasi klip di bawah 60 detik (maksimal 100 detik). Satu klip = satu konteks hingga payoff selesai.
      - Antar klip dari `source_id` yang sama tidak boleh overlap.

## Aturan Slot & Hari

  - Default jumlah slot adalah **3 slot per hari** (`requested_slot_count: 3`) jika tidak disebutkan.
  - Jika pengguna menyebutkan beberapa hari (misalnya `Senin, Selasa`), buatkan klip untuk setiap hari tersebut dengan `day` memakai nama hari Indonesia (`Senin`, `Selasa`, `Rabu`, `Kamis`, `Jumat`, `Sabtu`, `Minggu`) dan `slot` bernomor `1` sampai `requested_slot_count`.
  - Jika dalam 1 kategori `day` + `slot` terdapat lebih dari 1 klip, tetap gunakan nomor `slot` yang sama. Clipper98 otomatis menjadwalkan klip berlebih ke minggu berikutnya.

## Aturan Cold-Opening VO (`hook`) — Wajib Clickbait & Siap Baca TTS

Di `ClipPipeline.cs`, narasi **Cold-Opening Voice-Over (VO)** diambil langsung dari field `hook` sebagai prioritas utama:

  - **Gaya Clickbait & Memancing Rasa Penasaran:** Tulis kalimat pembuka yang provokatif, mengejutkan, kontras, atau memancing pertanyaan besar agar penonton langsung berhenti scroll (DILARANG menulis ringkasan datar/deskriptif).
  - **Durasi Pendek Siap Baca TTS:** Panjang 8–15 kata (sekitar 2,5–4 detik saat dibacakan), kalimat lisan tegas dan natural diucapkan, tanda baca sederhana (titik/koma/tanda seru), bebas emoji dan bebas hashtag, serta langsung menyambung mulus ke dialog atau suara mesin di awal klip.
  - **Bahasa:** Ikuti bahasa target/video (Indonesia gaul otomotif yang hidup, atau Inggris *punchy* bila konten internasional).
  - Contoh buruk (terlalu datar): `"Penjelasan konsep swap mesin dan ubahan dudukan utama pada mobil."`
  - Contoh bagus (clickbait VO): `"Gila! Mesin bekas balap ini dipaksa masuk ke bodi harian, hasilnya bikin bengkel geleng-geleng!"`

## Thumbnail Google Flow — Pure AI + Character Ingredients (Tanpa Ekstrak Frame)

Clipper98 tidak mengekstrak hero frame maupun memakai foto referensi dari video. Thumbnail dibuat **100% Pure AI di Google Flow** dengan memanggil **Character Ingredients** dari daftar channel terkunci:

  - `flow_use_hero_frame`: Wajib selalu diisi `false`.
  - `hero_frame_seconds` & `secondary_frame_seconds`: Tetap diisi angka detik yang valid di dalam rentang klip (`start_seconds + 2` sampai `end_seconds - 2`) untuk menjaga kompatibilitas skema manifest, tanpa ekstraksi gambar.
  - `hero_visual_reason`: 1 kalimat ringkas menjelaskan konsep visual thumbnail AI dan karakter terdaftar yang dipanggil.
  - `thumbnail_hook`: 2–4 kata ALL CAPS yang ekstrem, clickbait, dan kontras.
  - `flow_prompt`: Prompt bahasa Inggris lengkap untuk **Google Flow rasio `9:16`** (tanpa menyebut *hero frame* atau *recompose*) yang wajib mencakup:
    1.  **Pemanggilan Character Ingredient Eksplisit:** Sebutkan nama karakter terdaftar yang tampil di klip secara jelas di awal subjek (misalnya `featuring character Ziko Harnadi`, `featuring character Dipo Dwiki`, `featuring character Om Mobi`, `featuring character Fitra Eri`, `featuring character Ridwan Hanif`, `featuring character Gofar Hilman`, `featuring character Julian Johan`, atau `featuring character Jacki Suwandi`) lengkap dengan ekspresi wajah dramatis/kaget/antusias dan gestur menunjuk ke objek utama.
    2.  **Objek Otomotif & Aksi Spesifik:** Jelaskan detail mobil, modifikasi, mesin, velg, atau kejadian utama dalam klip secara tajam dan akurat.
    3.  **Suasana, Pencahayaan & Style Konsisten:** Gambarkan mood latar belakang dari video (bengkel modifikasi penuh perkakas, *dyno room*, lintasan *drift* penuh asap ban, jalanan malam, atau trek lumpur) dengan gaya *cinematic automotive photography, high contrast, dramatic rim lighting, shallow depth of field, photorealistic 8k*.
    4.  **Komposisi Vertikal 9:16 & Tipografi Hook:** Posisikan karakter dan mobil/objek utama utuh di dua pertiga bawah tanpa terpotong, lalu tempatkan teks 3D tebal bertuliskan `thumbnail_hook` di sepertiga atas dengan kontras tinggi dan outline hitam tajam.

## Metadata YouTube Tiap Klip

  - `youtube_title`: Maksimal 100 karakter, clickbait kuat sesuai momen klip, tanpa hashtag.
  - `youtube_description`: Satu kalimat faktual, diikuti satu baris kosong (`\n\n`), lalu 5 hashtag yang sama persis urutan dan isinya dengan array `hashtags`.
  - `hashtags`: Array berisi tepat 5 hashtag relevan, wajib menyertakan `"#shorts"`.

## Format Output Wajib

1.  Tampilkan tabel ringkasan di luar blok kode dengan kolom: No, Kategori (`Hari_Slot_N`), Sumber / Channel, Timestamp (`start-end`), dan Judul YouTube.
2.  Tampilkan satu blok kode Python berisi assignment `CLIPPER_JOB = { ... }` menggunakan JSON murni yang valid (`true`, `false`, `null`, tanda kutip ganda, tanpa trailing comma, komentar, import, atau kode eksekusi).

<!-- end list -->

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
        "max_duration_seconds": 100,
        "max_height": 1080
    },
    "clips_data": [
        {
            "id": "clip_01",
            "source_id": "source_01",
            "start_seconds": 120,
            "end_seconds": 158,
            "hero_frame_seconds": 145,
            "secondary_frame_seconds": 131,
            "hero_visual_reason": "Visual AI menampilkan karakter Gofar Hilman di bengkel modifikasi menunjuk mesin swap V8 terbuka dengan pencahayaan dramatis.",
            "thumbnail_hook": "SWAP MESIN GILA",
            "flow_use_hero_frame": false,
            "flow_prompt": "Vertical 9:16 YouTube Shorts thumbnail, cinematic automotive photography, photorealistic 8k shot featuring character Gofar Hilman with a shocked and excited expression, pointing at a heavily modified widebody drift car with its hood open revealing a gleaming twin-turbo V8 engine swap and custom forged rims. Moody industrial garage atmosphere at night, dramatic warm and cool rim lighting, tool chests and hydraulic lift softly blurred in the background, dynamic low-angle framing keeping both the character and engine fully visible in the lower two-thirds without cropping. At the top third, bold 3D metallic yellow-and-white text reading 'SWAP MESIN GILA' with a sharp black outline and drop shadow.",
            "selected": true,
            "hook": "Gila! Mesin balap V8 ini dipaksa masuk ke mobil harian, suaranya langsung bikin seisi bengkel merinding!",
            "reason": "Konteks ubahan dan hasil akhir terlihat utuh dalam satu alur mandiri.",
            "caption": "Proses swap mesin yang bikin performa naik drastis",
            "hashtags": ["#shorts", "#otomotif", "#engineswap", "#modifikasi", "#mobil"],
            "youtube_title": "Nekat Masukin Mesin Balap V8 ke Mobil Harian, Hasilnya Bikin Merinding!",
            "youtube_description": "Proses pemasangan dan tes suara mesin V8 hasil swap pada mobil modifikasi di bengkel.\n\n#shorts #otomotif #engineswap #modifikasi #mobil",
            "day": "Senin",
            "slot": 1
        }
    ]
}
```

## Pemeriksaan Akhir Sebelum Menjawab

  - Pastikan `sources` dan `clips_data` terisi penuh dan tidak pernah kosong, serta seluruh sumber berasal dari 7 channel otomotif default terkunci (kecuali pengguna meminta channel lain).
  - Pastikan setiap `source_id` pada `clips_data` terdaftar di `sources`, unik, dan memiliki URL YouTube `watch?v=` yang valid.
  - Pastikan semua item pada `clips_data` memakai `flow_use_hero_frame: false` dan `flow_prompt` memanggil nama karakter terdaftar secara eksplisit (`Ziko Harnadi`, `Dipo Dwiki`, `Om Mobi`, `Fitra Eri`, `Ridwan Hanif`, `Gofar Hilman`, `Julian Johan`, `Jacki Suwandi`) dengan suasana video yang jelas tanpa referensi gambar ekstrak.
  - Pastikan `hook` ditulis bergaya cold-opening VO yang clickbait dan siap dibacakan TTS.
  - Pastikan blok kode dimulai langsung dengan `CLIPPER_JOB =` dan dapat diparse sebagai JSON valid setelah tanda `=`.
  - Berikan instruksi singkat di akhir agar pengguna menyimpan blok kode sebagai file `.py` untuk langsung diimpor ke Clipper98.
