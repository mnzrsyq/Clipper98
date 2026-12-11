(function (global) {
  "use strict";

  var KIT = global.KIT = global.KIT || {};
  KIT._assets = KIT._assets || {};
  KIT._callouts = [];
  KIT._calloutLayer = null;
  KIT._envReady = false;
  KIT._envTexture = null;

  // --------------------------------------------------------------------------
  // 1. Color & Math Utilities
  // --------------------------------------------------------------------------
  KIT.col = function (hex) {
    return new THREE.Color(hex);
  };

  KIT.ease = KIT.ease || {
    outCubic: function (x) {
      x = Math.max(0, Math.min(1, x));
      return 1 - Math.pow(1 - x, 3);
    },
    inOutCubic: function (x) {
      x = Math.max(0, Math.min(1, x));
      return x < 0.5 ? 4 * x * x * x : 1 - Math.pow(-2 * x + 2, 3) / 2;
    },
    outBack: function (x) {
      x = Math.max(0, Math.min(1, x));
      var c1 = 1.70158;
      var c3 = c1 + 1;
      return 1 + c3 * Math.pow(x - 1, 3) + c1 * Math.pow(x - 1, 2);
    }
  };

  // --------------------------------------------------------------------------
  // 2. Procedural PBR Canvas Textures (Roughness & Bump Maps)
  // --------------------------------------------------------------------------
  KIT.tex = {
    _cache: {},
    brushedMetal: function () {
      if (this._cache.brushed) return this._cache.brushed;
      var c = document.createElement("canvas");
      c.width = 256;
      c.height = 256;
      var ctx = c.getContext("2d");
      ctx.fillStyle = "#808080";
      ctx.fillRect(0, 0, 256, 256);
      for (var y = 0; y < 256; y++) {
        var v = 110 + Math.floor(Math.sin(y * 1.7) * 18 + Math.cos(y * 0.43) * 14);
        ctx.fillStyle = "rgb(" + v + "," + v + "," + v + ")";
        ctx.fillRect(0, y, 256, 1);
      }
      var tex = new THREE.CanvasTexture(c);
      tex.wrapS = tex.wrapT = THREE.RepeatWrapping;
      this._cache.brushed = tex;
      return tex;
    },
    concrete: function () {
      if (this._cache.concrete) return this._cache.concrete;
      var c = document.createElement("canvas");
      c.width = 256;
      c.height = 256;
      var ctx = c.getContext("2d");
      ctx.fillStyle = "#7a7a7a";
      ctx.fillRect(0, 0, 256, 256);
      for (var i = 0; i < 2400; i++) {
        var x = (i * 73) % 256;
        var y = (i * 137) % 256;
        var v = 95 + (i % 65);
        ctx.fillStyle = "rgb(" + v + "," + v + "," + v + ")";
        ctx.fillRect(x, y, 2, 2);
      }
      var tex = new THREE.CanvasTexture(c);
      tex.wrapS = tex.wrapT = THREE.RepeatWrapping;
      this._cache.concrete = tex;
      return tex;
    },
    rubber: function () {
      if (this._cache.rubber) return this._cache.rubber;
      var c = document.createElement("canvas");
      c.width = 128;
      c.height = 128;
      var ctx = c.getContext("2d");
      ctx.fillStyle = "#555555";
      ctx.fillRect(0, 0, 128, 128);
      for (var y = 0; y < 128; y += 4) {
        ctx.fillStyle = (y % 8 === 0) ? "#686868" : "#444444";
        ctx.fillRect(0, y, 128, 2);
      }
      var tex = new THREE.CanvasTexture(c);
      tex.wrapS = tex.wrapT = THREE.RepeatWrapping;
      this._cache.rubber = tex;
      return tex;
    }
  };

  // --------------------------------------------------------------------------
  // 3. PBR Material Presets (KIT.pbr)
  // --------------------------------------------------------------------------
  KIT.pbr = {
    chrome: function (hex) {
      return new THREE.MeshStandardMaterial({
        color: new THREE.Color(hex !== undefined ? hex : 0xe2e8f0),
        metalness: 0.92,
        roughness: 0.16,
        roughnessMap: KIT.tex.brushedMetal(),
        bumpMap: KIT.tex.brushedMetal(),
        bumpScale: 0.004
      });
    },
    brushedGold: function (hex) {
      return new THREE.MeshStandardMaterial({
        color: new THREE.Color(hex !== undefined ? hex : 0xf59e0b),
        metalness: 0.88,
        roughness: 0.24,
        roughnessMap: KIT.tex.brushedMetal(),
        bumpMap: KIT.tex.brushedMetal(),
        bumpScale: 0.005
      });
    },
    gunmetal: function (hex) {
      return new THREE.MeshStandardMaterial({
        color: new THREE.Color(hex !== undefined ? hex : 0x334155),
        metalness: 0.78,
        roughness: 0.34,
        roughnessMap: KIT.tex.brushedMetal()
      });
    },
    anodized: function (hex) {
      return new THREE.MeshStandardMaterial({
        color: new THREE.Color(hex !== undefined ? hex : 0x0284c7),
        metalness: 0.65,
        roughness: 0.28
      });
    },
    rubber: function (hex) {
      return new THREE.MeshStandardMaterial({
        color: new THREE.Color(hex !== undefined ? hex : 0x1e293b),
        metalness: 0.06,
        roughness: 0.78,
        roughnessMap: KIT.tex.rubber(),
        bumpMap: KIT.tex.rubber(),
        bumpScale: 0.008
      });
    },
    concrete: function (hex) {
      return new THREE.MeshStandardMaterial({
        color: new THREE.Color(hex !== undefined ? hex : 0x64748b),
        metalness: 0.04,
        roughness: 0.88,
        roughnessMap: KIT.tex.concrete(),
        bumpMap: KIT.tex.concrete(),
        bumpScale: 0.012
      });
    },
    mattePolymer: function (hex) {
      return new THREE.MeshStandardMaterial({
        color: new THREE.Color(hex !== undefined ? hex : 0x475569),
        metalness: 0.08,
        roughness: 0.62
      });
    },
    ceramicWhite: function (hex) {
      return new THREE.MeshStandardMaterial({
        color: new THREE.Color(hex !== undefined ? hex : 0xf8fafc),
        metalness: 0.05,
        roughness: 0.22
      });
    },
    emissive: function (hex, intensity) {
      var c = new THREE.Color(hex !== undefined ? hex : 0x38bdf8);
      return new THREE.MeshStandardMaterial({
        color: c,
        emissive: c,
        emissiveIntensity: intensity !== undefined ? intensity : 0.85,
        metalness: 0.1,
        roughness: 0.25
      });
    }
  };

  // --------------------------------------------------------------------------
  // 4. Studio Renderer & Procedural IBL Environment (KIT.studio)
  // --------------------------------------------------------------------------
  KIT._buildStudioEnv = function (renderer) {
    if (KIT._envReady || !renderer || !THREE.PMREMGenerator) return KIT._envTexture;
    try {
      var pmrem = new THREE.PMREMGenerator(renderer);
      if (pmrem.compileEquirectangularShader) pmrem.compileEquirectangularShader();

      var envScene = new THREE.Scene();
      envScene.background = new THREE.Color(0x0f172a);

      // Softbox panels for realistic metallic & glass reflections
      var topBox = new THREE.Mesh(
        new THREE.PlaneGeometry(8, 8),
        new THREE.MeshBasicMaterial({ color: 0xffffff, side: THREE.DoubleSide })
      );
      topBox.position.set(0, 5, 0);
      topBox.rotation.x = Math.PI / 2;
      envScene.add(topBox);

      var warmKey = new THREE.Mesh(
        new THREE.PlaneGeometry(5, 6),
        new THREE.MeshBasicMaterial({ color: 0xfef3c7, side: THREE.DoubleSide })
      );
      warmKey.position.set(5, 2, 4);
      warmKey.lookAt(0, 0, 0);
      envScene.add(warmKey);

      var coolRim = new THREE.Mesh(
        new THREE.PlaneGeometry(5, 6),
        new THREE.MeshBasicMaterial({ color: 0x38bdf8, side: THREE.DoubleSide })
      );
      coolRim.position.set(-5, 2, -4);
      coolRim.lookAt(0, 0, 0);
      envScene.add(coolRim);

      var rt = pmrem.fromScene(envScene, 0.04);
      KIT._envTexture = rt.texture;
      KIT._envReady = true;
      pmrem.dispose();
    } catch (e) {
      console.warn("[KIT.studio] PMREM skipped:", e);
    }
    return KIT._envTexture;
  };

  KIT.studio = function (opts) {
    opts = opts || {};
    var targetScene = opts.scene || global.scene;
    var targetRoot = opts.root || global.root || targetScene;
    var renderer = opts.renderer || global.__CLIPPER_RENDERER__ || global.renderer;

    if (renderer) {
      try {
        if (THREE.ACESFilmicToneMapping !== undefined) {
          renderer.toneMapping = THREE.ACESFilmicToneMapping;
          renderer.toneMappingExposure = opts.exposure || 1.14;
        }
        if (THREE.sRGBEncoding !== undefined) {
          renderer.outputEncoding = THREE.sRGBEncoding;
        }
        if (renderer.shadowMap) {
          renderer.shadowMap.enabled = true;
          renderer.shadowMap.type = THREE.PCFSoftShadowMap;
        }
        var envTex = KIT._buildStudioEnv(renderer);
        if (envTex && targetScene) {
          targetScene.environment = envTex;
        }
      } catch (e) {
        console.warn("[KIT.studio] renderer config warning:", e);
      }
    }

    if (targetScene) {
      var bgHex = opts.bgColor !== undefined ? opts.bgColor : 0x0b1120;
      targetScene.background = new THREE.Color(bgHex);
      targetScene.fog = new THREE.FogExp2(bgHex, opts.fogDensity !== undefined ? opts.fogDensity : 0.038);
    }

    var group = new THREE.Group();
    if (targetRoot) targetRoot.add(group);

    // 3-Point Studio Lighting
    var hemi = new THREE.HemisphereLight(0xe0f2fe, 0x0f172a, 0.85);
    group.add(hemi);

    var key = new THREE.DirectionalLight(0xfffbeb, 1.45);
    key.position.set(3.4, 5.8, 4.2);
    key.castShadow = true;
    if (key.shadow) {
      key.shadow.mapSize.width = 2048;
      key.shadow.mapSize.height = 2048;
      key.shadow.bias = -0.0005;
    }
    group.add(key);

    var rim = new THREE.DirectionalLight(0x38bdf8, 0.95);
    rim.position.set(-3.6, 3.2, -3.4);
    group.add(rim);

    var fill = new THREE.DirectionalLight(0xf59e0b, 0.35);
    fill.position.set(0.0, -2.5, 3.0);
    group.add(fill);

    // Studio Pedestal Disc & Accent Ring
    var floorY = opts.floorY !== undefined ? opts.floorY : -1.15;
    var ringRadius = opts.ringRadius !== undefined ? opts.ringRadius : 1.75;
    var ringColor = opts.ringColor !== undefined ? opts.ringColor : 0x38bdf8;

    var disc = new THREE.Mesh(
      new THREE.CylinderGeometry(ringRadius + 0.55, ringRadius + 0.65, 0.12, 64),
      KIT.pbr.mattePolymer(0x111827)
    );
    disc.position.set(0, floorY - 0.06, 0);
    disc.receiveShadow = true;
    group.add(disc);

    var ring = new THREE.Mesh(
      new THREE.TorusGeometry(ringRadius, 0.022, 14, 72),
      KIT.pbr.emissive(ringColor, 0.9)
    );
    ring.rotation.x = Math.PI / 2;
    ring.position.set(0, floorY + 0.006, 0);
    group.add(ring);

    var grid = new THREE.GridHelper(ringRadius * 2.4, 16, 0x1e293b, 0x1e293b);
    grid.position.set(0, floorY + 0.002, 0);
    group.add(grid);

    return {
      group: group,
      disc: disc,
      ring: ring,
      floorY: floorY,
      update: function (t) {
        ring.rotation.z = t * 0.35;
      }
    };
  };

  // --------------------------------------------------------------------------
  // 5. Asset Loader & Node Lookup (KIT.getAsset / KIT.getPart)
  // --------------------------------------------------------------------------
  KIT.getAsset = function (name) {
    var entry = KIT._assets[name];
    if (!entry) return null;
    var clone = entry.clone(true);
    clone.traverse(function (node) {
      if (node.isMesh) {
        node.castShadow = true;
        node.receiveShadow = true;
        if (node.material) {
          node.material = node.material.clone();
        }
      }
    });
    return clone;
  };

  KIT.getPart = function (rootObj, partName) {
    if (!rootObj) return null;
    return rootObj.getObjectByName(partName) || null;
  };

  // --------------------------------------------------------------------------
  // 6. Exploded View & X-Ray Cutaway Helpers (KIT.explode / KIT.xray)
  // --------------------------------------------------------------------------
  KIT.explode = function (parts, amount, opts) {
    opts = opts || {};
    var stagger = opts.stagger !== undefined ? opts.stagger : 0.12;
    for (var i = 0; i < parts.length; i++) {
      var p = parts[i];
      if (!p || !p.mesh) continue;
      if (!p._base) {
        p._base = p.mesh.position.clone();
      }
      var delay = p.delay !== undefined ? p.delay : i * stagger;
      var local = Math.max(0, Math.min(1, (amount - delay) / Math.max(0.01, 1 - delay)));
      var eased = opts.overshoot ? KIT.ease.outBack(local) : KIT.ease.outCubic(local);
      p.mesh.position.set(
        p._base.x + (p.offset[0] || 0) * eased,
        p._base.y + (p.offset[1] || 0) * eased,
        p._base.z + (p.offset[2] || 0) * eased
      );
    }
  };

  KIT.xray = function (target, amount, opts) {
    if (!target) return;
    opts = opts || {};
    var minOp = opts.minOpacity !== undefined ? opts.minOpacity : 0.22;
    var active = amount > 0.01;
    var opVal = active ? (1.0 - Math.max(0, Math.min(1, amount)) * (1.0 - minOp)) : 1.0;

    target.traverse(function (node) {
      if (node.isMesh && node.material) {
        var mats = Array.isArray(node.material) ? node.material : [node.material];
        for (var i = 0; i < mats.length; i++) {
          mats[i].transparent = active;
          mats[i].opacity = opVal;
          mats[i].depthWrite = !active;
          mats[i].needsUpdate = true;
        }
      }
    });
  };

  // --------------------------------------------------------------------------
  // 7. 3D-to-2D Technical Callout Overlay (KIT.callout)
  // --------------------------------------------------------------------------
  KIT._ensureCalloutLayer = function () {
    if (KIT._calloutLayer) return KIT._calloutLayer;
    var wrap = document.createElement("div");
    wrap.id = "kit-callout-layer";
    wrap.style.cssText = "position:fixed;inset:0;pointer-events:none;z-index:25;overflow:hidden;font-family:system-ui,-apple-system,sans-serif;";
    var svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("width", "100%");
    svg.setAttribute("height", "100%");
    svg.style.cssText = "position:absolute;inset:0;";
    wrap.appendChild(svg);
    document.body.appendChild(wrap);
    KIT._calloutLayer = { wrap: wrap, svg: svg, pool: [] };
    return KIT._calloutLayer;
  };

  KIT._beginFrame = function () {
    if (!KIT._calloutLayer) return;
    var layer = KIT._calloutLayer;
    layer.svg.innerHTML = "";
    for (var i = 0; i < layer.pool.length; i++) {
      layer.pool[i].style.display = "none";
    }
    KIT._calloutIdx = 0;
  };

  KIT.callout = function (targetObj, labelText, opts) {
    if (!targetObj || !global.camera) return;
    opts = opts || {};
    var progress = opts.progress !== undefined ? Math.max(0, Math.min(1, opts.progress)) : 1.0;
    if (progress <= 0.02) return;

    var layer = KIT._ensureCalloutLayer();
    var idx = KIT._calloutIdx || 0;
    KIT._calloutIdx = idx + 1;

    var w = global.innerWidth || 1080;
    var h = global.innerHeight || 1920;

    var worldPos = new THREE.Vector3();
    targetObj.getWorldPosition(worldPos);
    var proj = worldPos.project(global.camera);

    var sx = (proj.x * 0.5 + 0.5) * w;
    var sy = (-proj.y * 0.5 + 0.5) * h;

    var dx = opts.dx !== undefined ? opts.dx : 90;
    var dy = opts.dy !== undefined ? opts.dy : -90;
    var ex = Math.max(140, Math.min(w - 140, sx + dx * progress));
    var ey = Math.max(150, Math.min(h - 480, sy + dy * progress));

    var accent = opts.color || "#FACC15";

    // Draw SVG leader line + anchor dot
    var line = document.createElementNS("http://www.w3.org/2000/svg", "line");
    line.setAttribute("x1", sx.toFixed(1));
    line.setAttribute("y1", sy.toFixed(1));
    line.setAttribute("x2", ex.toFixed(1));
    line.setAttribute("y2", ey.toFixed(1));
    line.setAttribute("stroke", accent);
    line.setAttribute("stroke-width", "3.5");
    line.setAttribute("stroke-linecap", "round");
    layer.svg.appendChild(line);

    var dot = document.createElementNS("http://www.w3.org/2000/svg", "circle");
    dot.setAttribute("cx", sx.toFixed(1));
    dot.setAttribute("cy", sy.toFixed(1));
    dot.setAttribute("r", "6");
    dot.setAttribute("fill", accent);
    layer.svg.appendChild(dot);

    // Reuse or create HTML badge
    var badge = layer.pool[idx];
    if (!badge) {
      badge = document.createElement("div");
      layer.pool[idx] = badge;
      layer.wrap.appendChild(badge);
    }
    badge.textContent = labelText;
    badge.style.cssText = [
      "position:absolute",
      "left:" + ex.toFixed(1) + "px",
      "top:" + ey.toFixed(1) + "px",
      "transform:translate(-50%,-50%) scale(" + (0.85 + 0.15 * progress).toFixed(3) + ")",
      "opacity:" + progress.toFixed(2),
      "background:rgba(15,23,42,0.92)",
      "color:#F8FAFC",
      "border:2px solid " + accent,
      "border-radius:12px",
      "padding:8px 16px",
      "font-size:26px",
      "font-weight:800",
      "letter-spacing:0.4px",
      "white-space:nowrap",
      "box-shadow:0 8px 24px rgba(0,0,0,0.45)"
    ].join(";");
  };

  // --------------------------------------------------------------------------
  // 8. Deterministic Particle Emitter (KIT.particles)
  // --------------------------------------------------------------------------
  KIT.particles = function (opts) {
    opts = opts || {};
    var count = opts.count || 60;
    var color = opts.color !== undefined ? opts.color : 0x38bdf8;
    var size = opts.size !== undefined ? opts.size : 0.055;
    var spread = opts.spread !== undefined ? opts.spread : 1.2;
    var mode = opts.mode || "seismic"; // seismic | sparks | airflow | rise

    var geom = new THREE.BufferGeometry();
    var positions = new Float32Array(count * 3);
    var seeds = new Float32Array(count);

    for (var i = 0; i < count; i++) {
      // Deterministic pseudo-random seed
      var s = Math.sin(i * 12.9898 + 78.233) * 43758.5453;
      seeds[i] = s - Math.floor(s);
    }
    geom.setAttribute("position", new THREE.BufferAttribute(positions, 3));

    var c = document.createElement("canvas");
    c.width = 32;
    c.height = 32;
    var ctx = c.getContext("2d");
    var grad = ctx.createRadialGradient(16, 16, 1, 16, 16, 15);
    grad.addColorStop(0, "rgba(255,255,255,1)");
    grad.addColorStop(1, "rgba(255,255,255,0)");
    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, 32, 32);

    var mat = new THREE.PointsMaterial({
      color: new THREE.Color(color),
      size: size,
      map: new THREE.CanvasTexture(c),
      transparent: true,
      opacity: 0.85,
      depthWrite: false,
      blending: THREE.AdditiveBlending
    });

    var points = new THREE.Points(geom, mat);
    if (opts.parent) opts.parent.add(points);

    return {
      points: points,
      update: function (t, intensity) {
        var active = intensity !== undefined ? intensity : 1.0;
        points.visible = active > 0.02;
        mat.opacity = 0.85 * Math.min(1, active);
        if (!points.visible) return;

        var pos = geom.attributes.position.array;
        for (var i = 0; i < count; i++) {
          var sd = seeds[i];
          var phase = (t * (0.6 + sd * 0.9) + sd * 10.0) % 1.0;
          var angle = sd * Math.PI * 2;
          if (mode === "seismic") {
            var r = phase * spread;
            pos[i * 3] = Math.cos(angle) * r;
            pos[i * 3 + 1] = Math.sin(phase * Math.PI) * 0.14 * active;
            pos[i * 3 + 2] = Math.sin(angle) * r;
          } else if (mode === "sparks") {
            pos[i * 3] = Math.cos(angle) * phase * spread * 0.7;
            pos[i * 3 + 1] = (phase - phase * phase) * 1.4;
            pos[i * 3 + 2] = Math.sin(angle) * phase * spread * 0.7;
          } else {
            pos[i * 3] = (sd - 0.5) * spread * 2;
            pos[i * 3 + 1] = phase * spread;
            pos[i * 3 + 2] = (Math.cos(i) * 0.5) * spread;
          }
        }
        geom.attributes.position.needsUpdate = true;
      }
    };
  };

  // --------------------------------------------------------------------------
  // 9. Stickman World-Space Attachment Helper (KIT.mountStickman)
  // --------------------------------------------------------------------------
  KIT.mountStickman = function (stickman, parentObj, offset) {
    if (!stickman || !stickman.mesh || !parentObj) return;
    offset = offset || [0, 0, 0];
    var wp = new THREE.Vector3();
    parentObj.getWorldPosition(wp);
    var wx = wp.x + (offset[0] || 0);
    var wy = wp.y + (offset[1] || 0);
    var wz = wp.z + (offset[2] || 0);
    stickman.mesh.position.set(wx, wy, wz);
    if (stickman.shadow) {
      stickman.shadow.position.set(wx, wy + 0.004, wz);
    }
  };

})(typeof window !== "undefined" ? window : this);
