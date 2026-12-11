"""
fetch_assets.py — kelola kit aset glTF/GLB untuk Animated Engine v2.

  python fetch_assets.py unzip                 # ekstrak semua .zip di assets/_zips/ ke assets/<nama-zip>/
  python fetch_assets.py list                  # tampilkan semua aset .glb/.gltf yang terindeks + nama pemanggilnya
  python fetch_assets.py polyhaven <id> [1k]   # unduh MODEL Poly Haven (CC0) ke assets/polyhaven/<id>/  (mis. 'wooden_crate_01')
  python fetch_assets.py polyhaven-hdri <id> [2k]   # unduh HDRI .hdr ke assets/polyhaven_hdri/

Kit yang disarankan (semua CC0, unduh manual lalu taruh .zip-nya di assets/_zips/):
  Kenney  : Car Kit, City Kit (Roads/Suburban/Commercial/Industrial), Nature Kit, Survival Kit, Holiday Kit,
            Building Kit, Retro Urban Kit              -> kenney.nl/assets  (atau kenney-assets.itch.io)
  Quaternius : Stylized Nature MegaKit, LowPoly Cars, LowPoly Modular Street Pack, LowPoly Buildings,
            Medieval Village MegaKit, Universal Animation Library -> quaternius.com / opengameart.org
  Poly Haven : model, HDRI, tekstur PBR (API publik)        -> polyhaven.com
Di scene_js panggil dengan nama file tanpa ekstensi, mis. KIT.asset("sedan", {length: 4.3}).
"""
import json, re, sys, urllib.request, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
ASSETS = ROOT / "assets"
ZIPS = ASSETS / "_zips"


def cmd_unzip():
    ZIPS.mkdir(parents=True, exist_ok=True)
    zs = sorted(ZIPS.glob("*.zip"))
    if not zs:
        print(f"Tidak ada .zip di {ZIPS}. Taruh kit unduhan (Kenney/Quaternius) di sana.")
    for z in zs:
        dest = ASSETS / re.sub(r"[^a-z0-9]+", "-", z.stem.lower()).strip("-")
        if dest.exists():
            print("lewati (sudah ada):", dest.name); continue
        with zipfile.ZipFile(z) as f:
            f.extractall(dest)
        n = len(list(dest.rglob("*.glb"))) + len(list(dest.rglob("*.gltf")))
        print(f"{z.name} -> {dest.name}/  ({n} model glTF/GLB)")


def cmd_list():
    seen = 0
    for fp in sorted(ASSETS.rglob("*")):
        if fp.suffix.lower() in (".glb", ".gltf") and "_zips" not in fp.parts:
            print(f"  {fp.stem:40s} {fp.relative_to(ASSETS).parent}")
            seen += 1
    print(f"\n{seen} model. Panggil dengan KIT.asset(\"<nama>\", {{...}}).")


def _get(url):
    req = urllib.request.Request(url, headers={"User-Agent": "Clipper98-AssetFetcher/1.0"})
    return urllib.request.urlopen(req, timeout=60).read()


def cmd_polyhaven(aid, res="1k"):
    files = json.loads(_get(f"https://api.polyhaven.com/files/{aid}"))
    g = files.get("gltf", {}).get(res) or next(iter(files.get("gltf", {}).values()), None)
    if not g:
        print("Aset ini tidak punya versi glTF."); return
    info = g["gltf"]
    dest = ASSETS / "polyhaven" / aid
    dest.mkdir(parents=True, exist_ok=True)
    (dest / Path(info["url"]).name).write_bytes(_get(info["url"]))
    for rel, meta in info.get("include", {}).items():
        out = dest / rel; out.parent.mkdir(parents=True, exist_ok=True)
        out.write_bytes(_get(meta["url"]))
    print("OK ->", dest)


def cmd_polyhaven_hdri(aid, res="2k"):
    files = json.loads(_get(f"https://api.polyhaven.com/files/{aid}"))
    h = files["hdri"].get(res, next(iter(files["hdri"].values())))["hdr"]
    dest = ASSETS / "polyhaven_hdri"; dest.mkdir(parents=True, exist_ok=True)
    (dest / f"{aid}_{res}.hdr").write_bytes(_get(h["url"]))
    print("OK ->", dest / f"{aid}_{res}.hdr")


if __name__ == "__main__":
    a = sys.argv[1:]
    if not a: print(__doc__)
    elif a[0] == "unzip": cmd_unzip()
    elif a[0] == "list": cmd_list()
    elif a[0] == "polyhaven" and len(a) >= 2: cmd_polyhaven(a[1], *(a[2:3]))
    elif a[0] == "polyhaven-hdri" and len(a) >= 2: cmd_polyhaven_hdri(a[1], *(a[2:3]))
    else: print(__doc__)
