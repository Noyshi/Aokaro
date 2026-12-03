// Copyright (c) 2026 Noyshi

{
  const root = document.documentElement;
  const toggle = document.querySelector(".theme-toggle");
  const themeColor = document.querySelector('meta[name="theme-color"]');
  const storageKey = "aokaro-theme";

  function applyTheme(theme) {
    const dark = theme === "dark";
    root.dataset.theme = dark ? "dark" : "light";
    toggle.setAttribute("aria-pressed", String(dark));
    toggle.title = dark ? "切换浅色主题" : "切换深色主题";
    themeColor.content = getComputedStyle(root).getPropertyValue("--paper").trim();
  }

  let saved;
  try { saved = localStorage.getItem(storageKey); } catch { /* Storage can be unavailable in a local preview. */ }
  applyTheme(saved);
  toggle.hidden = false;
  toggle.addEventListener("click", () => {
    const theme = root.dataset.theme === "dark" ? "light" : "dark";
    applyTheme(theme);
    try { localStorage.setItem(storageKey, theme); } catch { /* The current theme still works. */ }
  });
}

{
  const canvas = document.querySelector(".particles");
  const context = canvas.getContext("2d");
  if (context) startParticles(canvas, context);
}

function startParticles(canvas, context) {
  const reducedMotion = matchMedia("(prefers-reduced-motion: reduce)");
  let width, height, frame = 0, previous = 0;
  let particles = [];
  let sparks = [];

  function resize() {
    ({ width, height } = canvas.getBoundingClientRect());
    const ratio = Math.min(devicePixelRatio || 1, 1.5);
    canvas.width = Math.round(width * ratio);
    canvas.height = Math.round(height * ratio);
    context.setTransform(ratio, 0, 0, ratio, 0, 0);
    const count = Math.min(62, Math.max(18, Math.round(width * height / 23000)));
    particles = Array.from({ length: count }, () => ({
      x: Math.random() * width,
      y: Math.random() * height,
      radius: .65 + Math.random() * 1.35,
      speed: 4 + Math.random() * 9,
      angle: Math.random() * Math.PI * 2,
    }));
  }

  function dot(x, y, radius) {
    context.beginPath();
    context.arc(x, y, radius, 0, Math.PI * 2);
    context.fill();
  }

  function render(time) {
    const step = previous ? Math.min((time - previous) / 1000, .04) : 0;
    previous = time;
    context.clearRect(0, 0, width, height);
    const dark = document.documentElement.dataset.theme === "dark";
    context.fillStyle = dark ? "#b4d8ff" : "#255796";
    context.globalAlpha = dark ? .34 : .29;
    for (const item of particles) {
      item.y -= item.speed * step;
      item.x += Math.sin(time / 2500 + item.angle) * 3 * step;
      if (item.y < -4) item.y = height + 4;
      dot(item.x, item.y, item.radius);
    }
    sparks = sparks.filter(spark => spark.life > 0);
    for (const spark of sparks) {
      spark.life -= step;
      spark.x += spark.dx * step;
      spark.y += spark.dy * step;
      spark.dy += 36 * step;
      context.globalAlpha = Math.max(0, spark.life) * .88;
      dot(spark.x, spark.y, spark.radius);
    }
    frame = requestAnimationFrame(render);
  }

  function syncMotion() {
    cancelAnimationFrame(frame);
    frame = 0;
    previous = 0;
    sparks = [];
    if (reducedMotion.matches) return;
    resize();
    frame = requestAnimationFrame(render);
  }

  window.addEventListener("resize", () => {
    if (frame) resize();
  });
  reducedMotion.addEventListener("change", syncMotion);
  window.addEventListener("pointerdown", event => {
    if (!frame || event.button !== 0 || event.target.closest("button, a, dialog")) return;
    sparks = sparks.slice(-65);
    for (let i = 0; i < 15; i++) {
      const angle = i * Math.PI * 2 / 15 + Math.random() * .3;
      const speed = 32 + Math.random() * 70;
      sparks.push({
        x: event.clientX, y: event.clientY,
        dx: Math.cos(angle) * speed, dy: Math.sin(angle) * speed,
        radius: 1.1 + Math.random() * 1.8, life: .4 + Math.random() * .42,
      });
    }
  }, { passive: true });
  syncMotion();
}
