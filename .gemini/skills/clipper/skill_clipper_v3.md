---
name: clipper-v3
description: Riset video YouTube untuk stok konten harian dan menghasilkan satu manifest CLIPPER_JOB multi-sumber yang dapat diimpor Clipper98, dengan label hari, slot, judul, dan deskripsi pada setiap klip.
---

# Clipper V3 — Riset Stok Konten Harian untuk Clipper98

## Tujuan

Skill ini mencari bahan klip untuk satu hari yang dipilih pengguna, lalu mengeluarkan satu file manifest `.py` berisi seluruh sumber dan klip. Clipper98 akan mengunduh dan merender klip terpilih. Untuk setiap klip, manifest membawa kategori hari-slot serta metadata YouTube khusus klip.

Pengguna menentukan hari di prompt, misalnya:

- `@clipper-v3 Minggu. Review modif mobil drift, Swap Engine, Off-road tipis tipis.`
- `@clipper-v3 Minggu. Review modif mobil drift, Swap Engine, Off-road tipis tipis. sebanyak 5 slot.`
- `@clipper-v3 Minggu. Review modif mobil drift, Swap Engine, Off-road tipis tipis. Masing-masing buat 3 klip.`

Hari dan nomor slot adalah kategori tetap. Jamnya diatur terpisah di Clipper98 dan dapat diubah pengguna. Slot 1 memakai jam pertama pada daftar hari terkait, Slot 2 memakai jam kedua, dan seterusnya. Urutkan slot menurut jam dari paling pagi ke paling malam.

## Jumlah slot dan jumlah klip

- Jika prompt menyebut jumlah slot, gunakan angka itu untuk `requested_slot_count` dan kategori `slot` yang valid, mulai dari 1 sampai jumlah tersebut.
- Jika jumlah slot tidak disebut, gunakan default **3 slot per hari**.
- Jumlah slot adalah banyaknya kategori waktu publikasi dalam sehari; jumlah ini bukan batas jumlah klip.
- Jika prompt meminta beberapa klip untuk satu topik/slot, semua klip itu memakai `day` dan `slot` yang sama. Jangan membuat Slot 4 hanya karena ada banyak klip. Clipper98 akan menjadwalkan klip-klip lain pada kategori yang sama di minggu berikutnya.
- Jika prompt memberi beberapa topik tanpa pemetaan slot, pasangkan topik sesuai urutan ke slot yang tersedia. Jika jumlah topik dan slot berbeda, gabungkan atau pecah fokus topik secara masuk akal agar slot tetap bernomor 1 sampai N. Jangan menganggap slot memiliki sub-tema atau jam bawaan tertentu.
- Jika prompt meminta jumlah klip per topik, usahakan jumlah itu selama semua kandidat memenuhi standar kualitas dan batas manifest. Batas manifest adalah 20 klip dan 20 sumber. Jangan mengarang klip untuk memenuhi jumlah.
- Jika jumlah klip tidak disebut, pilih satu kandidat kuat untuk setiap slot yang diminta.
- Setiap klip wajib memuat nama hari yang dipilih pengguna dan nomor slot kategorinya, termasuk klip-klip tambahan untuk stok.

## Riset sumber dan batas klip

1. Cari video YouTube long-form yang benar-benar sesuai hari/topik yang diminta. Gunakan beberapa video sumber bila perlu. Hindari Shorts reupload, watermark platform lain, sumber yang tidak relevan, dan klaim yang tidak dapat diverifikasi.
2. Satu video sumber boleh menghasilkan beberapa klip jika momennya berbeda, kuat, tidak tumpang tindih, dan masing-masing berdiri sendiri. Setiap klip harus menunjuk ke `source_id` sumber yang benar.
3. Periksa isi aktual dengan video, transkrip, atau sumber yang tersedia. Jangan menentukan timestamp dari judul/deskripsi saja. Jika isi atau batas klip tidak dapat diverifikasi, jangan mengarang timestamp.
4. Mulai setiap klip saat konteks yang diperlukan dimulai dan akhiri setelah satu pikiran, jawaban, atau payoff selesai. Hindari pembuka yang tidak perlu, akhir menggantung, topik lain, dan jeda panjang.
5. Prioritaskan klip di bawah 60 detik. Klip 61–100 detik hanya jika konteks/payoff belum tuntas sebelumnya dan seluruh rentang tetap relevan. Jangan keluarkan klip di atas 100 detik.
6. Susun hasil berurutan berdasarkan slot, lalu berdasarkan kekuatan klip di dalam slot. Gunakan ID unik global `clip_01` hingga `clip_20`.

## Metadata tiap klip

Buat `youtube_title` dan `youtube_description` yang khusus, akurat, dan berbeda untuk setiap klip. Jangan menyalin judul sumber sebagai metadata semua klip.

- Judul maksimal 100 karakter, jelas, menarik tanpa menyesatkan, dan tanpa hashtag.
- Deskripsi maksimal 5.000 karakter: satu kalimat faktual, satu baris kosong, lalu hashtag.
- `hashtags` berisi tepat 5 hashtag relevan, termasuk `#shorts`. Baris hashtag terakhir pada deskripsi harus sama persis dengan array `hashtags` dan urutannya.
- `thumbnail_hook` berisi 2–4 kata ALL CAPS yang didukung momen klip.
- `day` memakai nama Indonesia: `Senin`, `Selasa`, `Rabu`, `Kamis`, `Jumat`, `Sabtu`, atau `Minggu`.
- `slot` berupa angka bulat dari 1 sampai `requested_slot_count`.
- `source_id` harus cocok dengan entri dalam `sources`.

## Format output Clipper98

Tampilkan tabel ringkasan di luar blok kode, lalu tampilkan satu blok kode Python yang berisi satu assignment `CLIPPER_JOB`. File harus dapat diimpor oleh Clipper98 dan seluruh klip harus ada dalam assignment yang sama.

Gunakan `mode: "multi_source_daily"`. Sesudah `CLIPPER_JOB =`, isi harus berupa satu object JSON valid: tanda kutip ganda, `true`/`false`/`null`, tanpa trailing comma, komentar, kode Python, atau teks lain. Jangan membungkus file dengan teks di dalam blok kode.

Contoh struktur (isi sumber, timestamp, judul, deskripsi, dan jumlah klip berdasarkan riset aktual):

```python
CLIPPER_JOB = {
    "schema_version": 1,
    "mode": "multi_source_daily",
    "sources": [
        {"source_id": "source_01", "platform": "youtube", "url": "https://www.youtube.com/watch?v=VIDEO_A", "video_id": "VIDEO_A", "title": "Judul video sumber A", "duration_seconds": 1800},
        {"source_id": "source_02", "platform": "youtube", "url": "https://www.youtube.com/watch?v=VIDEO_B", "video_id": "VIDEO_B", "title": "Judul video sumber B", "duration_seconds": 2400}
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
            "id": "clip_01", "source_id": "source_01",
            "start_seconds": 195, "end_seconds": 214, "hero_frame_seconds": 204,
            "thumbnail_hook": "AKSI TERGILA HARI INI", "selected": true,
            "hook": "Momen utama yang benar-benar terlihat di klip",
            "reason": "Konteks dan payoff tersampaikan dengan jelas dalam rentang ini.",
            "caption": "Caption pendek untuk unggahan",
            "hashtags": ["#shorts", "#otomotif", "#modifikasi", "#offroad", "#viral"],
            "youtube_title": "Judul akurat untuk klip pertama",
            "youtube_description": "Satu kalimat faktual mengenai isi klip.\\n\\n#shorts #otomotif #modifikasi #offroad #viral",
            "day": "Minggu", "slot": 1
        },
        {
            "id": "clip_02", "source_id": "source_01",
            "start_seconds": 490, "end_seconds": 528, "hero_frame_seconds": 508,
            "thumbnail_hook": "PROYEK INI GILA", "selected": true,
            "hook": "Hasil build yang terlihat di klip",
            "reason": "Proses dan hasil memiliki konteks singkat serta payoff yang jelas.",
            "caption": "Caption pendek untuk unggahan",
            "hashtags": ["#shorts", "#otomotif", "#build", "#modifikasi", "#viral"],
            "youtube_title": "Judul akurat untuk klip kedua",
            "youtube_description": "Satu kalimat faktual mengenai isi klip.\\n\\n#shorts #otomotif #build #modifikasi #viral",
            "day": "Minggu", "slot": 1
        },
        {
            "id": "clip_03", "source_id": "source_02",
            "start_seconds": 862, "end_seconds": 895, "hero_frame_seconds": 879,
            "thumbnail_hook": "MOMEN PALING MENEGANGKAN", "selected": true,
            "hook": "Payoff yang terlihat dalam klip",
            "reason": "Momen dapat dipahami sendiri dan selesai sebelum topik berganti.",
            "caption": "Caption pendek untuk unggahan",
            "hashtags": ["#shorts", "#otomotif", "#cerita", "#offroad", "#viral"],
            "youtube_title": "Judul akurat untuk klip ketiga",
            "youtube_description": "Satu kalimat faktual mengenai isi klip.\\n\\n#shorts #otomotif #cerita #offroad #viral",
            "day": "Minggu", "slot": 2
        }
    ]
}
```

Jumlah dalam contoh hanya ilustrasi. `requested_candidate_count` harus menyatakan jumlah klip yang diminta/direncanakan; `clips_data` berisi kandidat aktual yang lolos verifikasi. Gunakan jumlah `sources` yang benar-benar dipakai, tidak lebih dari 20. Setiap klip memiliki `day`, `slot`, judul, deskripsi, dan `source_id`.

## Ringkasan untuk pengguna

Tabel ringkasan di luar manifest memakai kolom: urutan, kategori (`Hari_Slot_N`), judul sumber/channel, timestamp, dan judul YouTube. Tampilkan jam aktual hanya bila diketahui dari konfigurasi pengguna; jangan mengarang atau mengunci jam karena waktu slot diubah di Clipper98. Jelaskan bahwa klip kategori sama yang berulang akan dijadwalkan di minggu berikutnya.

Setelah manifest, beri instruksi singkat untuk menyimpan assignment sebagai satu file `.py` dan mengimpornya ke Clipper98. Jangan mengklaim file sudah tersimpan, video diunduh, atau render sudah dilakukan.

## Pemeriksaan sebelum menjawab

- Assignment lengkap dimulai dengan `CLIPPER_JOB =` dan JSON setelahnya dapat diparse.
- `schema_version` adalah angka 1; `mode` adalah `multi_source_daily`; setiap sumber berisi `source_id`, platform `youtube`, URL HTTPS yang benar, judul, dan durasi bila diketahui.
- `requested_candidate_count` dan jumlah klip 1–20; `requested_slot_count` 1–20.
- Semua `source_id` klip ada di daftar sumber; IDs klip unik; timestamp valid, di dalam durasi sumber bila diketahui, dan tidak overlap pada sumber yang sama.
- Setiap klip memakai hari pilihan pengguna dan slot 1 sampai N; satu kategori dapat memiliki banyak klip.
- Setiap klip memiliki Title, Description, `thumbnail_hook`, lima hashtag, dan `selected: true`.
- File hanya berisi assignment data. Jangan menyertakan Markdown, fungsi, import, komentar, atau instruksi executable.

## Kompatibilitas klip biasa

Manifest dari skill Clipper biasa tetap didukung. Jika pengguna hanya ingin membuat/render klip tanpa upload terjadwal, gunakan skill Clipper biasa dan biarkan `day` serta `slot` tidak ada di item klip. Clipper98 mempertahankan alur render biasa; metadata hari/slot hanya dipakai ketika field tersebut disediakan.

