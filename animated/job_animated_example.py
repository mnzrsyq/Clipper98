# Contoh file job untuk tab "Animated" (Clipper98) / animated_engine.py
# File ini hanya DIBACA sebagai data (tidak pernah dieksekusi): tulis literal saja.
#
# Field per video:
#   title            judul (tampil di atas video)
#   voice            "ardi" | "gadis" | nama voice Edge-TTS lain (mis. "id-ID-ArdiNeural"); kosong = voice default di UI
#   rate             kecepatan bicara, mis. "+10%" atau "-5%" (opsional)
#   accent           warna aksen hex (opsional), mis. "#4FC3F7"
#   youtube_title / description / hashtags   dipakai untuk METADATA_KONTEN.md dan antrean Publisher
#   beats            daftar kalimat. Satu beat = satu kalimat = satu panggilan Edge-TTS = satu adegan 3D.
#                    Boleh berupa string saja, atau dict:
#                      text   (wajib) kalimat yang diucapkan
#                      scene  planet | atom | cube | helix | wave | bars | knot | particles  (kosong = bergilir otomatis)
#                      label  teks pendek di bawah objek 3D (opsional)
#                      color  warna hex adegan (opsional)
#                      values angka untuk scene "bars" (opsional)
#   script           alternatif beats: satu paragraf, otomatis dipecah per kalimat
VIDEOS = [
    {
        "title": "Kenapa Langit Berwarna Biru?",
        "voice": "ardi",
        "rate": "+0%",
        "accent": "#4FC3F7",
        "youtube_title": "Kenapa Langit Berwarna Biru? Jawabannya Bikin Kaget!",
        "description": "Penjelasan singkat tentang hamburan Rayleigh dan warna langit.",
        "hashtags": ["#shorts", "#sains", "#edukasi", "#fisika"],
        "beats": [
            {"text": "Pernah nggak kamu bertanya, kenapa langit berwarna biru?", "scene": "planet", "label": "Langit biru"},
            {"text": "Cahaya matahari sebenarnya terdiri dari banyak warna.", "scene": "particles", "label": "Banyak warna"},
            {"text": "Cahaya biru paling mudah dihamburkan oleh molekul udara.", "scene": "atom", "label": "Hamburan Rayleigh"},
            {"text": "Makin pendek gelombangnya, makin kuat dihamburkan.", "scene": "wave"},
            {"text": "Itulah sebabnya langit tampak biru, bukan hijau!", "scene": "bars", "values": [10, 30, 60, 95]},
        ],
    },
    {
        "title": "DNA: Buku Resep Kehidupan",
        "voice": "gadis",
        "accent": "#BA68C8",
        "script": "Setiap sel di tubuhmu menyimpan DNA. DNA berbentuk tangga yang berpilin. Urutan hurufnya menentukan sifat tubuhmu.",
    },
]
