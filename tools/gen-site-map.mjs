// Draws the sample-city map in site/index.html.
//
//   node tools/gen-site-map.mjs
//
// Replaces everything between the <!-- map:start --> and <!-- map:end -->
// markers. Units are game metres with y flipped, so a story coordinate (x, z)
// sits at SVG (x, -z). Seeded, so the output only changes when this file does.
import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const page = fileURLToPath(new URL("../site/index.html", import.meta.url));

let seed = 7;
const rnd = () => {
  seed = (seed * 1664525 + 1013904223) % 4294967296;
  return seed / 4294967296;
};
const between = (a, b) => a + rnd() * (b - a);
const n = (v) => Math.round(v);

const out = [];
const path = (cls, d) => out.push(`<path class="${cls}" d="${d}"/>`);

// A grid of blocks. Lots line the top and bottom of each block; `fill` is the
// chance that a lot is built. Each zone becomes one path to keep the page small.
function district({ zone, x, y, cols, rows, w, h, gap, lot, depth, fill = 0.92, turn = 0 }) {
  let blocks = "", lots = "";
  for (let r = 0; r < rows; r++) {
    for (let c = 0; c < cols; c++) {
      const bx = c * (w + gap), by = r * (h + gap);
      blocks += `M${n(bx)} ${n(by)}h${n(w)}v${n(h)}h${n(-w)}z`;
      for (const top of [true, false]) {
        let at = 8;
        while (at < w - lot[0] - 8) {
          const lw = Math.min(between(lot[0], lot[1]), w - at - 8);
          const ld = between(depth[0], depth[1]);
          if (rnd() < fill) {
            const ly = top ? by + 8 : by + h - 8 - ld;
            lots += `M${n(bx + at)} ${n(ly)}h${n(lw)}v${n(ld)}h${n(-lw)}z`;
          }
          at += lw + between(5, 12);
        }
      }
    }
  }
  out.push(`<g transform="translate(${x} ${y}) rotate(${turn})"><path class="block" d="${blocks}"/><path class="${zone}" d="${lots}"/></g>`);
}

// Woods and farmland
path("wood", "M-2600-2100h1500c-60 260-330 280-520 420s-420 160-980 220zM1500-2100h1200v560c-300 40-420-60-640-120s-420-200-560-440zM-2600 700c300-60 520 60 640 260s-40 480-240 620-300 300-400 520zM1500 900c260-140 480-60 700 40s300 60 500 20v1200h-900c-120-240-60-420-180-640s-260-420-120-620z");
path("field", "M-1480 960l560-76 60 330-590 94zM-1160 1390l700-60 40 420-700 60zM-300 1380l560-120 80 380-600 90zM820 820l420-40 40 420-420 40z");
let furrows = "";
for (let i = 1; i < 7; i++) furrows += `M${-1478 + i * 4} ${962 + i * 48}l${566} ${-77}M${-1160 + i * 6} ${1390 + i * 58}l700-60`;
path("furrow", furrows);

// River, then everything that crosses it
const river = "M-2700-430C-2100-420-1700-840-1200-770S-500-560-60-640 420-860 820-800s520 230 900 170 560-330 1100-300";
path("bank", river);
path("river", river);

path("rail", "M430 2100C420 1500 400 1000 430 600S500-100 480-560 380-1500 400-2100");
path("sleepers", "M430 2100C420 1500 400 1000 430 600S500-100 480-560 380-1500 400-2100");

// Streets
path("street", "M-2700 210C-2000 160-1500 140-480 150S600 170 960 160s1100 40 1800-60M-1480 1330C-1000 1370-700 1330-430 1335S160 1210 430 990s360-240 520-250M-41 1290V160M-456 160V-430M-1260-700C-1240-300-1250 200-1240 560S-1360 1000-1480 1330");
path("avenue", "M960 1150C940 800 960 400 960 160S970-500 960-820 950-1200 950-1500 960-1900 960-2200M31 160V-640C31-900-70-1100-120-1395");
// Cloverleaf: a loop and an outer ramp in each quarter, under both roads
const IX = 950, IY = -1428;
const at = (sx, sy, x, y) => `${IX + sx * x} ${IY + sy * y}`;
path("ramp", [[1, 1], [-1, 1], [1, -1], [-1, -1]].map(([sx, sy]) =>
  `M${at(sx, sy, 20, 72)}a40 40 0 1 0 ${sx * 80} 0a40 40 0 1 0 ${sx * -80} 0M${at(sx, sy, 8, 220)}C${at(sx, sy, 40, 170)} ${at(sx, sy, 170, 50)} ${at(sx, sy, 270, 14)}`).join(""));
path("casing", "M-2700-1240C-1900-1300-900-1420 0-1400s900-60 1500 0 800 60 1300 20");
path("highway", "M-2700-1240C-1900-1300-900-1420 0-1400s900-60 1500 0 800 60 1300 20");

// Old Halverson: six brick blocks
district({ zone: "com", x: -420, y: -400, cols: 3, rows: 2, w: 200, h: 220, gap: 34, lot: [26, 52], depth: [70, 98], fill: 0.97 });
out.push('<path class="civic" d="M-128-330h76v70h-76zM-112-346h44v16h-44z"/>');
// West side, south side
district({ zone: "res", x: -1210, y: -420, cols: 4, rows: 4, w: 160, h: 108, gap: 26, lot: [18, 28], depth: [22, 34] });
district({ zone: "res", x: -440, y: 215, cols: 4, rows: 3, w: 180, h: 112, gap: 26, lot: [18, 28], depth: [22, 34], fill: 0.88 });
district({ zone: "com", x: -1210, y: 185, cols: 4, rows: 1, w: 160, h: 90, gap: 26, lot: [30, 60], depth: [28, 36], fill: 0.8 });
district({ zone: "res", x: -1190, y: 330, cols: 3, rows: 3, w: 190, h: 112, gap: 26, lot: [18, 28], depth: [22, 34], fill: 0.8, turn: 2 });
// Riverside, both sides of the avenue
district({ zone: "res", x: 1000, y: -440, cols: 5, rows: 4, w: 168, h: 116, gap: 26, lot: [18, 26], depth: [22, 34], turn: 3 });
district({ zone: "res", x: 1010, y: 230, cols: 4, rows: 3, w: 168, h: 116, gap: 26, lot: [18, 26], depth: [22, 34], fill: 0.85 });
district({ zone: "com", x: 800, y: -420, cols: 1, rows: 4, w: 124, h: 116, gap: 26, lot: [30, 50], depth: [30, 40], fill: 0.85 });
// Conrail yard: sidings and sheds
path("siding", "M452 760C520 700 530 600 540 480S560 230 500 120M446 800C560 720 575 600 585 480S600 260 505 90M440 840C610 740 622 600 630 480S640 280 512 60");
out.push('<path class="ind" d="M690 300h110v64H690zM700 420h96v120h-96zM690 600h70v44h-70z"/>');
// North bank: offices, the works yard by the interchange
district({ zone: "off", x: -900, y: -1230, cols: 4, rows: 2, w: 150, h: 130, gap: 34, lot: [44, 66], depth: [38, 52], fill: 0.9, turn: -2 });
out.push('<path class="block" d="M690-1240h220v210H690z"/><path class="ind" d="M790-1160h60v42h-60zM704-1226h130v40H704zM704-1168h52v96h-52zM784-1086h104v36H784z"/>');
district({ zone: "ind", x: 90, y: -1250, cols: 2, rows: 2, w: 120, h: 120, gap: 28, lot: [40, 64], depth: [36, 50], fill: 0.85 });
// The flats off Loon Lane: a subdivision that's only been drawn so far
path("plan", "M-800 1318V1090q0-60 60-60h560q60 0 60 60v205M-800 1180h680M-615 1030v292M-430 1030v292M-275 1030v285");

const body = out.join("\n");
const html = readFileSync(page, "utf8");
const next = html.replace(/(<!-- map:start -->)[\s\S]*?(<!-- map:end -->)/, `$1\n${body}\n$2`);
if (next === html && !html.includes(body)) throw new Error("map markers not found in site/index.html");
writeFileSync(page, next);
console.log(`map: ${body.length} bytes`);
