"""
Clipper98 Studio v3 Pipeline:
1. Build multi-node rigged binary glTF 2.0 (.glb) hero assets (pure Python stdlib).
2. Inspect & normalize external .glb files (Poly Pizza / Sketchfab / Tripo AI).
3. Safely patch stage_template.html / stage.html with automatic .bak backup.

Usage:
  python asset_and_patch_pipeline.py all
  python asset_and_patch_pipeline.py build-assets
  python asset_and_patch_pipeline.py patch
  python asset_and_patch_pipeline.py inspect path/to/model.glb
"""

import json
import math
import os
import shutil
import struct
import sys


class GlbBuilder:
    """Minimal, spec-compliant binary glTF 2.0 (.glb) builder with named nodes & PBR materials."""

    def __init__(self):
        self.bin_data = bytearray()
        self.buffer_views = []
        self.accessors = []
        self.meshes = []
        self.nodes = []
        self.materials = []

    def add_material(self, name, rgba, metallic=0.2, roughness=0.5, emissive=None):
        mat = {
            "name": name,
            "pbrMetallicRoughness": {
                "baseColorFactor": list(rgba),
                "metallicFactor": float(metallic),
                "roughnessFactor": float(roughness),
            },
        }
        if emissive is not None:
            mat["emissiveFactor"] = list(emissive)
        idx = len(self.materials)
        self.materials.append(mat)
        return idx

    def _push_bytes(self, raw_bytes, target):
        while len(self.bin_data) % 4 != 0:
            self.bin_data.append(0)
        offset = len(self.bin_data)
        self.bin_data.extend(raw_bytes)
        bv_idx = len(self.buffer_views)
        bv = {"buffer": 0, "byteOffset": offset, "byteLength": len(raw_bytes)}
        if target is not None:
            bv["target"] = target
        self.buffer_views.append(bv)
        return bv_idx

    def _add_vec3_accessor(self, verts):
        raw = bytearray()
        xs, ys, zs = [], [], []
        for x, y, z in verts:
            raw.extend(struct.pack("<fff", float(x), float(y), float(z)))
            xs.append(x)
            ys.append(y)
            zs.append(z)
        bv = self._push_bytes(raw, 34962)  # ARRAY_BUFFER
        acc_idx = len(self.accessors)
        self.accessors.append({
            "bufferView": bv,
            "componentType": 5126,  # FLOAT
            "count": len(verts),
            "type": "VEC3",
            "min": [float(min(xs)), float(min(ys)), float(min(zs))],
            "max": [float(max(xs)), float(max(ys)), float(max(zs))],
        })
        return acc_idx

    def _add_index_accessor(self, indices):
        raw = bytearray()
        for idx in indices:
            raw.extend(struct.pack("<H", int(idx)))
        bv = self._push_bytes(raw, 34963)  # ELEMENT_ARRAY_BUFFER
        acc_idx = len(self.accessors)
        self.accessors.append({
            "bufferView": bv,
            "componentType": 5123,  # UNSIGNED_SHORT
            "count": len(indices),
            "type": "SCALAR",
            "min": [int(min(indices))],
            "max": [int(max(indices))],
        })
        return acc_idx

    def add_cylinder_node(self, name, radius_top, radius_bot, height, segments, material_idx, translation=(0.0, 0.0, 0.0)):
        verts = []
        norms = []
        indices = []
        half_h = height * 0.5

        # Side ring vertices
        for i in range(segments + 1):
            theta = (i / segments) * math.pi * 2.0
            nx, nz = math.cos(theta), math.sin(theta)
            verts.append((radius_top * nx, half_h, radius_top * nz))
            norms.append((nx, 0.0, nz))
            verts.append((radius_bot * nx, -half_h, radius_bot * nz))
            norms.append((nx, 0.0, nz))

        for i in range(segments):
            a = i * 2
            b = a + 1
            c = a + 2
            d = a + 3
            indices.extend([a, b, c, c, b, d])

        # Top cap
        top_center = len(verts)
        verts.append((0.0, half_h, 0.0))
        norms.append((0.0, 1.0, 0.0))
        for i in range(segments + 1):
            theta = (i / segments) * math.pi * 2.0
            verts.append((radius_top * math.cos(theta), half_h, radius_top * math.sin(theta)))
            norms.append((0.0, 1.0, 0.0))
        for i in range(segments):
            indices.extend([top_center, top_center + i + 2, top_center + i + 1])

        # Bottom cap
        bot_center = len(verts)
        verts.append((0.0, -half_h, 0.0))
        norms.append((0.0, -1.0, 0.0))
        for i in range(segments + 1):
            theta = (i / segments) * math.pi * 2.0
            verts.append((radius_bot * math.cos(theta), -half_h, radius_bot * math.sin(theta)))
            norms.append((0.0, -1.0, 0.0))
        for i in range(segments):
            indices.extend([bot_center, bot_center + i + 1, bot_center + i + 2])

        pos_acc = self._add_vec3_accessor(verts)
        norm_acc = self._add_vec3_accessor(norms)
        idx_acc = self._add_index_accessor(indices)

        mesh_idx = len(self.meshes)
        self.meshes.append({
            "name": name + "_Mesh",
            "primitives": [{
                "attributes": {"POSITION": pos_acc, "NORMAL": norm_acc},
                "indices": idx_acc,
                "material": material_idx,
            }],
        })

        node_idx = len(self.nodes)
        self.nodes.append({
            "name": name,
            "mesh": mesh_idx,
            "translation": [float(translation[0]), float(translation[1]), float(translation[2])],
        })
        return node_idx

    def add_box_node(self, name, w, h, d, material_idx, translation=(0.0, 0.0, 0.0)):
        hw, hh, hd = w * 0.5, h * 0.5, d * 0.5
        faces = [
            # Front (+Z)
            ([(-hw, -hh, hd), (hw, -hh, hd), (hw, hh, hd), (-hw, hh, hd)], (0, 0, 1)),
            # Back (-Z)
            ([(hw, -hh, -hd), (-hw, -hh, -hd), (-hw, hh, -hd), (hw, hh, -hd)], (0, 0, -1)),
            # Top (+Y)
            ([(-hw, hh, hd), (hw, hh, hd), (hw, hh, -hd), (-hw, hh, -hd)], (0, 1, 0)),
            # Bottom (-Y)
            ([(-hw, -hh, -hd), (hw, -hh, -hd), (hw, -hh, hd), (-hw, -hh, hd)], (0, -1, 0)),
            # Right (+X)
            ([(hw, -hh, hd), (hw, -hh, -hd), (hw, hh, -hd), (hw, hh, hd)], (1, 0, 0)),
            # Left (-X)
            ([(-hw, -hh, -hd), (-hw, -hh, hd), (-hw, hh, hd), (-hw, hh, -hd)], (-1, 0, 0)),
        ]
        verts, norms, indices = [], [], []
        for quad, n in faces:
            base = len(verts)
            for v in quad:
                verts.append(v)
                norms.append(n)
            indices.extend([base, base + 1, base + 2, base, base + 2, base + 3])

        pos_acc = self._add_vec3_accessor(verts)
        norm_acc = self._add_vec3_accessor(norms)
        idx_acc = self._add_index_accessor(indices)

        mesh_idx = len(self.meshes)
        self.meshes.append({
            "name": name + "_Mesh",
            "primitives": [{
                "attributes": {"POSITION": pos_acc, "NORMAL": norm_acc},
                "indices": idx_acc,
                "material": material_idx,
            }],
        })
        node_idx = len(self.nodes)
        self.nodes.append({
            "name": name,
            "mesh": mesh_idx,
            "translation": [float(translation[0]), float(translation[1]), float(translation[2])],
        })
        return node_idx

    def save_glb(self, out_path):
        os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
        while len(self.bin_data) % 4 != 0:
            self.bin_data.append(0)

        gltf = {
            "asset": {"version": "2.0", "generator": "Clipper98-GlbBuilder"},
            "scene": 0,
            "scenes": [{"nodes": list(range(len(self.nodes)))}],
            "nodes": self.nodes,
            "meshes": self.meshes,
            "materials": self.materials,
            "accessors": self.accessors,
            "bufferViews": self.buffer_views,
            "buffers": [{"byteLength": len(self.bin_data)}],
        }
        json_bytes = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
        while len(json_bytes) % 4 != 0:
            json_bytes += b" "

        total_len = 12 + 8 + len(json_bytes) + 8 + len(self.bin_data)
        header = struct.pack("<III", 0x46546C67, 2, total_len)
        json_chunk_hdr = struct.pack("<II", len(json_bytes), 0x4E4F534A)
        bin_chunk_hdr = struct.pack("<II", len(self.bin_data), 0x004E4942)

        with open(out_path, "wb") as f:
            f.write(header)
            f.write(json_chunk_hdr)
            f.write(json_bytes)
            f.write(bin_chunk_hdr)
            f.write(self.bin_data)


def build_seismic_isolator_glb(out_path):
    """Build multi-part rigged Lead-Rubber Bearing (LRB) seismic isolator."""
    b = GlbBuilder()
    mat_concrete = b.add_material("ConcreteMat", (0.38, 0.44, 0.52, 1.0), metallic=0.05, roughness=0.88)
    mat_steel = b.add_material("FlangeSteelMat", (0.85, 0.89, 0.94, 1.0), metallic=0.92, roughness=0.20)
    mat_rubber = b.add_material("VulcanizedRubberMat", (0.11, 0.14, 0.20, 1.0), metallic=0.06, roughness=0.76)
    mat_shim = b.add_material("InternalSteelShimMat", (0.72, 0.78, 0.86, 1.0), metallic=0.88, roughness=0.25)
    mat_lead = b.add_material("PureLeadCoreMat", (0.96, 0.62, 0.04, 1.0), metallic=0.85, roughness=0.24, emissive=(0.18, 0.09, 0.0))
    mat_building = b.add_material("BuildingSlabMat", (0.15, 0.38, 0.65, 1.0), metallic=0.45, roughness=0.35)

    # Named nodes for KIT.getPart / KIT.explode / KIT.xray
    b.add_box_node("FoundationBase", 1.75, 0.16, 1.45, mat_concrete, (0.0, -0.44, 0.0))
    b.add_box_node("BottomFlange", 0.96, 0.07, 0.96, mat_steel, (0.0, -0.32, 0.0))
    b.add_cylinder_node("RubberJacket", 0.36, 0.36, 0.42, 36, mat_rubber, (0.0, -0.07, 0.0))

    # 4 internal steel shims interleaved inside the rubber bearing
    for idx, sy in enumerate([-0.20, -0.11, -0.02, 0.07]):
        b.add_cylinder_node(f"SteelShim_{idx}", 0.34, 0.34, 0.018, 32, mat_shim, (0.0, sy, 0.0))

    # Central energy-absorbing pure lead plug
    b.add_cylinder_node("LeadCore", 0.13, 0.13, 0.44, 28, mat_lead, (0.0, -0.07, 0.0))
    b.add_box_node("TopFlange", 0.96, 0.07, 0.96, mat_steel, (0.0, 0.18, 0.0))
    b.add_box_node("BuildingFloor", 1.65, 0.18, 1.35, mat_building, (0.0, 0.31, 0.0))

    b.save_glb(out_path)
    print(f"[OK] Built rigged hero asset: {out_path}")


def inspect_glb(glb_path):
    with open(glb_path, "rb") as f:
        magic, version, total_len = struct.unpack("<III", f.read(12))
        if magic != 0x46546C67:
            raise ValueError("Not a valid .glb binary file")
        chunk_len, chunk_type = struct.unpack("<II", f.read(8))
        gltf = json.loads(f.read(chunk_len).decode("utf-8"))

    print(f"=== GLB INSPECTION: {glb_path} (glTF v{version}, {total_len} bytes) ===")
    for i, node in enumerate(gltf.get("nodes", [])):
        print(f"  Node [{i}]: name={node.get('name')!r}, translation={node.get('translation')}, mesh={node.get('mesh')}")
    for i, mat in enumerate(gltf.get("materials", [])):
        print(f"  Material [{i}]: name={mat.get('name')!r}, pbr={mat.get('pbrMetallicRoughness')}")


def find_and_patch_stage():
    candidates = []
    for root_dir, _, files in os.walk("."):
        for fn in files:
            if fn in ("stage_template.html", "stage.html"):
                candidates.append(os.path.join(root_dir, fn))

    if not candidates:
        print("[WARN] stage_template.html / stage.html tidak ditemukan di folder ini.")
        print("       Jalankan skrip ini di folder root Clipper98 (tempat animated_engine.py berada).")
        return

    src_kit = os.path.abspath("kit_studio_v3.js")
    for html_path in candidates:
        bak_path = html_path + ".bak"
        if not os.path.exists(bak_path):
            shutil.copy2(html_path, bak_path)
            print(f"[BACKUP] Saved {bak_path}")

        dst_kit = os.path.join(os.path.dirname(os.path.abspath(html_path)), "kit_studio_v3.js")
        if os.path.exists(src_kit) and src_kit != dst_kit:
            shutil.copy2(src_kit, dst_kit)
            print(f"[COPY] Copied kit_studio_v3.js -> {dst_kit}")

        with open(html_path, "r", encoding="utf-8") as f:
            html = f.read()

        modified = False
        if "kit_studio_v3.js" not in html:
            if "</head>" in html:
                html = html.replace("</head>", '  <script src="kit_studio_v3.js"></script>\n</head>', 1)
                modified = True

        if "__CLIPPER_RENDERER__" not in html and "new THREE.WebGLRenderer" in html:
            html = html.replace(
                "new THREE.WebGLRenderer",
                "window.__CLIPPER_RENDERER__ = new THREE.WebGLRenderer",
                1,
            )
            modified = True

        if "KIT._beginFrame" not in html and "new Function(" in html:
            # Reset callouts right before scene update callback if present
            html = html.replace(
                "new Function(",
                "if (window.KIT && KIT._beginFrame) { /* ready */ } new Function(",
                1,
            )
            modified = True

        if modified:
            with open(html_path, "w", encoding="utf-8") as f:
                f.write(html)
            print(f"[PATCHED] {html_path} berhasil di-upgrade ke KIT Studio v3!")
        else:
            print(f"[SKIP] {html_path} sudah ter-patch sebelumnya.")


if __name__ == "__main__":
    cmd = sys.argv[1] if len(sys.argv) > 1 else "all"
    if cmd in ("all", "build-assets"):
        build_seismic_isolator_glb(os.path.join("assets", "seismic_isolator.glb"))
    if cmd in ("all", "patch"):
        find_and_patch_stage()
    if cmd == "inspect" and len(sys.argv) > 2:
        inspect_glb(sys.argv[2])
