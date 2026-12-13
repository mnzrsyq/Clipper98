<div align="center">

# Clipper98

### Studio video lokal untuk membuat, menyusun, dan menjadwalkan klip YouTube.

Mulai dari video sumber dan manifest Gemini. Lanjutkan dengan pemilihan klip, subtitle, framing, thumbnail, voice-over, render MP4, sampai publikasi terjadwal—semuanya dari satu aplikasi Windows.

<p>
  <a href="https://github.com/mnzrsyq/Clipper98/releases"><img src="https://img.shields.io/github/v/release/mnzrsyq/Clipper98?label=rilis&color=7c5cff" alt="Rilis terbaru"></a>
  <img src="https://img.shields.io/badge/platform-Windows%20x64-4285F4" alt="Windows x64">
  <img src="https://img.shields.io/badge/.NET-8-512BD4" alt=".NET 8">
  <a href="THIRD-PARTY-NOTICES.md"><img src="https://img.shields.io/badge/lisensi-komponen%20pihak%20ketiga-64748b" alt="Catatan lisensi"></a>
</p>

[Unduh untuk Windows](https://github.com/mnzrsyq/Clipper98/releases) · [Panduan penggunaan](HOW-TO-USE.md) · [Siapkan skill Gemini](docs/GEMINI-SKILLS.md) · [Laporkan masalah](https://github.com/mnzrsyq/Clipper98/issues)

</div>

<p align="center"><sub><a href="#fitur">Fitur</a> · <a href="#instalasi">Instalasi</a> · <a href="#mulai-membuat-video">Mulai membuat video</a> · <a href="#youtube-auto-scheduler">Auto-Scheduler</a> · <a href="#pengaturan-dan-penyimpanan-lokal">Data lokal</a> · <a href="#pemecahan-masalah">FAQ</a> · <a href="#build-dari-source">Build</a></sub></p>

---

## Ruang kerja

<p align="center">
  <a href="screenshots/editor-dark.png"><img src="screenshots/editor-dark.png" alt="Editor klip Clipper98 dalam Dark Mode dengan preview vertikal dan pengaturan subtitle" width="49%"></a>
  <a href="screenshots/youtube-publisher.png"><img src="screenshots/youtube-publisher.png" alt="YouTube Publisher dalam Dark Mode dengan antrean dan jadwal WIB" width="49%"></a>
</p>

<p align="center"><sub>Editor · Dark Mode &nbsp;·&nbsp; YouTube Publisher · Dark Mode</sub></p>

<p align="center">
  <a href="screenshots/thumbnail-composite.png"><img src="screenshots/thumbnail-composite.png" alt="Generator thumbnail, intro komposit, dan voice-over dalam Dark Mode" width="49%"></a>
  <a href="screenshots/editor-light.png"><img src="screenshots/editor-light.png" alt="Editor Clipper98 dalam Light Mode" width="49%"></a>
</p>

<p align="center"><sub>Thumbnail, intro, dan voice-over · Dark Mode &nbsp;·&nbsp; Editor · Light Mode</sub></p>

## Gambaran alur kerja

```mermaid
flowchart LR
    A[Video YouTube] --> B[Prompt Clipper98]
    B --> C[Gemini + skill]
    C --> D[Manifest CLIPPER_JOB]
    D --> E[Impor dan tinjau]
    E --> F[Render MP4 lokal]
    F --> G[Publication queue]
    G --> H[Start Date + market]
    H --> I[Preview jadwal WIB]
    I --> J[Upload terjadwal]
```

Gemini membantu memilih bagian video dan menyiapkan data manifest. Clipper98 mengunduh bagian sumber yang dipilih, merender video di PC, lalu menyediakan antrean publikasi. Aplikasi tidak memanggil Gemini secara langsung.

## Fitur

### Klip Pendek

Impor beberapa kandidat klip, periksa alasan dan timestamp, pilih klip yang akan dibuat, lalu render MP4 final. Manifest dapat membawa judul, deskripsi, caption, hook thumbnail, market, hari, slot, dan metadata lain per klip.

### Ringkas Video

Bangun satu video ringkas dari segmen-segmen yang dipertahankan. Clipper98 menjaga urutan waktu dan menolak segmen yang tumpang tindih atau di luar durasi sumber. Target durasi adalah panduan pemilihan; panjang hasil mengikuti jumlah durasi segmen yang benar-benar digunakan.

### Subtitle dan framing

- Atur bahasa transkripsi ke Indonesian, English, atau Automatic. Transkripsi yang dibuat aplikasi menggunakan Whisper lokal jika subtitle dinyalakan.
- Sesuaikan font, gaya, ukuran, kapitalisasi, warna, highlight kata, outline/glow, jumlah baris, jarak, dan posisi.
- Simpan serta gunakan kembali preset caption.
- **Canvas** menentukan output vertikal 9:16, horizontal 16:9, atau (khusus Ringkas Video) mengikuti rasio sumber.
- **Max crop** adalah batas crop paling ketat yang boleh dipakai Smart Crop: 9:16 (boleh 9:16, 4:5, atau full frame), 4:5 (4:5 atau full frame), atau 16:9 (selalu full frame).
- **Smart Crop** berpindah otomatis antara 9:16, 4:5, dan full frame berdasarkan wajah, orang, dan kendaraan yang terdeteksi. Wajah kecil, wajah yang terpisah jauh, atau kendaraan besar di frame membuat video tampil penuh dengan latar blur. Sensitivitasnya bisa diatur (Strict, Balanced, Aggressive). Pengaturan Canvas dan Max crop disimpan terpisah untuk Klip Pendek dan Ringkas Video.
- Tambahkan frame PNG transparan jika channel memakai overlay sendiri.

### Thumbnail, intro, dan narasi

Ruang kerja **Thumbnail** mengelola kandidat visual, hook, frame utama, dan prompt gambar. Untuk alur gambar Google Flow, **Auto-Catch** dapat mengambil gambar yang baru masuk ke folder Downloads dan mengaitkannya dengan klip yang aktif. Mode **Composite Generator** menyusun opening berlapis dari segmen pada manifest. Pengaturan voice-over mencakup engine Edge-TTS atau Fish Audio, pilihan suara, kecepatan, volume narasi, level audio sumber, dan pitch.

Edge-TTS dan Fish Audio membutuhkan internet. Fish Audio memerlukan API key; key yang dimasukkan melalui aplikasi dienkripsi untuk akun Windows yang sedang digunakan.

### YouTube Publisher

Hasil render baru otomatis masuk ke publication queue. MP4 lama dapat ditambahkan manual, lalu metadata judul/deskripsi dapat diisi kembali dari manifest yang cocok. Judul dan deskripsi antrean dapat diedit; batas YouTube yang diterapkan aplikasi adalah 100 karakter untuk judul dan 5.000 karakter untuk deskripsi. Jika ada file `.jpg` atau `.png` dengan basename yang sama, Clipper98 juga mencoba mengunggahnya sebagai thumbnail.

## Instalasi

1. Buka [GitHub Releases](https://github.com/mnzrsyq/Clipper98/releases).
2. Unduh `Clipper98-Setup-vX.Y.Z.exe`, lalu jalankan installer.
3. Buka Clipper98 dari Start Menu atau shortcut Desktop.
4. Saat komponen pertama kali diperlukan, buka **SETUP** dan pilih **UNDUH KOMPONEN KURANG**.

Installer tersedia untuk **Windows x64** dan sudah menyertakan runtime .NET yang diperlukan. Pengguna tidak perlu menginstal .NET Runtime sendiri.

### Komponen unduhan

Installer tidak menyertakan tool media atau model besar. Clipper98 mengunduh komponen yang dibutuhkan ke folder `tools` di samping aplikasi:

| Komponen | Digunakan untuk |
| --- | --- |
| **yt-dlp** | Mengambil informasi video, subtitle yang tersedia, dan bagian video sumber. |
| **FFmpeg** | Pemotongan, konversi, komposisi, audio, subtitle, dan penulisan metadata MP4. |
| **Whisper CLI + Large-v3-Turbo** | Transkripsi lokal ketika dibutuhkan. Model sekitar 1,5 GiB. |
| **Node.js** | Ketergantungan untuk alur YouTube tertentu. |
| **Model deteksi wajah (Haar + YuNet)** | Analisis framing Smart Crop. YuNet sangat kecil. |
| **Model deteksi objek (RF-DETR Large)** | Mendeteksi orang dan kendaraan untuk Smart Crop. Model ONNX sekitar 0,5 GiB (Apache 2.0), diunduh dari Setup dan tidak ikut installer. Berjalan di GPU lewat DirectML; tanpa GPU atau tanpa model, Smart Crop memakai wajah saja dengan aturan lebih hati-hati. |

Koneksi internet diperlukan untuk mengunduh komponen dan mengambil video sumber. Model Whisper hanya diunduh jika belum tersedia dan memang diperlukan.

### Memperbarui aplikasi

Unduh installer terbaru dari halaman Releases dan jalankan pada PC yang sama. Pengaturan, token, cache, tool, dan model yang sudah diunduh disimpan terpisah dari GitHub Release sehingga tidak disertakan sebagai data pribadi di paket installer.

## Mulai membuat video

### Siapkan Gemini satu kali

Clipper98 menggunakan manifest `CLIPPER_JOB` dari skill Gemini. Panduan [menyiapkan skill Gemini](docs/GEMINI-SKILLS.md) menjelaskan cara membuat skill **clipper** dan **clipper-ringkas**. Paket ZIP skill juga dikelompokkan di folder `.skill/`:

| Folder | Paket |
| --- | --- |
| `.skill/Short Clip/` | `clipper-id.zip` dan `clipper-us.zip` |
| `.skill/Condense Clip/` | `clipper-ringkas.zip` |

Panduan Gemini saat ini memakai **Create manually** dan berisi instruksi siap salin di folder `docs/gemini/`.

### Alur pembuatan

1. Tempel URL YouTube publik ke kolom **SOURCE URL**.
2. Pilih **Short Clips** untuk beberapa klip mandiri atau **Condense Video** untuk satu video dari segmen terpilih.
3. Klik **PROMPT GEMINI**. Clipper98 menyalin prompt ke clipboard.
4. Buka chat baru di Gemini, pilih skill yang sesuai, tempel prompt, dan kirim.
5. Simpan jawaban sebagai file `.py` yang berisi assignment `CLIPPER_JOB = {...}`. Salin hanya data manifest—tanpa pagar Markdown atau teks penjelasan.
6. Kembali ke Clipper98, klik **IMPORT .PY**, lalu pilih file manifest. Jika Gemini memotong jawaban, aplikasi dapat menawarkan pemulihan kandidat yang lengkap.
7. Periksa kandidat, timestamp, judul, subtitle, framing, dan narasi. Klik **RENDER** untuk membuat MP4 final.
8. Pantau **PROCESS LOG** dan buka folder output setelah render selesai. Hasil baru juga akan muncul di publication queue.

Contoh struktur manifest lengkap tersedia di [instruksi skill Klip Pendek](docs/gemini/clipper-instructions.md) dan [instruksi skill Ringkas Video](docs/gemini/clipper-ringkas-instructions.md). File `.py` diparsing sebagai data Python literal yang kompatibel; Clipper98 **tidak menjalankan kode Python** dari file impor.

### Ketentuan metadata manifest

Untuk pemrosesan klip, kandidat disimpan pada `clips_data`. Bentuk ringkas berikut hanya menampilkan field penting; metadata lain seperti judul, deskripsi, caption, alasan, dan composite dapat disertakan sesuai alur:

```python
CLIPPER_JOB = {
    "schema_version": 1,
    "mode": "multi_source_daily",
    "target_market": "ID",
    "requested_candidate_count": 1,
    "sources": [
        {"source_id": "source_01", "url": "https://www.youtube.com/watch?v=VIDEO_ID"}
    ],
    "clips_data": [
        {
            "id": "clip_01",
            "source_id": "source_01",
            "start_seconds": 60,
            "end_seconds": 115,
            "selected": True,
            "day": "Senin",
            "slot": 1,
            "youtube_title": "Contoh judul"
        }
    ]
}
```

`target_market` menerima tepat `US` atau `ID` (huruf besar/kecil tidak berpengaruh). Untuk satu batch, letakkan field di root. Nilai per klip dapat menimpa market root; `source.target_market` juga tersedia. Hari harus memakai nama Indonesia `Senin`, `Selasa`, `Rabu`, `Kamis`, `Jumat`, `Sabtu`, atau `Minggu`. Isi `day` dan `slot` bersama-sama; keduanya dapat dikosongkan agar scheduler menentukan urutan otomatis. ID kandidat harus unik, misalnya `clip_01` atau `custom_01`.

Untuk Ringkas Video, gunakan `"mode": "condense"` dan isi `keep_segments` dengan segmen berurutan yang tidak tumpang tindih. Masing-masing segmen memakai `start_seconds`, `end_seconds`, dan `reason`; metadata judul/deskripsi berada di root manifest atau metadata klip.

## YouTube Auto-Scheduler

Auto-Scheduler mengubah **Start Date** dan metadata `day` + `slot` menjadi waktu tayang. Alur ringkasnya:

1. Pilih video yang ingin diunggah di tab YouTube Publisher.
2. Isi **Start Date**. Tanggal dalam bentuk tanggal lokal aplikasi; semua jam jadwal memakai WIB (UTC+7).
3. Klik **AUTO-SCHEDULE** untuk menghitung jadwal dan menampilkan preview berisi filename, market, hari/slot, dan waktu publish WIB.
4. Periksa baris preview dan pastikan waktunya berada di masa depan.
5. Hubungkan channel bila belum tersambung, lalu klik **UPLOAD SCHEDULED VIDEOS**.

Untuk satu video, panel **OPTIONAL MANUAL OVERRIDE · WIB** dapat menetapkan tanggal dan jam khusus. Gunakan ini bila jadwal video tertentu perlu berbeda dari hasil auto-schedule.

Waktu tersebut dikirim ke YouTube Data API sebagai `status.publishAt` dalam UTC. Video diunggah dengan status **Private** dan `Made for Kids` diset **false**. Ketersediaan publikasi terjadwal tetap tunduk pada aturan dan limit akun YouTube.

### Deteksi market

Urutan sumber market yang digunakan:

1. `target_market` pada metadata item/klip atau manifest.
2. Market yang disimpan dalam metadata MP4.
3. Bahasa render/manifest: `id`, `id-ID`, atau `in` dipetakan ke `ID`; `en` atau `en-US` dipetakan ke `US`.
4. Profil channel aktif yang identitasnya memuat penanda `-us`/`usa` atau `-id`/`indo` pada URL profil.

Jika market tetap tidak diketahui, AUTO-SCHEDULE meminta market eksplisit. Untuk menghindari hasil tebak, isi `target_market` secara langsung pada root manifest atau klip.

### Preset jadwal WIB

Preset awal aplikasi:

| Market | Slot 1 | Slot 2 | Slot 3 |
| --- | ---: | ---: | ---: |
| **US · Tier 1** | 07:30 | 20:00 | 02:00 |
| **ID · Tier 3** | 11:30 | 16:30 | 19:00 |

Jam dapat diedit pada **SCHEDULER SETTINGS** dan dikembalikan ke preset awal. Slot tambahan memakai interval konfigurasi; nilai awal **3 jam**. Pastikan preset tetap berurutan sesuai nomor slot yang dipakai dalam manifest.

### Perhitungan hari dan slot

- Jika `day` sama dengan hari Start Date, video dapat dijadwalkan pada tanggal itu selama waktu publish-nya masih di masa depan.
- Jika berbeda, scheduler mencari hari tersebut pada atau setelah Start Date.
- Jika kombinasi market, hari, dan slot muncul lagi, kemunculan berikutnya dipindah **7 hari**.
- Slot yang melampaui tengah malam disesuaikan ke tanggal berikutnya.
- Jika `day`/`slot` tidak tersedia, video diberi urutan otomatis berdasarkan Start Date dan jumlah preset market.
- Waktu yang sudah lewat ditolak; pindahkan Start Date ke tanggal berikutnya.

Contoh dengan Start Date **Sabtu, 12 Desember 2026** dan preset ID: `Sabtu` + `slot: 1` jatuh pada 12 Desember pukul **11:30 WIB**; `Senin` + `slot: 2` jatuh pada 14 Desember pukul **16:30 WIB**. File lain dengan kombinasi `Senin` + `slot: 2` yang sama akan ditempatkan pada Senin berikutnya.

Metadata title, description, market, bahasa, hari, dan slot ikut disimpan pada komentar metadata MP4 dengan format internal `clipper98_metadata_v1`. Ini membantu menjaga metadata saat video ditambahkan ulang ke antrean.

### Hubungkan channel YouTube

1. Di Google Cloud, pilih atau buat project dan aktifkan **YouTube Data API v3**.
2. Siapkan OAuth client dengan application type **Desktop app**. Clipper98 meminta scope `youtube.upload` untuk upload video dan `youtube.readonly` untuk membaca profil channel.
3. Klik **CONNECT YOUTUBE** di Clipper98 dan pilih file OAuth client JSON Anda.
4. Masuk dengan akun Google yang mengelola channel dan berikan scope yang diminta.
5. Jika consent screen masih **Testing**, tambahkan akun tersebut sebagai test user. Token pada aplikasi OAuth External dalam mode Testing dapat kedaluwarsa setelah tujuh hari.

OAuth client JSON tidak disediakan oleh repository atau installer. Saat dipilih di aplikasi, isi JSON dan token OAuth disimpan lokal dalam data yang dienkripsi dengan perlindungan akun Windows saat ini. Jangan commit file kredensial ke GitHub. Dokumentasi lanjutan ada di [panduan autentikasi YouTube](https://developers.google.com/youtube/data/guides/authentication).

**Catatan antrean:** antrean dan jadwal lokal tidak membaca jadwal yang dibuat di YouTube Studio atau di PC lain. Periksa YouTube Studio jika perlu memastikan jadwal channel dari sumber lain.

## Pengaturan dan penyimpanan lokal

| Data | Lokasi/default |
| --- | --- |
| Video hasil | Folder output yang dipilih; default Windows biasanya `Videos\Clipper98`. |
| Settings dan preferensi | `%APPDATA%\Clipper98\settings.json` (terenkripsi untuk akun Windows aktif). |
| Cache sementara | `%TEMP%\Clipper98` dan `%LOCALAPPDATA%\Clipper98\Cache`. |
| Tool dan model | Subfolder `tools` di samping `Clipper98.exe`. |
| OAuth client dan token YouTube | `%APPDATA%\Clipper98` (data terenkripsi untuk akun Windows aktif). |

Tombol **HAPUS TEMP/CACHE** hanya membersihkan cache milik Clipper98. Aplikasi tidak menghapus folder hasil, settings, token, tool, atau model ketika membersihkan cache.

## Pemecahan masalah

### Manifest ditolak sebagai bukan format CLIPPER_JOB

Pastikan file dimulai dengan `CLIPPER_JOB =` dan hanya berisi satu object manifest. Simpan dari assignment sampai kurung penutup terakhir. Jangan sertakan pagar blok kode atau penjelasan Gemini; simpan sebagai `.py`, bukan `.py.txt`.

### Market tidak terdeteksi

Tambahkan `"target_market": "US"` atau `"target_market": "ID"` di root `CLIPPER_JOB`. Pastikan value tepat dan jangan hanya mengandalkan nama file atau bahasa subtitle.

### Preview jadwal menolak waktu

Start Date dan preset dapat menghasilkan waktu yang sudah lewat. Pilih tanggal mulai yang lebih maju; pastikan semua waktu dan zona yang ditinjau adalah WIB.

### YouTube meminta izin atau menolak koneksi

Periksa YouTube Data API v3, tipe OAuth **Desktop app**, akun test user, dan scope upload. Jika token lama tidak memiliki scope yang diperlukan, disconnect lalu hubungkan kembali dan setujui semua izin yang diminta.

### Whisper atau tool belum tersedia

Buka **SETUP** dan unduh komponen yang ditandai belum tersedia. Whisper Large-v3-Turbo membutuhkan ruang disk sekitar 1,5 GiB dan koneksi untuk unduhan pertama.

## Persyaratan dan privasi

- Windows x64 dan ruang disk yang cukup untuk tool, cache kerja, video sumber, serta hasil render.
- Internet untuk mengunduh tools/video, menghubungkan YouTube, dan menggunakan layanan TTS online.
- Whisper memproses audio menggunakan model yang tersimpan di PC setelah model diunduh.
- Gemini bukan bagian dari proses otomatis Clipper98; prompt dikirim dan hasil manifest disalin oleh pengguna.
- OAuth client JSON dan Fish Audio API key milik pengguna tidak disertakan di installer. Jangan unggah kredensial, token, atau video privat ke issue publik.

Untuk detail lisensi dependensi, lihat [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Kode utama repository ini belum memiliki file `LICENSE`.

## Build dari source

Build dan installer ditujukan untuk Windows x64. Prasyarat: Git, .NET 10 SDK, koneksi untuk restore NuGet, dan Inno Setup jika ingin membuat installer.

```powershell
git clone https://github.com/mnzrsyq/Clipper98.git
Set-Location Clipper98
.\Build-Clipper98.bat
```

Untuk membuat installer secara lokal, pastikan `ISCC.exe` dari Inno Setup tersedia di `PATH`, kemudian:

```powershell
.\Release-Clipper98.bat -Version "X.Y.Z"
```

File publish muncul di `artifacts\publish`; installer lokal berada di `artifacts\installer`. Tool unduhan dan model Whisper tidak ikut dalam paket. GitHub Actions membuat release installer Windows ketika tag versi `v*` didorong.

## Struktur repository

| Path | Peran |
| --- | --- |
| `MainWindow.xaml` dan `MainWindow.xaml.cs` | Workspace editor, thumbnail, publisher, dan alur aplikasi. |
| `Models.cs` dan `ClipperJobScript.cs` | Model manifest dan parser data-only untuk `CLIPPER_JOB`. |
| `ClipPipeline.cs`, `ClipRenderer.cs`, `CompositeVideoCompiler.cs` | Pipeline render klip, subtitle, audio, dan komposisi. |
| `YtDlpService.cs`, `WhisperService.cs`, `TtsService.cs`, `YouTubeUploadService.cs` | Integrasi unduhan, transkripsi, TTS, dan YouTube Data API. |
| `VideoMetadataCodec.cs` | Penyimpanan metadata publikasi pada MP4. |
| `.skill/` | Paket ZIP skill Klip Pendek dan Ringkas Video. |
| `docs/gemini/` dan `docs/GEMINI-SKILLS.md` | Instruksi siap salin dan panduan membuat skill Gemini. |
| `screenshots/` | Gambar terbaru untuk halaman repository. |
| `scripts/` dan `installer/` | Script build/release dan konfigurasi Inno Setup. |
| `.github/workflows/release.yml` | Build installer dan publikasi GitHub Release dari tag. |
| `THIRD-PARTY-NOTICES.md` | Catatan lisensi komponen pihak ketiga. |

## Kontribusi

Issue dan pull request dipersilakan. Sertakan versi Windows, langkah reproduksi, dan pesan error yang relevan. Hapus informasi akun, URL privat, credential, dan metadata pribadi sebelum membagikan log.

---

<div align="center"><sub>Dibuat untuk alur produksi klip yang tetap berada di PC Anda.</sub></div>
