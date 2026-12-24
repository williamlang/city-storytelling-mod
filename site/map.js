// Flies the hero map to the place a story phrase refers to.
//
// Coordinates are game metres (x east, z north), the same pair the mod writes
// into its stories. SVG y runs the other way, hence the sign flips. Without
// this script the SVG's own viewBox shows the whole city.
(() => {
  const PLACES = {
    office: { name: "Halverson Civil", x: 820, z: 1140 },
    yard: { name: "Conrail yard", x: 590, z: -480 },
    flats: { name: "Proposed subdivision", x: -430, z: -1180 },
    riverside: { name: "Riverside", x: 1130, z: 170 },
  };
  const HOME = { x: 260, z: 110, w: 3300, h: 3000 };
  const CLOSE_UP = 2.3;

  const map = document.getElementById("map");
  const svg = map.querySelector("svg");
  const world = document.getElementById("world");
  const pinLayer = document.getElementById("pins");
  const reset = document.getElementById("reset");
  const marks = [...document.querySelectorAll(".mark")];
  let current = null;

  // The camera is a CSS transform in pixels, so the SVG must not scale itself.
  svg.removeAttribute("viewBox");

  const pins = Object.entries(PLACES).map(([id, place]) => {
    const el = document.createElement("div");
    el.className = "pin";
    el.innerHTML = '<span class="pin-dot"></span><span class="pin-label"></span>';
    el.lastChild.textContent = place.name;
    const at = document.createElement("small");
    at.textContent = `(${place.x}, ${place.z})`;
    el.lastChild.append(at);
    pinLayer.append(el);
    return { id, place, el };
  });

  function render() {
    const { width, height } = map.getBoundingClientRect();
    const place = PLACES[current];
    const fit = Math.max(width / HOME.w, height / HOME.h);
    const scale = place ? fit * CLOSE_UP : fit;
    const target = place || HOME;
    const tx = width / 2 - target.x * scale;
    const ty = height / 2 + target.z * scale;

    world.style.transform = `translate(${tx}px, ${ty}px) scale(${scale})`;
    for (const { id, place: p, el } of pins) {
      const px = tx + p.x * scale;
      el.style.transform = `translate(${px}px, ${ty - p.z * scale}px)`;
      // Labels sit right of the dot unless the map's edge would cut them off.
      el.classList.toggle("is-flipped", px + 16 + el.lastChild.offsetWidth > width - 8);
      el.classList.toggle("is-current", id === current);
    }
    for (const m of marks) {
      if (m.dataset.place === current) m.setAttribute("aria-current", "location");
      else m.removeAttribute("aria-current");
    }
    reset.hidden = !place;
  }

  function go(id) {
    current = id === current ? null : id;
    render();
  }

  for (const m of marks) {
    m.addEventListener("click", (e) => {
      e.preventDefault();
      go(m.dataset.place);
      // Below the text on small screens; a no-op when the map is in view.
      map.scrollIntoView({ block: "nearest" });
    });
  }
  reset.addEventListener("click", () => {
    const from = marks.find((m) => m.dataset.place === current);
    go(null);
    // The button hides itself, so hand keyboard focus back to the story.
    if (from) from.focus({ preventScroll: true });
  });

  render();
  // Turn transitions on only after the first placement, so nothing flies in on load.
  requestAnimationFrame(() => requestAnimationFrame(() => map.classList.add("is-ready")));
  new ResizeObserver(render).observe(map);
})();
