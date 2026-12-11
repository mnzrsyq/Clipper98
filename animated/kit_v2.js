/* ============================================================================
   KIT v2  —  lapisan di atas buildKIT() (animated_engine_v2.py)
   Menambah: KIT.sky / glare / envFromSky, KIT.snow, KIT.director (shot list + cut),
   KIT.asset (glTF/GLB loader + auto-fit), KIT.proc.* (prop prosedural fallback),
   KIT.sign, KIT.post, billboard stickman.
   Semua satuan = meter. Arah maju mobil = +Z. Kamera default melihat ke -Z.
   ========================================================================== */
function buildKITv2(THREE, scene, root, camera, KIT, ctx) {
  var R = ctx.renderer;
  var ASSETS = ctx.assets || {};
  var TL = ctx.timeline;
  var V2 = {};
  KIT.v2 = V2;

  // ------------------------------------------------------------------ utils
  function rng(seed) {
    var s = seed >>> 0;
    return function () {
      s = (s + 0x6D2B79F5) >>> 0;
      var t = s;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }
  function clamp01(x) { return Math.max(0, Math.min(1, x)); }
  function lerp(a, b, k) { return a + (b - a) * k; }
  function sm(k) { return k * k * (3 - 2 * k); }
  // warna sRGB hex -> linear (r128 tidak melakukan ini otomatis)
  function C(hex) { return new THREE.Color(hex).convertSRGBToLinear(); }
  KIT.col = C;

  var _mats = {};
  function M(hex, rough, metal, extra) {
    var key = hex + "|" + rough + "|" + metal + "|" + (extra ? JSON.stringify(extra) : "");
    if (_mats[key]) return _mats[key];
    var o = { color: C(hex), roughness: rough === undefined ? 0.8 : rough, metalness: metal || 0 };
    if (extra) for (var k in extra) o[k] = extra[k];
    if (o.emissive !== undefined && !(o.emissive && o.emissive.isColor)) o.emissive = C(o.emissive);
    _mats[key] = new THREE.MeshStandardMaterial(o);
    return _mats[key];
  }
  function shadowize(obj, cast, recv) {
    obj.traverse(function (m) {
      if (m.isMesh) { m.castShadow = cast !== false; m.receiveShadow = recv !== false; }
    });
    return obj;
  }
  function canvasTex(w, h, draw, srgb) {
    var c = document.createElement("canvas");
    c.width = w; c.height = h;
    draw(c.getContext("2d"), w, h);
    var t = new THREE.CanvasTexture(c);
    if (srgb !== false) t.encoding = THREE.sRGBEncoding;
    t.anisotropy = 8;
    return t;
  }

  function smooth(geo) {
    geo.deleteAttribute("normal"); if (geo.attributes.uv) geo.deleteAttribute("uv");
    var g2 = THREE.BufferGeometryUtils.mergeVertices(geo, 1e-4);
    g2.computeVertexNormals();
    return g2;
  }
  KIT.smooth = smooth;

  // ------------------------------------------------------------------ SKY
  KIT.sky = function (o) {
    o = o || {};
    var sunDir = new THREE.Vector3().fromArray(o.sunDir || [0.3, 0.25, -1]).normalize();
    var uni = {
      top: { value: C(o.top || 0x3f86d8) }, mid: { value: C(o.mid || 0x9ccdf2) }, bot: { value: C(o.bottom || 0xe6f1f8) },
      sunDir: { value: sunDir }, sunCol: { value: C(o.sunColor || 0xfff0c4) },
      sunSize: { value: o.sunSize || 0.9993 }, glow: { value: o.glow === undefined ? 0.5 : o.glow },
      cloud: { value: o.clouds === undefined ? 0.45 : o.clouds }, cloudCol: { value: C(o.cloudColor || 0xffffff) },
      time: { value: 0 }
    };
    var mat = new THREE.ShaderMaterial({
      uniforms: uni, side: THREE.BackSide, depthWrite: false, fog: false,
      vertexShader: "varying vec3 vD; void main(){ vD=normalize(position); gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.0); }",
      fragmentShader: [
        "uniform vec3 top,mid,bot,sunDir,sunCol,cloudCol; uniform float sunSize,glow,cloud,time; varying vec3 vD;",
        "float hash(vec2 p){ return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453); }",
        "float noise(vec2 p){ vec2 i=floor(p),f=fract(p); f=f*f*(3.0-2.0*f); return mix(mix(hash(i),hash(i+vec2(1.,0.)),f.x),mix(hash(i+vec2(0.,1.)),hash(i+vec2(1.,1.)),f.x),f.y); }",
        "float fbm(vec2 p){ float a=.5,s=0.; for(int i=0;i<5;i++){ s+=a*noise(p); p*=2.03; a*=.5; } return s; }",
        "void main(){",
        "  vec3 d=normalize(vD); float h=d.y;",
        "  vec3 col = h>0.0 ? mix(mid, top, pow(clamp(h,0.0,1.0),0.6)) : mix(mid, bot, clamp(-h*3.0,0.0,1.0));",
        "  col = mix(col, bot, exp(-abs(h)*6.0)*0.6);",
        "  float sd=max(dot(d,normalize(sunDir)),0.0);",
        "  col += sunCol*(pow(sd,6.0)*glow*0.45 + pow(sd,48.0)*glow*0.9 + smoothstep(sunSize,1.0,sd)*3.0);",
        "  if(h>0.0){",
        "    vec2 uv = d.xz/(h+0.22)*1.15 + vec2(time*0.012,0.0);",
        "    float c = smoothstep(1.0-cloud, 1.0-cloud+0.30, fbm(uv*1.5));",
        "    float lit = 0.72+0.28*pow(sd,3.0);",
        "    col = mix(col, cloudCol*lit + sunCol*pow(sd,5.0)*0.35, c*clamp(h*5.0,0.0,1.0)*0.92);",
        "  }",
        "  gl_FragColor=vec4(col,1.0);",
        "  gl_FragColor = linearToOutputTexel(gl_FragColor);",
        "}"
      ].join("\n")
    });
    var dome = new THREE.Mesh(new THREE.SphereGeometry(300, 40, 20), mat);
    dome.renderOrder = -1000;
    dome.frustumCulled = false;
    scene.add(dome);
    scene.background = null;
    var sky = {
      mesh: dome, uniforms: uni, sunDir: sunDir,
      setSun: function (dir) { sunDir.fromArray(dir).normalize(); uni.sunDir.value.copy(sunDir); },
      set: function (k, v) { if (uni[k]) { if (uni[k].value.isColor) uni[k].value.copy(C(v)); else uni[k].value = v; } },
      fogColor: function () { return uni.bot.value.clone(); }
    };
    V2.sky = sky;
    if (o.fog !== false) {
      scene.fog = new THREE.FogExp2(uni.bot.value.getHex(), o.fogDensity === undefined ? 0.012 : o.fogDensity);
      // fog di r128 dihitung pada ruang linear yang sama dengan warna material; cukup cocokkan dengan warna horizon
    }
    return sky;
  };

  KIT.fog = function (hex, density) {
    if (!scene.fog) scene.fog = new THREE.FogExp2(0xffffff, density || 0.01);
    scene.fog.color.copy(C(hex));
    if (density !== undefined) scene.fog.density = density;
    if (V2.sky) V2.sky.uniforms.bot.value.copy(scene.fog.color);
  };

  // IBL dari sky procedural -> reflection cat mobil, kaca, salju
  KIT.envFromSky = function (intensity) {
    if (!V2.sky) return;
    var pm = new THREE.PMREMGenerator(R);
    var s2 = new THREE.Scene();
    var d2 = new THREE.Mesh(V2.sky.mesh.geometry, V2.sky.mesh.material);
    s2.add(d2);
    var rt = pm.fromScene(s2, 0, 0.1, 1000);
    scene.environment = rt.texture;
    pm.dispose();
    V2.envIntensity = intensity === undefined ? 1.0 : intensity;
  };

  // lens glare matahari rendah (sprite additive, di-occlude oleh objek dekat)
  KIT.glare = function (o) {
    o = o || {};
    var tex = canvasTex(256, 256, function (g, w, h) {
      var gr = g.createRadialGradient(w / 2, h / 2, 0, w / 2, h / 2, w / 2);
      gr.addColorStop(0, "rgba(255,255,255,1)"); gr.addColorStop(0.12, "rgba(255,240,200,0.85)");
      gr.addColorStop(0.4, "rgba(255,210,140,0.22)"); gr.addColorStop(1, "rgba(255,200,120,0)");
      g.fillStyle = gr; g.fillRect(0, 0, w, h);
    }, false);
    var mat = new THREE.SpriteMaterial({ map: tex, blending: THREE.AdditiveBlending, transparent: true, depthWrite: false, fog: false, opacity: 0 });
    var spr = new THREE.Sprite(mat);
    spr.renderOrder = -900;
    scene.add(spr);
    var ghosts = [];
    for (var i = 0; i < 4; i++) {
      var gm = new THREE.SpriteMaterial({ map: tex, blending: THREE.AdditiveBlending, transparent: true, depthWrite: false, fog: false, opacity: 0, color: [0xffcc88, 0x88ccff, 0xffaa66, 0xaaffcc][i] });
      var gs = new THREE.Sprite(gm); gs.renderOrder = -899; scene.add(gs); ghosts.push(gs);
    }
    var g = {
      size: o.size || 90, strength: o.strength === undefined ? 1 : o.strength, enabled: true,
      update: function () {
        var sd = V2.sky ? V2.sky.sunDir : new THREE.Vector3(0, 0.2, -1);
        var fwd = new THREE.Vector3(); camera.getWorldDirection(fwd);
        var facing = clamp01((fwd.dot(sd) - 0.72) / 0.28);
        var vis = g.enabled ? sm(facing) * g.strength : 0;
        spr.position.copy(camera.position).addScaledVector(sd, 250);
        spr.scale.setScalar(g.size * (1 + facing * 1.6));
        mat.opacity = vis;
        // ghost mengikuti garis sun -> pusat layar
        var sp = spr.position.clone().project(camera);
        for (var i = 0; i < ghosts.length; i++) {
          var k = -0.35 - i * 0.45;
          var nd = new THREE.Vector3(sp.x * k, sp.y * k, 0.995).unproject(camera);
          ghosts[i].position.copy(nd);
          ghosts[i].scale.setScalar((12 + i * 9) * (1 + facing));
          ghosts[i].material.opacity = vis * 0.10;
        }
      }
    };
    V2.glare = g;
    return g;
  };

  // ------------------------------------------------------------------ SNOW
  KIT.snow = function (o) {
    o = o || {};
    var N = o.count || 3200, size = o.box || [26, 14, 26];
    var r = rng(o.seed || 7);
    var base = new Float32Array(N * 3), pos = new Float32Array(N * 3), ph = new Float32Array(N);
    for (var i = 0; i < N; i++) {
      base[i * 3] = r() * size[0]; base[i * 3 + 1] = r() * size[1]; base[i * 3 + 2] = r() * size[2];
      ph[i] = r() * 6.283;
    }
    var geo = new THREE.BufferGeometry();
    geo.setAttribute("position", new THREE.BufferAttribute(pos, 3));
    var tex = canvasTex(64, 64, function (g, w, h) {
      var gr = g.createRadialGradient(32, 32, 0, 32, 32, 32);
      gr.addColorStop(0, "rgba(255,255,255,1)"); gr.addColorStop(0.45, "rgba(255,255,255,0.85)"); gr.addColorStop(1, "rgba(255,255,255,0)");
      g.fillStyle = gr; g.fillRect(0, 0, w, h);
    }, false);
    var mat = new THREE.PointsMaterial({ map: tex, size: o.size || 0.09, sizeAttenuation: true, transparent: true, depthWrite: false, opacity: o.opacity || 0.9, fog: false, color: 0xffffff });
    var pts = new THREE.Points(geo, mat);
    pts.frustumCulled = false;
    scene.add(pts);
    var api = {
      speed: o.speed || 1.2, wind: o.wind === undefined ? 0.6 : o.wind, enabled: true, points: pts,
      update: function (t) {
        pts.visible = api.enabled;
        if (!api.enabled) return;
        var cx = camera.position.x, cy = camera.position.y, cz = camera.position.z;
        var fwd = new THREE.Vector3(); camera.getWorldDirection(fwd);
        // pusatkan kotak sedikit di depan kamera
        var ox = cx + fwd.x * size[0] * 0.3, oy = cy + fwd.y * size[1] * 0.2, oz = cz + fwd.z * size[2] * 0.3;
        for (var i = 0; i < N; i++) {
          var x = base[i * 3] + Math.sin(t * 0.7 + ph[i]) * 0.35 + t * api.wind;
          var y = base[i * 3 + 1] - t * api.speed * (0.7 + 0.6 * ((i % 7) / 7));
          var z = base[i * 3 + 2] + Math.cos(t * 0.5 + ph[i]) * 0.25;
          x = ((x - (ox - size[0] / 2)) % size[0] + size[0]) % size[0] + (ox - size[0] / 2);
          y = ((y - (oy - size[1] / 2)) % size[1] + size[1]) % size[1] + (oy - size[1] / 2);
          z = ((z - (oz - size[2] / 2)) % size[2] + size[2]) % size[2] + (oz - size[2] / 2);
          pos[i * 3] = x; pos[i * 3 + 1] = y; pos[i * 3 + 2] = z;
        }
        geo.attributes.position.needsUpdate = true;
      }
    };
    V2.snow = api;
    return api;
  };

  // ------------------------------------------------------------------ DIRECTOR (shot list + cut)
  // shots: [{beat:0, at:0, pos:[x,y,z], look:[x,y,z], fov:40,
  //          move:{pos:[dx,dy,dz], look:[dx,dy,dz]}, orbit:{c:[x,y,z], r:6, a0:-30, a1:20, h:1.5},
  //          shake:0.02, punch:5}]
  KIT.director = function (shots) {
    var list = shots.map(function (s) {
      var b = TL.beats[Math.min(s.beat || 0, TL.beats.length - 1)];
      var c = {}; for (var k in s) c[k] = s[k];
      c.t0 = b.start + (s.at || 0);
      return c;
    }).sort(function (a, b) { return a.t0 - b.t0; });
    var total = TL.total_duration;
    var v = new THREE.Vector3(), lk = new THREE.Vector3();
    return {
      shots: list,
      update: function (t) {
        var idx = 0;
        for (var i = 0; i < list.length; i++) if (t >= list[i].t0 - 1e-4) idx = i;
        var s = list[idx];
        var t1 = (idx + 1 < list.length) ? list[idx + 1].t0 : total;
        var dur = Math.max(0.2, t1 - s.t0);
        var k = clamp01((t - s.t0) / dur), e = sm(k);
        if (s.orbit) {
          var a = (lerp(s.orbit.a0, s.orbit.a1, e)) * Math.PI / 180, c = s.orbit.c;
          v.set(c[0] + Math.sin(a) * s.orbit.r, c[1] + (s.orbit.h || 1.5), c[2] + Math.cos(a) * s.orbit.r);
          lk.set(c[0], c[1] + (s.orbit.lh || 0), c[2]);
        } else {
          var mp = (s.move && s.move.pos) || [0, 0, 0], ml = (s.move && s.move.look) || [0, 0, 0];
          v.set(s.pos[0] + mp[0] * e, s.pos[1] + mp[1] * e, s.pos[2] + mp[2] * e);
          lk.set(s.look[0] + ml[0] * e, s.look[1] + ml[1] * e, s.look[2] + ml[2] * e);
        }
        var sh = s.shake === undefined ? 0.012 : s.shake;
        v.x += Math.sin(t * 1.9 + idx) * sh; v.y += Math.cos(t * 2.3 + idx * 2) * sh * 0.7;
        camera.position.copy(v);
        camera.lookAt(lk);
        var fov = (s.fov || 45) + (s.punch || 0) * Math.exp(-(t - s.t0) * 8.0);
        if (Math.abs(camera.fov - fov) > 1e-3) { camera.fov = fov; camera.updateProjectionMatrix(); }
        return { shot: idx, k: k };
      }
    };
  };

  // ------------------------------------------------------------------ ASSET (glTF/GLB)
  // KIT.asset("sedan", {height:1.5|length:4.2|width:..., y:0, ground:true, castShadow:true}, fallbackFn)
  function findAsset(name) {
    var n = String(name).toLowerCase();
    if (ASSETS[n]) return ASSETS[n];
    for (var k in ASSETS) if (k.indexOf(n) >= 0) return ASSETS[k];
    return null;
  }
  KIT.hasAsset = function (name) { return !!findAsset(name); };
  KIT.asset = function (name, o, fallback) {
    o = o || {};
    var src = findAsset(name);
    if (!src) {
      if (fallback) return fallback();
      console.warn("[KIT.asset] tidak ditemukan: " + name);
      return null;
    }
    var inst = (THREE.SkeletonUtils && THREE.SkeletonUtils.clone) ? THREE.SkeletonUtils.clone(src) : src.clone(true);
    var wrap = new THREE.Group();
    wrap.add(inst);
    var box = new THREE.Box3().setFromObject(inst);
    var size = new THREE.Vector3(); box.getSize(size);
    var s = 1;
    if (o.height) s = o.height / Math.max(size.y, 1e-6);
    else if (o.length) s = o.length / Math.max(size.z, 1e-6);
    else if (o.width) s = o.width / Math.max(size.x, 1e-6);
    else if (o.scale) s = o.scale;
    inst.scale.multiplyScalar(s);
    box.setFromObject(inst);
    var center = new THREE.Vector3(); box.getCenter(center);
    inst.position.x -= center.x; inst.position.z -= center.z;
    inst.position.y -= box.min.y;
    if (o.rotY) wrap.rotation.y = o.rotY;
    shadowize(wrap, o.castShadow !== false, o.receiveShadow !== false);
    wrap.traverse(function (m) {
      if (m.isMesh && m.material) {
        var ms = Array.isArray(m.material) ? m.material : [m.material];
        ms.forEach(function (mm) { if (mm.map) mm.map.anisotropy = 8; if (o.envMapIntensity !== undefined) mm.envMapIntensity = o.envMapIntensity; });
      }
    });
    wrap.userData.assetName = name;
    return wrap;
  };
  // ubah warna material berdasarkan nama material (mis. cat mobil Kenney: "paint"/"body")
  KIT.paint = function (obj, hex, nameRegex) {
    var re = nameRegex || /paint|body|car|main|colormap/i;
    obj.traverse(function (m) {
      if (!m.isMesh) return;
      var ms = Array.isArray(m.material) ? m.material : [m.material];
      var out = ms.map(function (mm) {
        if (re.test(mm.name || "")) { var c = mm.clone(); c.map = mm.map; c.color.copy(C(hex)); return c; }
        return mm;
      });
      m.material = Array.isArray(m.material) ? out : out[0];
    });
    return obj;
  };

  // ------------------------------------------------------------------ SIGN
  KIT.sign = function (o) {
    o = o || {};
    var kind = o.kind || "marquee";
    var lines = o.lines || [o.text || "SIGN"];
    var W = o.w || 1.6, H = o.h || 1.2;
    var grp = new THREE.Group();
    var bulbs = [];
    if (kind === "round") {
      var tex = canvasTex(512, 512, function (g, w, h) {
        g.fillStyle = "#1457b8"; g.beginPath(); g.arc(256, 256, 250, 0, 6.283); g.fill();
        g.strokeStyle = "#ffffff"; g.lineWidth = 22; g.beginPath(); g.arc(256, 256, 226, 0, 6.283); g.stroke();
        // ikon lampu depan (headlamp)
        g.fillStyle = "#ffffff";
        g.beginPath(); g.ellipse(210, 256, 78, 96, 0, 0, 6.283); g.fill();
        g.fillStyle = "#1457b8"; g.beginPath(); g.ellipse(222, 256, 56, 74, 0, 0, 6.283); g.fill();
        g.fillStyle = "#ffffff"; g.beginPath(); g.ellipse(214, 256, 38, 54, 0, 0, 6.283); g.fill();
        g.strokeStyle = "#ffffff"; g.lineWidth = 16; g.lineCap = "round";
        for (var i = -2; i <= 2; i++) { g.beginPath(); g.moveTo(318, 256 + i * 46); g.lineTo(410, 256 + i * 52); g.stroke(); }
      });
      var face = new THREE.Mesh(new THREE.CircleGeometry(W / 2, 48), new THREE.MeshStandardMaterial({ map: tex, roughness: 0.45, emissive: 0xffffff, emissiveMap: tex, emissiveIntensity: 0.18 }));
      face.position.set(0, 2.6, 0.03);
      var back = new THREE.Mesh(new THREE.CylinderGeometry(W / 2, W / 2, 0.05, 48), M(0x9aa4ad, 0.5, 0.6));
      back.rotation.x = Math.PI / 2; back.position.set(0, 2.6, 0);
      var pole = new THREE.Mesh(new THREE.CylinderGeometry(0.035, 0.035, 2.6, 12), M(0x9aa4ad, 0.4, 0.7));
      pole.position.y = 1.3;
      grp.add(face, back, pole);
    } else {
      var tex2 = canvasTex(1024, Math.round(1024 * H / W), function (g, w, h) {
        g.fillStyle = o.bg || "#b3121b"; g.fillRect(0, 0, w, h);
        g.strokeStyle = "#ffe9a8"; g.lineWidth = 14; g.strokeRect(22, 22, w - 44, h - 44);
        g.fillStyle = "#fff6dc"; g.textAlign = "center"; g.textBaseline = "middle";
        var n = lines.length, lh = (h - 120) / n;
        for (var i = 0; i < n; i++) {
          var sz = Math.min(lh * 0.8, 150);
          g.font = "900 " + sz + "px 'Arial Black','Arial Rounded MT Bold',Impact,sans-serif";
          var txt = lines[i];
          while (g.measureText(txt).width > w - 150 && sz > 20) { sz -= 4; g.font = "900 " + sz + "px 'Arial Black',Impact,sans-serif"; }
          g.lineWidth = 10; g.strokeStyle = "rgba(0,0,0,0.35)"; g.strokeText(txt, w / 2, 60 + lh * (i + 0.5));
          g.fillText(txt, w / 2, 60 + lh * (i + 0.5));
        }
      });
      var board = new THREE.Mesh(new THREE.RoundedBoxGeometry(W, H, 0.12, 3, 0.05),
        [M(0x2b2b30, 0.6, 0.2), M(0x2b2b30, 0.6, 0.2), M(0x2b2b30, 0.6, 0.2), M(0x2b2b30, 0.6, 0.2),
         new THREE.MeshStandardMaterial({ map: tex2, roughness: 0.5, emissive: 0xffffff, emissiveMap: tex2, emissiveIntensity: 0.25 }),
         M(0x2b2b30, 0.6, 0.2)]);
      board.position.set(0, 2.2 + H / 2, 0);
      grp.add(board);
      var nb = o.bulbs === undefined ? 22 : o.bulbs;
      var bm = new THREE.SphereGeometry(0.04, 8, 8);
      for (var b = 0; b < nb; b++) {
        var p = b / nb, per = 2 * (W + H), d = p * per, bx, by;
        if (d < W) { bx = -W / 2 + d; by = H / 2; } else if (d < W + H) { bx = W / 2; by = H / 2 - (d - W); }
        else if (d < 2 * W + H) { bx = W / 2 - (d - W - H); by = -H / 2; } else { bx = -W / 2; by = -H / 2 + (d - 2 * W - H); }
        var bulb = new THREE.Mesh(bm, new THREE.MeshBasicMaterial({ color: 0xfff1a8 }));
        bulb.position.set(bx * 0.97, 2.2 + H / 2 + by * 0.95, 0.09);
        grp.add(bulb); bulbs.push(bulb);
      }
      var pole2 = new THREE.Mesh(new THREE.CylinderGeometry(0.05, 0.05, 2.4, 12), M(0x2b2b30, 0.6, 0.3));
      pole2.position.y = 1.2; grp.add(pole2);
    }
    shadowize(grp, true, false);
    var api = {
      group: grp,
      blink: function (t) { for (var i = 0; i < bulbs.length; i++) bulbs[i].visible = (Math.floor(t * 4) + i) % 2 === 0 || o.blink === false; }
    };
    V2.signs = V2.signs || []; V2.signs.push(api);
    return api;
  };

  // ------------------------------------------------------------------ PROCEDURAL PROPS (fallback kalau glTF belum ada)
  var P = {};
  KIT.proc = P;
  var _g = {};
  function cached(key, fn) { return _g[key] || (_g[key] = fn()); }

  // lampu glow additive (beam / halo)
  function beamMesh(len, r1, r2, colorHex, intensity) {
    var geo = new THREE.CylinderGeometry(r1, r2, len, 24, 1, true);
    geo.translate(0, len / 2, 0); geo.rotateX(Math.PI / 2);   // sumbu +Z, ujung sempit di z=0
    var mat = new THREE.ShaderMaterial({
      transparent: true, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide, fog: false,
      uniforms: { col: { value: C(colorHex || 0xfff2c8) }, k: { value: intensity === undefined ? 1 : intensity }, len: { value: len } },
      vertexShader: "varying vec3 vN; varying vec3 vV; varying float vT; varying float vDist; uniform float len; void main(){ vN=normalize(normalMatrix*normal); vec4 mv=modelViewMatrix*vec4(position,1.0); vV=normalize(-mv.xyz); vDist=length(mv.xyz); vT=position.z/len; gl_Position=projectionMatrix*mv; }",
      fragmentShader: "uniform vec3 col; uniform float k; varying vec3 vN; varying vec3 vV; varying float vT; varying float vDist; void main(){ float f=pow(abs(dot(normalize(vN),normalize(vV))),1.6); float a=f*pow(clamp(1.0-vT,0.0,1.0),1.4)*0.5*k*smoothstep(1.5,5.5,vDist); gl_FragColor=vec4(col*a,a); }"
    });
    var m = new THREE.Mesh(geo, mat); m.renderOrder = 5; return m;
  }
  P.beamMesh = beamMesh;

  P.car = function (o) {
    o = o || {};
    var L = o.length || 4.3, W = o.width || 1.8;
    var paint = new THREE.MeshPhysicalMaterial({ color: C(o.color || 0x9aa3ad), metalness: 0.55, roughness: 0.32, clearcoat: 0.8, clearcoatRoughness: 0.12 });
    var glass = new THREE.MeshStandardMaterial({ color: C(0x0c1a26), metalness: 0.85, roughness: 0.08 });
    var g = new THREE.Group();
    var inner = new THREE.Group(); g.add(inner);
    // siluet samping (x = panjang, y = tinggi) lalu di-extrude sebagai lebar
    var hl = L / 2, yb = 0.30, yw = 0.86, yr = 1.46;
    var s = new THREE.Shape();
    s.moveTo(-hl, yb + 0.05);
    s.lineTo(-hl, yw - 0.06); s.quadraticCurveTo(-hl, yw + 0.02, -hl + 0.28, yw + 0.05);
    s.lineTo(-L * 0.27, yw + 0.07);
    s.bezierCurveTo(-L * 0.23, yr - 0.1, -L * 0.18, yr, -L * 0.06, yr);
    s.lineTo(L * 0.07, yr);
    s.bezierCurveTo(L * 0.17, yr, L * 0.22, yw + 0.22, L * 0.30, yw + 0.06);
    s.lineTo(hl - 0.55, yw + 0.02);
    s.quadraticCurveTo(hl - 0.08, yw, hl, yw - 0.18);
    s.lineTo(hl, yb + 0.05);
    s.quadraticCurveTo(hl, yb, hl - 0.12, yb);
    s.lineTo(-hl + 0.12, yb);
    s.quadraticCurveTo(-hl, yb, -hl, yb + 0.05);
    var bw = W - 0.16;
    var bodyGeo = new THREE.ExtrudeGeometry(s, { depth: bw, bevelEnabled: true, bevelThickness: 0.1, bevelSize: 0.08, bevelSegments: 4, curveSegments: 18 });
    bodyGeo.translate(0, 0, -bw / 2);
    bodyGeo = smooth(bodyGeo);
    var body = new THREE.Mesh(bodyGeo, paint);
    // rotasi: panjang -> sumbu Z (depan = +Z)
    inner.add(body); inner.rotation.y = -Math.PI / 2;
    // kaca (greenhouse) sedikit lebih lebar dari bodi
    var gs = new THREE.Shape();
    gs.moveTo(-L * 0.255, yw + 0.1);
    gs.bezierCurveTo(-L * 0.215, yr - 0.14, -L * 0.17, yr - 0.07, -L * 0.06, yr - 0.07);
    gs.lineTo(L * 0.07, yr - 0.07);
    gs.bezierCurveTo(L * 0.155, yr - 0.07, L * 0.205, yw + 0.24, L * 0.275, yw + 0.1);
    gs.lineTo(-L * 0.255, yw + 0.1);
    var gGeo = new THREE.ExtrudeGeometry(gs, { depth: bw + 0.07, bevelEnabled: false });
    gGeo.translate(0, 0, -(bw + 0.07) / 2);
    inner.add(new THREE.Mesh(gGeo, glass));
    // atap (agar kaca tidak tampak "terbuka" dari atas)
    // roda
    var wheels = [];
    var tire = new THREE.CylinderGeometry(0.36, 0.36, 0.26, 28); tire.rotateZ(Math.PI / 2);
    var rim = new THREE.CylinderGeometry(0.23, 0.23, 0.275, 20); rim.rotateZ(Math.PI / 2);
    var hub = new THREE.CylinderGeometry(0.07, 0.07, 0.29, 12); hub.rotateZ(Math.PI / 2);
    var wpos = [[-1, 1.28], [1, 1.28], [-1, -1.22], [1, -1.22]];
    wpos.forEach(function (wp) {
      var wg = new THREE.Group();
      wg.add(new THREE.Mesh(tire, M(0x15171a, 0.9, 0)));
      wg.add(new THREE.Mesh(rim, M(0xc9d0d6, 0.25, 0.85)));
      wg.add(new THREE.Mesh(hub, M(0x555b61, 0.4, 0.8)));
      wg.position.set(wp[0] * (W / 2 - 0.1), 0.36, wp[1] > 0 ? L * 0.30 : -L * 0.29);
      g.add(wg); wheels.push(wg);
      var arch = new THREE.Mesh(new THREE.CylinderGeometry(0.42, 0.42, 0.04, 24), M(0x050607, 1, 0));
      arch.rotation.z = Math.PI / 2; arch.position.set(wp[0] * (W / 2 - 0.075), 0.38, wg.position.z); g.add(arch);
    });
    var lights = P.carLights(g, L, W, { proc: true });
    var api = {
      group: g, wheels: wheels, paint: paint, length: L, width: W,
      setLights: lights.setLights,
      spin: function (t, speed) { wheels.forEach(function (w) { w.children.forEach(function (c) { c.rotation.x = -t * (speed || 6); }); }); }
    };
    shadowize(g, true, true);
    api.setLights(false);
    return api;
  };

  // lampu mobil generik (bisa ditempel ke mobil glTF juga): halo additive + beam volumetrik + spot cahaya nyata
  var _halo = null;
  P.carLights = function (g, L, W, o) {
    o = o || {};
    var hy = o.headY || 0.72, hx = o.headX || (W / 2 - 0.34), z = L / 2 + (o.proc ? 0.1 : 0);
    var hlMat = null, hlMatR = null, tlMat = null;
    if (o.proc) {
      hlMat = new THREE.MeshStandardMaterial({ color: C(0xdde6ee), emissive: C(0xfff2c0), emissiveIntensity: 0.0, roughness: 0.15, metalness: 0.2 });
      hlMatR = hlMat.clone();
      var hGeo = new THREE.RoundedBoxGeometry(0.42, 0.14, 0.1, 3, 0.04);
      var headL = new THREE.Mesh(hGeo, hlMat), headR = new THREE.Mesh(hGeo, hlMatR);
      headL.position.set(-hx, hy + 0.02, z - 0.02); headR.position.set(hx, hy + 0.02, z - 0.02);
      g.add(headL, headR);
      tlMat = new THREE.MeshStandardMaterial({ color: C(0x7a0a10), emissive: C(0xff1a1a), emissiveIntensity: 0.15, roughness: 0.3 });
      var tGeo = new THREE.RoundedBoxGeometry(0.36, 0.11, 0.08, 3, 0.03);
      var tl1 = new THREE.Mesh(tGeo, tlMat), tl2 = new THREE.Mesh(tGeo, tlMat);
      tl1.position.set(-W / 2 + 0.3, 0.84, -L / 2 - 0.08); tl2.position.set(W / 2 - 0.3, 0.84, -L / 2 - 0.08);
      g.add(tl1, tl2);
      var grill = new THREE.Mesh(new THREE.RoundedBoxGeometry(0.7, 0.16, 0.06, 2, 0.02), M(0x101214, 0.6, 0.3));
      grill.position.set(0, 0.7, z - 0.01); g.add(grill);
      var plate = new THREE.Mesh(new THREE.BoxGeometry(0.4, 0.12, 0.02), M(0xf2f2e8, 0.6, 0));
      plate.position.set(0, 0.5, z + 0.03); g.add(plate);
    }
    if (!_halo) _halo = canvasTex(128, 128, function (c, w, h) {
      var gr = c.createRadialGradient(64, 64, 0, 64, 64, 64);
      gr.addColorStop(0, "rgba(255,255,255,1)"); gr.addColorStop(0.18, "rgba(255,244,210,0.8)");
      gr.addColorStop(0.5, "rgba(255,230,170,0.18)"); gr.addColorStop(1, "rgba(255,220,150,0)");
      c.fillStyle = gr; c.fillRect(0, 0, w, h);
    }, false);
    function mkHalo() {
      var sp = new THREE.Sprite(new THREE.SpriteMaterial({ map: _halo, blending: THREE.AdditiveBlending, transparent: true, depthWrite: false, fog: false, opacity: 0 }));
      sp.renderOrder = 6; sp.userData.base = 0; (V2.halos = V2.halos || []).push(sp); return sp;
    }
    var haloL = mkHalo(), haloR = mkHalo();
    haloL.position.set(-hx, hy, z + 0.08); haloR.position.set(hx, hy, z + 0.08);
    g.add(haloL, haloR);
    var beamL = beamMesh(10, 0.12, 1.35, 0xfff0c0, 1), beamR = beamMesh(10, 0.12, 1.35, 0xfff0c0, 1);
    beamL.position.set(-hx, hy, z); beamR.position.set(hx, hy, z);
    beamL.rotation.x = 0.03; beamR.rotation.x = 0.03;
    g.add(beamL, beamR);
    var sL = new THREE.SpotLight(0xfff0cc, 0, 28, 0.5, 0.85, 1.3), sR = new THREE.SpotLight(0xfff0cc, 0, 28, 0.5, 0.85, 1.3);
    sL.position.set(-hx, hy, z); sR.position.set(hx, hy, z);
    sL.target.position.set(-hx, 0.2, z + 10); sR.target.position.set(hx, 0.2, z + 10);
    g.add(sL, sR, sL.target, sR.target);
    return {
      setLights: function (on, k) {
        k = on ? (k === undefined ? 1 : k) : 0;
        if (hlMat) {
          hlMat.emissiveIntensity = hlMatR.emissiveIntensity = 3.2 * k;
          tlMat.emissiveIntensity = 0.15 + 0.9 * k;
          hlMat.color.copy(C(on ? 0xffffff : 0x8c96a0)); hlMatR.color.copy(hlMat.color);
        }
        haloL.userData.base = haloR.userData.base = 0.9 * k;
        haloL.scale.setScalar(0.9); haloR.scale.setScalar(0.9);
        sL.intensity = sR.intensity = 20 * k;
        beamL.visible = beamR.visible = k > 0.01;
        beamL.material.uniforms.k.value = beamR.material.uniforms.k.value = k * (o.beam === undefined ? 1 : o.beam);
      }
    };
  };
  // pasang lampu ke mobil glTF (asumsi depan = +Z; pakai rotY di KIT.asset kalau terbalik)
  KIT.carize = function (obj, o) {
    o = o || {};
    var box = new THREE.Box3().setFromObject(obj), sz = new THREE.Vector3(); box.getSize(sz);
    var L = o.length || sz.z, W = o.width || sz.x;
    var l = P.carLights(obj, L, W, { headY: o.headY || sz.y * 0.36, headX: o.headX || W / 2 - 0.32, beam: o.beam });
    l.length = L; l.width = W; l.group = obj;
    l.spin = function () {};
    return l;
  };

  P.pine = function (o) {
    o = o || {};
    var h = o.height || 5, r = rng(o.seed || 1);
    var g = new THREE.Group();
    var trunk = new THREE.Mesh(cached("trunk", function () { return new THREE.CylinderGeometry(0.12, 0.2, 1, 8); }), M(0x4a3426, 0.95, 0));
    trunk.scale.set(1, h * 0.28, 1); trunk.position.y = h * 0.14; g.add(trunk);
    var layers = 5;
    for (var i = 0; i < layers; i++) {
      var f = i / (layers - 1);
      var rad = lerp(h * 0.30, h * 0.08, f) * (0.92 + r() * 0.16);
      var lh = h * 0.30;
      var y = h * 0.22 + f * h * 0.62;
      var cg = cached("cone" + i + "_" + h, function () { return new THREE.ConeGeometry(rad, lh, 9, 1); });
      var cone = new THREE.Mesh(cg, M(o.leaf || 0x1f4a3a, 0.9, 0, { flatShading: true }));
      cone.position.y = y + lh / 2 - 0.1; cone.rotation.y = r() * 6.28; g.add(cone);
      var sg = cached("snow" + i + "_" + h, function () { return new THREE.ConeGeometry(rad * 0.82, lh * 0.62, 9, 1); });
      var cap = new THREE.Mesh(sg, M(0xe6eef4, 0.85, 0, { flatShading: true }));
      cap.position.y = y + lh * 0.62 + 0.06; cap.rotation.y = cone.rotation.y; g.add(cap);
    }
    shadowize(g, true, true);
    return g;
  };

  P.house = function (o) {
    o = o || {};
    var w = o.w || 5, d = o.d || 4.2, h = o.h || 3.0, wall = o.color || 0xb3412f;
    var g = new THREE.Group();
    var body = new THREE.Mesh(new THREE.RoundedBoxGeometry(w, h, d, 2, 0.04), M(wall, 0.85, 0));
    body.position.y = h / 2; g.add(body);
    // atap pelana
    var rs = new THREE.Shape(); rs.moveTo(-d / 2 - 0.35, 0); rs.lineTo(0, 1.55); rs.lineTo(d / 2 + 0.35, 0); rs.lineTo(-d / 2 - 0.35, 0);
    var roofGeo = new THREE.ExtrudeGeometry(rs, { depth: w + 0.7, bevelEnabled: false });
    roofGeo.translate(0, 0, -(w + 0.7) / 2); roofGeo.rotateY(Math.PI / 2);
    var roof = new THREE.Mesh(roofGeo, M(0x2e2f36, 0.8, 0.1)); roof.position.y = h; g.add(roof);
    var ss = new THREE.Shape(); ss.moveTo(-d / 2 - 0.4, 0.04); ss.lineTo(0, 1.62); ss.lineTo(d / 2 + 0.4, 0.04); ss.lineTo(d / 2 + 0.3, 0.0); ss.lineTo(0, 1.46); ss.lineTo(-d / 2 - 0.3, 0.0);
    var snowGeo = new THREE.ExtrudeGeometry(ss, { depth: w + 0.8, bevelEnabled: true, bevelSize: 0.06, bevelThickness: 0.05, bevelSegments: 2 });
    snowGeo.translate(0, 0, -(w + 0.8) / 2); snowGeo.rotateY(Math.PI / 2);
    var snow = new THREE.Mesh(snowGeo, M(0xe8f0f5, 0.9, 0)); snow.position.y = h + 0.05; g.add(snow);
    // jendela hangat + pintu (menghadap +Z)
    var winMat = new THREE.MeshStandardMaterial({ color: C(0x2a2f36), emissive: C(0xffc766), emissiveIntensity: o.lit === false ? 0.0 : 1.6, roughness: 0.3 });
    var wGeo = new THREE.BoxGeometry(0.9, 1.0, 0.08);
    [-w * 0.3, w * 0.3].forEach(function (x) {
      var wm = new THREE.Mesh(wGeo, winMat); wm.position.set(x, h * 0.58, d / 2 + 0.02); g.add(wm);
      var fr = new THREE.Mesh(new THREE.BoxGeometry(1.06, 1.16, 0.06), M(0xf3efe6, 0.7, 0)); fr.position.set(x, h * 0.58, d / 2 + 0.0); g.add(fr);
    });
    var door = new THREE.Mesh(new THREE.BoxGeometry(0.95, 1.9, 0.08), M(0x23323f, 0.7, 0)); door.position.set(0, 0.95, d / 2 + 0.03); g.add(door);
    var chim = new THREE.Mesh(new THREE.BoxGeometry(0.5, 1.2, 0.5), M(0x6b2f25, 0.9, 0)); chim.position.set(w * 0.28, h + 1.4, -d * 0.1); g.add(chim);
    var chs = new THREE.Mesh(new THREE.BoxGeometry(0.58, 0.14, 0.58), M(0xe8f0f5, 0.9, 0)); chs.position.set(w * 0.28, h + 2.04, -d * 0.1); g.add(chs);
    shadowize(g, true, true);
    return g;
  };

  P.lamp = function (o) {
    o = o || {};
    var g = new THREE.Group(), h = o.height || 5.2;
    var pole = new THREE.Mesh(new THREE.CylinderGeometry(0.05, 0.07, h, 10), M(0x2f3439, 0.5, 0.6)); pole.position.y = h / 2; g.add(pole);
    var arm = new THREE.Mesh(new THREE.BoxGeometry(1.1, 0.06, 0.06), M(0x2f3439, 0.5, 0.6)); arm.position.set(0.5, h - 0.05, 0); g.add(arm);
    var head = new THREE.Mesh(new THREE.RoundedBoxGeometry(0.5, 0.12, 0.22, 2, 0.04), M(0x20242a, 0.5, 0.5)); head.position.set(1.0, h - 0.1, 0); g.add(head);
    var bulb = new THREE.Mesh(new THREE.BoxGeometry(0.4, 0.03, 0.16), new THREE.MeshBasicMaterial({ color: C(0xfff0c0).multiplyScalar(o.on === false ? 0.2 : 2.5) })); bulb.position.set(1.0, h - 0.17, 0); g.add(bulb);
    shadowize(g, true, false);
    return g;
  };

  P.snowbank = function (len, o) {
    o = o || {};
    var r = rng(o.seed || 3), g = new THREE.Group();
    var geo = cached("sphere12", function () { return new THREE.SphereGeometry(1, 14, 10); });
    var n = Math.ceil(len / 1.6);
    for (var i = 0; i < n; i++) {
      var m = new THREE.Mesh(geo, M(0xe4edf4, 0.92, 0));
      m.scale.set(0.9 + r() * 0.8, 0.35 + r() * 0.25, 1.1 + r() * 0.7);
      m.position.set((r() - 0.5) * 0.6, 0.05, -len / 2 + i * 1.6);
      g.add(m);
    }
    shadowize(g, false, true);
    return g;
  };

  // jalan salju: aspal + garis tengah putus + tepi slush; panjang sepanjang Z
  P.road = function (o) {
    o = o || {};
    var len = o.length || 200, w = o.width || 7.2;
    var tex = canvasTex(512, 1024, function (g, W, H) {
      g.fillStyle = "#3b4047"; g.fillRect(0, 0, W, H);
      var r = rng(11);
      for (var i = 0; i < 9000; i++) { var v = 50 + r() * 40; g.fillStyle = "rgba(" + v + "," + v + "," + (v + 6) + ",0.55)"; g.fillRect(r() * W, r() * H, 2, 2); }
      // jejak ban lebih terang (aspal kering)
      g.fillStyle = "rgba(20,22,26,0.35)"; g.fillRect(W * 0.22, 0, 40, H); g.fillRect(W * 0.28 + 20, 0, 40, H);
      g.fillRect(W * 0.62, 0, 40, H); g.fillRect(W * 0.68 + 20, 0, 40, H);
      // garis tengah putus-putus
      g.fillStyle = "#e9e6d0"; for (var y = 0; y < H; y += 256) g.fillRect(W / 2 - 6, y + 20, 12, 120);
      // tepi: slush putih
      var gl = g.createLinearGradient(0, 0, W * 0.12, 0); gl.addColorStop(0, "rgba(240,246,250,1)"); gl.addColorStop(1, "rgba(240,246,250,0)");
      g.fillStyle = gl; g.fillRect(0, 0, W * 0.12, H);
      var gr = g.createLinearGradient(W, 0, W * 0.88, 0); gr.addColorStop(0, "rgba(240,246,250,1)"); gr.addColorStop(1, "rgba(240,246,250,0)");
      g.fillStyle = gr; g.fillRect(W * 0.88, 0, W * 0.12, H);
    });
    tex.wrapS = tex.wrapT = THREE.RepeatWrapping; tex.repeat.set(1, len / 12);
    var m = new THREE.Mesh(new THREE.PlaneGeometry(w, len), new THREE.MeshStandardMaterial({ map: tex, roughness: 0.78, metalness: 0.05 }));
    m.rotation.x = -Math.PI / 2; m.receiveShadow = true;
    return m;
  };

  // tanah bersalju bergelombang (menjauh dari jalan makin tinggi) + gunung jauh
  P.terrain = function (o) {
    o = o || {};
    var size = o.size || 240, seg = 120, r = rng(o.seed || 5);
    var geo = new THREE.PlaneGeometry(size, size, seg, seg); geo.rotateX(-Math.PI / 2);
    var p = geo.attributes.position;
    function n2(x, z) { return Math.sin(x * 0.09) * Math.cos(z * 0.07) * 0.9 + Math.sin(x * 0.23 + z * 0.17) * 0.35; }
    for (var i = 0; i < p.count; i++) {
      var x = p.getX(i), z = p.getZ(i), ax = Math.abs(x);
      var rise = THREE.MathUtils.smoothstep(ax, 5.2, 16) * (0.6 + 0.4 * Math.abs(n2(x, z)));
      p.setY(i, (ax < 4.3 ? -0.02 : 0.0) + rise * 1.6 + (ax > 5.2 ? n2(x, z) * 0.18 * rise : 0));
    }
    geo.computeVertexNormals();
    var m = new THREE.Mesh(geo, new THREE.MeshStandardMaterial({ color: C(0xd8e2ec), roughness: 0.95, metalness: 0 }));
    m.receiveShadow = true;
    var grp = new THREE.Group(); grp.add(m);
    // pegunungan jauh
    var mt = cached("mt", function () { return new THREE.ConeGeometry(1, 1, 7, 1); });
    for (var k = 0; k < 16; k++) {
      var side = (k % 2 ? 1 : -1), mh = 18 + r() * 28, mr = 18 + r() * 20;
      var mnt = new THREE.Mesh(mt, new THREE.MeshStandardMaterial({ color: C(0x8fa6bd), roughness: 1, flatShading: true }));
      mnt.scale.set(mr, mh, mr); mnt.position.set(side * (45 + r() * 45), mh / 2 - 1, -60 - r() * 120);
      mnt.rotation.y = r() * 3;
      var cap = new THREE.Mesh(mt, new THREE.MeshStandardMaterial({ color: C(0xe3ecf3), roughness: 1, flatShading: true }));
      cap.scale.set(mr * 0.5, mh * 0.45, mr * 0.5); cap.position.set(mnt.position.x, mh * 0.78 - 1, mnt.position.z); cap.rotation.y = mnt.rotation.y;
      grp.add(mnt, cap);
    }
    return grp;
  };

  // ------------------------------------------------------------------ BILLBOARD stickman + postFrame
  var BILL = [];
  var _stick = KIT.stickman;
  KIT.stickman = function (o) {
    o = o || {};
    var targetH = o.heightM;           // tinggi manusia dlm meter (opsional) -> skala otomatis
    var sc = targetH ? (targetH / 1.15) / 0.73 * 0.96 : (o.scale || 1);
    var oo = {}; for (var k in o) oo[k] = o[k]; oo.scale = sc;
    var s = _stick(oo);
    s.mesh.renderOrder = 3;
    s.mesh.material.depthWrite = false;
    var H = 1.15 * sc;
    s.place = function (x, z, ground) {
      ground = ground || 0;
      s.mesh.position.set(x, ground + H / 2 - 0.084 * H, z);
      s.shadow.position.set(x, ground + 0.02, z);
    };
    s.mesh.userData.stick = true;
    BILL.push(s);
    return s;
  };

  KIT.post = function (o) {
    o = o || {};
    if (ctx.bloom) {
      if (o.bloom !== undefined) ctx.bloom.strength = o.bloom;
      if (o.bloomRadius !== undefined) ctx.bloom.radius = o.bloomRadius;
      if (o.bloomThreshold !== undefined) ctx.bloom.threshold = o.bloomThreshold;
    }
    var u = ctx.grade && ctx.grade.uniforms;
    if (u) {
      if (o.vignette !== undefined) u.vignette.value = o.vignette;
      if (o.saturation !== undefined) u.saturation.value = o.saturation;
      if (o.contrast !== undefined) u.contrast.value = o.contrast;
      if (o.grain !== undefined) u.grain.value = o.grain;
      if (o.tint) u.tint.value.set(o.tint[0], o.tint[1], o.tint[2]);
      if (o.exposure !== undefined) R.toneMappingExposure = o.exposure;
    }
  };

  V2.postFrame = function (t) {
    if (V2.sky) {
      V2.sky.mesh.position.copy(camera.position);
      V2.sky.uniforms.time.value = t;
    }
    if (V2.snow) V2.snow.update(t);
    if (V2.glare) V2.glare.update();
    if (V2.halos) {
      var wp = new THREE.Vector3();
      V2.halos.forEach(function (h) {
        if (!h.parent || !h.parent.visible) { h.material.opacity = 0; return; }
        h.getWorldPosition(wp);
        var d = wp.distanceTo(camera.position);
        h.material.opacity = h.userData.base * clamp01((d - 1.5) / 3.5) * (1.0 + clamp01((d - 12) / 40) * 0.8);
        h.scale.setScalar(0.9 + clamp01((d - 6) / 40) * 1.6);   // makin jauh makin besar agar tetap terbaca
      });
    }
    if (V2.signs) V2.signs.forEach(function (s) { s.blink(t); });
    for (var i = 0; i < BILL.length; i++) {
      var m = BILL[i].mesh;
      m.rotation.y = Math.atan2(camera.position.x - m.position.x, camera.position.z - m.position.z);
    }
    if (KIT.light && KIT.light.sun) {
      var f = new THREE.Vector3(); camera.getWorldDirection(f);
      var tg = camera.position.clone().addScaledVector(f, 14); tg.y = 0;
      KIT.light.sun.target.position.copy(tg);
      KIT.light.sun.position.copy(tg).addScaledVector(KIT.light.dir, 70);
      KIT.light.sun.target.updateMatrixWorld();
    }
    if (ctx.grade) ctx.grade.uniforms.time.value = t;
  };

  return KIT;
}
