// Copyright (c) 2026 Noyshi

const gallery = document.querySelector(".gallery");
const slides = [...gallery.querySelectorAll(".slide")];
const controls = document.querySelector(".gallery-controls");
const dots = document.querySelector(".gallery-dots");
const [previous, next] = controls.querySelectorAll("button");
const motion = matchMedia("(prefers-reduced-motion: reduce)");
const viewer = document.querySelector(".lightbox");
const enlarged = viewer.querySelector("img");

let active = 0;
let frame = 0;
let drag = null;
let suppressClick = false;

function offset(slide) {
  const card = slide.getBoundingClientRect();
  const area = gallery.getBoundingClientRect();
  return card.left + card.width / 2 - (area.left + area.width / 2);
}

function goTo(index, instant = false) {
  const target = slides[Math.max(0, Math.min(index, slides.length - 1))];
  gallery.scrollTo({
    left: gallery.scrollLeft + offset(target),
    behavior: instant || motion.matches ? "instant" : "smooth",
  });
}

function draw() {
  frame = 0;
  let closest = Infinity;
  slides.forEach((slide, index) => {
    const distance = offset(slide);
    const amount = Math.max(-1.5, Math.min(distance / slide.clientWidth, 1.5));
    slide.style.setProperty("--offset", amount.toFixed(3));
    slide.style.setProperty("--zoom", (1 - Math.abs(amount) * .045).toFixed(3));
    slide.style.setProperty("--caption-opacity", Math.max(0, 1 - Math.abs(amount) * 2).toFixed(3));
    if (Math.abs(distance) < closest) {
      closest = Math.abs(distance);
      active = index;
    }
  });
  previous.disabled = active === 0;
  next.disabled = active === slides.length - 1;
  [...dots.children].forEach((button, index) => {
    if (index === active) button.setAttribute("aria-current", "true");
    else button.removeAttribute("aria-current");
  });
}

function scheduleDraw() {
  if (!frame) frame = requestAnimationFrame(draw);
}

slides.forEach((slide, index) => {
  const name = slide.querySelector("strong").textContent;
  const dot = document.createElement("button");
  dot.type = "button";
  dot.setAttribute("aria-label", "查看" + name);
  dot.addEventListener("click", () => goTo(index));
  dots.append(dot);
});

previous.addEventListener("click", () => goTo(active - 1));
next.addEventListener("click", () => goTo(active + 1));
gallery.addEventListener("scroll", scheduleDraw, { passive: true });
new ResizeObserver(scheduleDraw).observe(gallery);

gallery.addEventListener("keydown", event => {
  if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
  event.preventDefault();
  goTo(active + (event.key === "ArrowLeft" ? -1 : 1));
});

gallery.addEventListener("pointerdown", event => {
  suppressClick = false;
  if (event.pointerType !== "mouse" || event.button !== 0) return;
  drag = { id: event.pointerId, start: event.clientX, scroll: gallery.scrollLeft, moving: false };
});

gallery.addEventListener("pointermove", event => {
  if (!drag || drag.id !== event.pointerId) return;
  const delta = event.clientX - drag.start;
  if (!drag.moving) {
    if (Math.abs(delta) < 7) return;
    gallery.setPointerCapture(event.pointerId);
    gallery.classList.add("dragging");
    drag.moving = true;
  }
  gallery.scrollLeft = drag.scroll - delta;
});

function release(event) {
  if (!drag || drag.id !== event.pointerId) return;
  const moving = drag.moving;
  drag = null;
  if (!moving) return;
  suppressClick = true;
  draw();
  gallery.classList.remove("dragging");
  goTo(active);
}

gallery.addEventListener("pointerup", release);
gallery.addEventListener("pointercancel", release);
gallery.addEventListener("lostpointercapture", release);
gallery.addEventListener("pointerleave", event => {
  if (drag && !drag.moving) release(event);
});

gallery.addEventListener("click", event => {
  if (suppressClick) {
    event.preventDefault();
    suppressClick = false;
    return;
  }
  const link = event.target.closest(".slide a");
  if (!link || typeof viewer.showModal !== "function") return;
  event.preventDefault();
  enlarged.src = link.href;
  enlarged.alt = link.querySelector("img").alt;
  viewer.querySelector("strong").textContent = link.closest("figure").querySelector("strong").textContent;
  viewer.showModal();
});

viewer.addEventListener("click", event => {
  if (event.target === viewer) viewer.close();
});

controls.hidden = false;
dots.hidden = false;
draw();
