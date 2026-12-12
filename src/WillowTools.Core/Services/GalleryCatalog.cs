namespace WillowTools.Core.Services;

/// <summary>
/// The bundled gallery catalogue. Entries are self-contained so the gallery
/// works offline; the same list is mirrored in gallery/catalog.json for the
/// remote catalogue used by other machines.
/// </summary>
internal static class GalleryCatalog
{
    public static IReadOnlyList<GalleryService.GalleryDefinition> BuiltIn { get; } = new List<GalleryService.GalleryDefinition>
    {
        new()
        {
            Id = "gallery-aurora",
            Kind = "wallpaper",
            Name = "Willow Aurora",
            Author = "Willow Studio",
            Description = "A slow WebGL aurora with layered noise and drifting stars. Pure shader, no video decoding.",
            Type = "web",
            Accent = "#3FAE7A",
            Content = AuroraHtml
        },
        new()
        {
            Id = "gallery-pulse",
            Kind = "wallpaper",
            Name = "Willow Pulse",
            Author = "Willow Studio",
            Description = "A microphone-reactive spectrum ring. Falls back to a calm ambient wave when audio is unavailable.",
            Type = "web",
            Accent = "#4FA7C8",
            Content = PulseHtml
        },
        new()
        {
            Id = "gallery-rainfall",
            Kind = "wallpaper",
            Name = "Willow Rainfall",
            Author = "Willow Studio",
            Description = "A quiet canvas rainfall of glyphs and light. Light on the GPU and easy on the eyes.",
            Type = "web",
            Accent = "#6FCF97",
            Content = RainfallHtml
        },
        new()
        {
            Id = "gallery-glass-clock",
            Kind = "widget",
            Name = "Willow Glass Clock",
            Author = "Willow Studio",
            Description = "Large clock, full date and live CPU / memory readouts in the Willow palette.",
            Type = "rainmeter",
            Accent = "#8FCBA1",
            Content = GlassClockIni
        },
        new()
        {
            Id = "gallery-minimal-date",
            Kind = "widget",
            Name = "Willow Minimal Date",
            Author = "Willow Studio",
            Description = "A restrained date-first widget with a small live clock and system load.",
            Type = "rainmeter",
            Accent = "#C9B27C",
            Content = MinimalDateIni
        }
    };

    private const string AuroraHtml = """
<!doctype html>
<html>
<head>
<meta charset="utf-8" />
<title>Willow Aurora</title>
<style>
  html, body { margin: 0; height: 100%; overflow: hidden; background: #03060a; }
  canvas { display: block; width: 100vw; height: 100vh; }
</style>
</head>
<body>
<canvas id="c"></canvas>
<script>
(function () {
  const canvas = document.getElementById('c');
  const gl = canvas.getContext('webgl', { antialias: false, alpha: false });
  if (!gl) {
    document.body.style.background = 'linear-gradient(160deg, #04120c, #020507)';
    return;
  }

  const vs = `
    attribute vec2 a;
    void main() { gl_Position = vec4(a, 0.0, 1.0); }
  `;

  const fs = `
    precision highp float;
    uniform vec2 R;
    uniform float T;

    float hash(vec2 p) {
      return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453123);
    }

    float noise(vec2 p) {
      vec2 i = floor(p);
      vec2 f = fract(p);
      f = f * f * (3.0 - 2.0 * f);
      return mix(
        mix(hash(i), hash(i + vec2(1.0, 0.0)), f.x),
        mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), f.x),
        f.y);
    }

    float fbm(vec2 p) {
      float v = 0.0;
      float a = 0.5;
      for (int i = 0; i < 5; i++) {
        v += a * noise(p);
        p *= 2.03;
        a *= 0.5;
      }
      return v;
    }

    void main() {
      vec2 uv = gl_FragCoord.xy / R.xy;
      vec2 p = uv * vec2(2.4, 1.5);
      p.x += T * 0.035;

      float n = fbm(vec2(p.x * 1.4, p.y * 0.9 + T * 0.02));
      float veil = smoothstep(0.55, 1.0, uv.y);
      float ribbon = pow(smoothstep(0.25, 0.85, n + 0.35 * sin(p.y * 2.6 + T * 0.12)), 1.8);

      vec3 sky = mix(vec3(0.012, 0.03, 0.05), vec3(0.02, 0.10, 0.08), uv.y);
      vec3 green = vec3(0.16, 0.90, 0.50);
      vec3 teal = vec3(0.10, 0.62, 0.86);
      vec3 col = mix(green, teal, clamp(uv.x * 0.75 + n * 0.35, 0.0, 1.0));

      float glow = ribbon * (0.35 + veil * 0.85);
      col = sky + col * glow * 0.85;

      float stars = step(0.9977, hash(floor(gl_FragCoord.xy * 0.6)));
      col += stars * vec3(0.75, 0.9, 1.0) * (0.45 + 0.35 * sin(T * 1.7 + hash(gl_FragCoord.xy)));

      gl_FragColor = vec4(col, 1.0);
    }
  `;

  function compile(type, source) {
    const shader = gl.createShader(type);
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    return shader;
  }

  const program = gl.createProgram();
  gl.attachShader(program, compile(gl.VERTEX_SHADER, vs));
  gl.attachShader(program, compile(gl.FRAGMENT_SHADER, fs));
  gl.linkProgram(program);
  gl.useProgram(program);

  const buffer = gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);

  const location = gl.getAttribLocation(program, 'a');
  gl.enableVertexAttribArray(location);
  gl.vertexAttribPointer(location, 2, gl.FLOAT, false, 0, 0);

  const resolution = gl.getUniformLocation(program, 'R');
  const time = gl.getUniformLocation(program, 'T');

  function resize() {
    const scale = window.devicePixelRatio || 1;
    canvas.width = Math.floor(window.innerWidth * scale);
    canvas.height = Math.floor(window.innerHeight * scale);
    gl.viewport(0, 0, canvas.width, canvas.height);
  }

  window.addEventListener('resize', resize);
  resize();

  const start = performance.now();
  function frame(now) {
    gl.uniform2f(resolution, canvas.width, canvas.height);
    gl.uniform1f(time, (now - start) / 1000);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    requestAnimationFrame(frame);
  }
  requestAnimationFrame(frame);
})();
</script>
</body>
</html>
""";

    private const string PulseHtml = """
<!doctype html>
<html>
<head>
<meta charset="utf-8" />
<title>Willow Pulse</title>
<style>
  html, body { margin: 0; height: 100%; overflow: hidden; background: #030a09; }
  canvas { display: block; width: 100vw; height: 100vh; }
  #note {
    position: fixed; left: 32px; bottom: 28px;
    font: 12px 'Segoe UI', sans-serif;
    color: rgba(190, 220, 200, 0.55);
    letter-spacing: 0.04em;
    opacity: 0;
    transition: opacity 0.8s ease;
  }
  #note.show { opacity: 1; }
</style>
</head>
<body>
<canvas id="c"></canvas>
<div id="note"></div>
<script>
(function () {
  const canvas = document.getElementById('c');
  const context = canvas.getContext('2d');
  const note = document.getElementById('note');
  const bars = 96;
  const levels = new Float32Array(bars);
  let analyser = null;
  let data = null;
  let synthetic = true;

  function resize() {
    const scale = window.devicePixelRatio || 1;
    canvas.width = Math.floor(window.innerWidth * scale);
    canvas.height = Math.floor(window.innerHeight * scale);
  }
  window.addEventListener('resize', resize);
  resize();

  function connectAudio() {
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
      note.textContent = 'microphone unavailable — ambient mode';
      note.classList.add('show');
      return;
    }

    navigator.mediaDevices.getUserMedia({ audio: true })
      .then(function (stream) {
        const audio = new (window.AudioContext || window.webkitAudioContext)();
        const source = audio.createMediaStreamSource(stream);
        analyser = audio.createAnalyser();
        analyser.fftSize = 512;
        analyser.smoothingTimeConstant = 0.82;
        source.connect(analyser);
        data = new Uint8Array(analyser.frequencyBinCount);
        synthetic = false;
        if (audio.state === 'suspended') {
          audio.resume().catch(function () {});
        }
      })
      .catch(function () {
        note.textContent = 'microphone unavailable — ambient mode';
        note.classList.add('show');
      });
  }

  connectAudio();

  const start = performance.now();
  function frame(now) {
    const t = (now - start) / 1000;
    if (analyser && data) {
      analyser.getByteFrequencyData(data);
    }

    const width = canvas.width;
    const height = canvas.height;
    const centerX = width / 2;
    const centerY = height / 2;
    context.clearRect(0, 0, width, height);

    const background = context.createRadialGradient(centerX, centerY, 0, centerX, centerY, Math.max(width, height) * 0.7);
    background.addColorStop(0, '#071812');
    background.addColorStop(1, '#020505');
    context.fillStyle = background;
    context.fillRect(0, 0, width, height);

    const inner = Math.min(width, height) * 0.155;
    const outer = Math.min(width, height) * 0.44;
    const rotation = t * 0.18;

    for (let i = 0; i < bars; i++) {
      let target;
      if (synthetic) {
        target = 0.10 + 0.065 * (Math.sin(t * 1.6 + i * 0.42) + 1) / 2 + 0.035 * Math.sin(t * 2.9 + i * 0.17);
      } else {
        const index = Math.floor((i / bars) * data.length);
        target = data[index] / 255;
      }

      levels[i] += (target - levels[i]) * 0.24;

      const angle = rotation + (i / bars) * Math.PI * 2;
      const length = outer * (0.22 + levels[i] * 0.78);
      const x1 = centerX + Math.cos(angle) * inner;
      const y1 = centerY + Math.sin(angle) * inner;
      const x2 = centerX + Math.cos(angle) * (inner + length);
      const y2 = centerY + Math.sin(angle) * (inner + length);

      context.strokeStyle = 'rgba(' +
        Math.round(100 + levels[i] * 60) + ',' +
        Math.round(180 + levels[i] * 60) + ',' +
        Math.round(140 + levels[i] * 50) + ',' +
        (0.30 + levels[i] * 0.65) + ')';
      context.lineWidth = Math.max(2, width / 420);
      context.lineCap = 'round';
      context.beginPath();
      context.moveTo(x1, y1);
      context.lineTo(x2, y2);
      context.stroke();
    }

    const glow = context.createRadialGradient(centerX, centerY, 0, centerX, centerY, inner * 1.5);
    glow.addColorStop(0, 'rgba(140, 220, 170, 0.18)');
    glow.addColorStop(1, 'rgba(0, 0, 0, 0)');
    context.fillStyle = glow;
    context.beginPath();
    context.arc(centerX, centerY, inner * 1.5, 0, Math.PI * 2);
    context.fill();

    context.fillStyle = 'rgba(226, 243, 231, 0.9)';
    context.font = '300 ' + Math.round(width / 115) + 'px "Segoe UI Light", sans-serif';
    context.textAlign = 'center';
    context.textBaseline = 'middle';
    context.fillText('PULSE', centerX, centerY);

    requestAnimationFrame(frame);
  }
  requestAnimationFrame(frame);
})();
</script>
</body>
</html>
""";

    private const string RainfallHtml = """
<!doctype html>
<html>
<head>
<meta charset="utf-8" />
<title>Willow Rainfall</title>
<style>
  html, body { margin: 0; height: 100%; overflow: hidden; background: #030706; }
  canvas { display: block; width: 100vw; height: 100vh; }
</style>
</head>
<body>
<canvas id="c"></canvas>
<script>
(function () {
  const canvas = document.getElementById('c');
  const context = canvas.getContext('2d');
  const glyphs = '01(){}[]<>/\\|:=+-*#&@$%';
  let columns = [];
  let fontSize = 16;

  function resize() {
    canvas.width = window.innerWidth;
    canvas.height = window.innerHeight;
    fontSize = Math.max(13, Math.round(canvas.width / 95));
    const count = Math.floor(canvas.width / fontSize);
    columns = new Array(count).fill(0).map(function () {
      return Math.random() * canvas.height;
    });
  }
  window.addEventListener('resize', resize);
  resize();

  window.addEventListener('willow-pause', function () { paused = true; });
  window.addEventListener('willow-resume', function () { paused = false; });
  let paused = false;

  function frame() {
    if (!paused) {
      context.fillStyle = 'rgba(3, 7, 6, 0.10)';
      context.fillRect(0, 0, canvas.width, canvas.height);
      context.font = fontSize + 'px Consolas, monospace';

      for (let i = 0; i < columns.length; i++) {
        const char = glyphs[Math.floor(Math.random() * glyphs.length)];
        const x = i * fontSize;
        const y = columns[i];
        const green = 130 + Math.floor(Math.random() * 90);
        context.fillStyle = 'rgba(80, ' + green + ', 120, 0.75)';
        context.fillText(char, x, y);

        if (y > canvas.height && Math.random() > 0.982) {
          columns[i] = 0;
        } else {
          columns[i] += fontSize;
        }
      }
    }
    requestAnimationFrame(frame);
  }
  requestAnimationFrame(frame);
})();
</script>
</body>
</html>
""";

    private const string GlassClockIni = """
[Metadata]
Name=Willow Glass Clock
Author=Willow Studio
Information=Large clock, full date and live system readouts in the Willow palette.

[Variables]
Accent=143,203,161,255
Muted=150,170,158,255
Bright=240,246,241,255

[MeasureTime]
Measure=Time
Format=%H:%M

[MeasureDate]
Measure=Time
Format=%A, %B %d

[MeasureCPU]
Measure=CPU

[MeasureMemory]
Measure=Memory

[MeterLabel]
Meter=String
X=0
Y=0
FontFace=Segoe UI
FontSize=8.5
FontColor=#Accent#
StringStyle=Bold
Text=WILLOW · GLASS CLOCK

[MeterTime]
Meter=String
X=-2
Y=16
FontFace=Segoe UI Light
FontSize=40
FontColor=#Bright#
MeasureName=MeasureTime
Text=%1

[MeterDate]
Meter=String
X=0
Y=82
FontFace=Segoe UI
FontSize=11
FontColor=#Muted#
MeasureName=MeasureDate
Text=%1

[MeterStats]
Meter=String
X=0
Y=106
FontFace=Consolas
FontSize=9
FontColor=#Accent#
MeasureName=MeasureCPU,MeasureMemory
Text=CPU %1%   RAM %2 GB
""";

    private const string MinimalDateIni = """
[Metadata]
Name=Willow Minimal Date
Author=Willow Studio
Information=A restrained date-first widget with a small live clock and system load.

[Variables]
Accent=201,178,124,255
Muted=147,164,154,255
Bright=238,244,239,255

[MeasureDay]
Measure=Time
Format=%A

[MeasureDate]
Measure=Time
Format=%B %d

[MeasureTime]
Measure=Time
Format=%H:%M

[MeasureMemory]
Measure=Memory

[MeterDay]
Meter=String
X=0
Y=0
FontFace=Segoe UI
FontSize=11
FontColor=#Accent#
StringStyle=Bold
MeasureName=MeasureDay
Text=%1

[MeterDate]
Meter=String
X=-2
Y=18
FontFace=Segoe UI Light
FontSize=26
FontColor=#Bright#
MeasureName=MeasureDate
Text=%1

[MeterTime]
Meter=String
X=0
Y=58
FontFace=Consolas
FontSize=12
FontColor=#Muted#
MeasureName=MeasureTime
Text=%1

[MeterMemory]
Meter=String
X=0
Y=80
FontFace=Consolas
FontSize=9
FontColor=#Accent#
MeasureName=MeasureMemory
Text=RAM %1 GB
""";
}
