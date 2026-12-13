# Cara Menggunakan Clipper98

Clipper98 membuat video dari URL YouTube. Gemini membantu memilih bagian video dan menyiapkan manifest; Clipper98 yang mengunduh dan merender video di PC.

## Persiapan Gemini

Buat skill Gemini **clipper** dan **clipper-ringkas** satu kali. Ikuti [Panduan Skill Gemini](https://github.com/mnzrsyq/Clipper98/blob/main/docs/GEMINI-SKILLS.md). Panduan itu memakai menu **Create manually**, jadi tidak perlu mengunggah file.

## Buat video

1. Buka Clipper98. Tempel URL video YouTube publik ke kolom **SOURCE URL**.
2. Pilih **Klip Pendek** untuk membuat beberapa potongan mandiri, atau **Ringkas Video** untuk membuat satu video pendek dari bagian-bagian yang dipertahankan.
3. Atur jumlah kandidat pada **Klip Pendek**. Pada **Ringkas Video**, atur target durasi dan pilihan narasi jika diperlukan.
4. Klik **PROMPT GEMINI**. Clipper98 menyalin prompt ke clipboard.
5. Buka chat baru di [Gemini](https://gemini.google.com). Ketik `/`, pilih skill **clipper** atau **clipper-ringkas** sesuai mode, lalu tempel prompt yang disalin.
6. Salin isi manifest yang ditampilkan Gemini, mulai dari `CLIPPER_JOB =` sampai kurung penutupnya. Jangan salin teks di luar blok kode. Buka Notepad dan tempel isinya.
7. Di Notepad, pilih **Save as**. Beri nama file dengan akhiran `.py`, contohnya `clipper_job.py`. Pilih **All files** pada tipe file dan simpan.
8. Kembali ke Clipper98, klik **IMPORT .PY**, lalu pilih file tadi. Jika berhasil, daftar kandidat atau bagian video akan muncul.
9. Periksa timestamp, pilihan klip, subtitle, framing, dan narasi. Klik **RENDER** untuk membuat MP4 final.
10. Pantau **LOG PROSES**. Klik **OPEN FOLDER** setelah proses selesai untuk melihat hasilnya.

Simpan hanya isi manifest, mulai dari `CLIPPER_JOB =` sampai kurung penutup terakhir. Jangan ikut menyalin teks penjelasan Gemini. Pastikan file berakhiran `.py`, bukan `.py.txt`.

## Atur hasil

- Pada **Klip Pendek**, pilih kandidat yang ingin dirender dan atur subtitle atau framing.
- Pada **Ringkas Video**, periksa urutan bagian yang dipertahankan. Voice-over tersedia sebagai pilihan.
- **Canvas** menentukan video vertikal atau horizontal. **Max crop** membatasi seberapa ketat Smart Crop boleh memotong (9:16, 4:5, atau hanya full frame).
- **Smart Crop** berpindah antara 9:16, 4:5, dan full frame sesuai wajah, orang, dan kendaraan yang terdeteksi, tidak pernah lebih ketat dari Max crop. Tanpa Smart Crop, Clipper98 menampilkan seluruh frame dengan latar blur.
- Model deteksi objek diunduh dari **SETUP > Download missing components**. Tanpa model itu Smart Crop tetap jalan memakai wajah saja.
- Folder hasil bisa diubah dari aplikasi. Default-nya `Videos\Clipper98`.
- Untuk subtitle, pilih **Otomatis** atau **Whisper**. Jika subtitle YouTube tidak tersedia dan subtitle aktif, Clipper98 dapat memakai Whisper Large-v3-Turbo.
- **HAPUS TEMP/CACHE** membersihkan cache lokal tanpa menghapus hasil video atau pengaturan.

## Jika manifest tidak bisa diimpor

Pastikan file hanya berisi manifest, tidak ada pagar blok kode atau penjelasan Gemini, lalu simpan ulang sebagai file `.py` dengan tipe **All files**. Jika Gemini memotong jawabannya, minta Gemini mengirim ulang seluruh manifest dalam satu blok kode Python sebelum menyimpannya.

## Voice-over

Voice-over tersedia pada **Ringkas Video**. Di **PENGATURAN SUARA**, pilih Fish Audio atau Edge-TTS. Fish Audio memerlukan API key; Clipper98 menyimpan key terenkripsi pada akun Windows lokal. Kedua layanan memerlukan koneksi internet.

## Instal dan update

1. Buka [GitHub Releases](https://github.com/mnzrsyq/Clipper98/releases).
2. Unduh installer terbaru bernama `Clipper98-Setup-vX.Y.Z.exe`, lalu jalankan.
3. Untuk update, jalankan installer terbaru di PC yang sama. Pengaturan, cache, tools, dan model yang sudah diunduh tetap tersimpan.

Pada penggunaan pertama, buka **SETUP** lalu pilih **UNDUH KOMPONEN KURANG**. Clipper98 mengunduh komponen yang diperlukan ke PC. Model Whisper Large-v3-Turbo sekitar 1,5 GiB dan hanya diunduh jika belum tersedia serta diperlukan.

## Upload dan jadwalkan di YouTube

1. Siapkan OAuth client JSON bertipe **Desktop app** dari Google Cloud dengan YouTube Data API v3 aktif. Tambahkan akun channel sebagai test user jika project masih berstatus **Testing**.
2. Klik ikon YouTube di Clipper98, pilih **CONNECT YOUTUBE**, lalu pilih file JSON. Masuk ke Google dengan akun yang mengelola channel.
3. Hasil render baru otomatis masuk ke publication queue dengan metadata dari manifest. Untuk render lama, klik **ADD VIDEOS**, lalu **IMPORT METADATA (.PY)** untuk mengisi judul dan deskripsi dari manifest yang sesuai.
4. Centang video yang akan diproses, masukkan **Start Date**, lalu klik **AUTO-SCHEDULE**. Tinjau market dan jadwal WIB pada tabel preview sebelum upload.
5. Klik **UPLOAD SCHEDULED VIDEOS**. Video dikirim sebagai Private dengan waktu tayang terjadwal; audience default-nya **Not Made for Kids**.

Status jadwal hanya disimpan dalam antrean lokal di PC ini. Auto-Schedule tidak membaca jadwal yang dibuat dari PC lain atau YouTube Studio.

Manifest memakai `target_market` (`US` atau `ID`) untuk memilih preset otomatis; nilainya dapat berada di level batch, sumber, atau klip. `day` dan `slot` opsional, dan bila tidak tersedia urutan video dihitung mulai Start Date. Kombinasi hari-slot yang berulang dijadwalkan di minggu berikutnya. Edit jam preset dan interval slot tambahan lewat **SCHEDULER SETTINGS**.
