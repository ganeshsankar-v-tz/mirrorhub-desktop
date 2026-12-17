#!/usr/bin/env node
/**
 * MirrorHub design-token contrast gate.
 *
 * Every contrast ratio quoted in docs/design is produced by this script, not
 * asserted by hand. Run it after any palette change:
 *
 *     node docs/design/tokens/check-contrast.mjs
 *     node docs/design/tokens/check-contrast.mjs --md     # emit the markdown table
 *
 * Exit code 1 if any declared pair falls below its requirement, so this can be
 * wired into CI the same way the unit tests are.
 *
 * Requirements follow WCAG 2.1:
 *   text      4.5:1   body and all text below 18.66px / 14px-bold
 *   largeText 3.0:1   >= 24px, or >= 18.66px at 600+
 *   nonText   3.0:1   focus rings, status indicators, control boundaries (1.4.11)
 */

import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const here = dirname(fileURLToPath(import.meta.url));
const tokens = JSON.parse(readFileSync(join(here, 'tokens.json'), 'utf8'));

/* ---------------------------------------------------------------- colour -- */

const hex = (c) => {
  const m = /^#?([0-9a-f]{6})$/i.exec(c.trim());
  if (!m) throw new Error(`not a 6-digit hex colour: ${c}`);
  const n = parseInt(m[1], 16);
  return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
};

const channel = (v) => {
  const s = v / 255;
  return s <= 0.04045 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
};

const luminance = (c) => {
  const [r, g, b] = hex(c);
  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
};

const ratio = (a, b) => {
  const [x, y] = [luminance(a), luminance(b)].sort((p, q) => q - p);
  return (x + 0.05) / (y + 0.05);
};

/** Flatten a translucent colour over an opaque one, so scrim pairs are real. */
const over = (fg, alpha, bg) => {
  const f = hex(fg), b = hex(bg);
  const mix = f.map((v, i) => Math.round(v * alpha + b[i] * (1 - alpha)));
  return '#' + mix.map((v) => v.toString(16).padStart(2, '0')).join('');
};

/* ------------------------------------------------------------ resolution -- */

const get = (path) =>
  path.split('.').reduce((o, k) => (o == null ? o : o[k]), tokens);

/** Resolve "{primitive.blue.fill}" chains, and objects that carry a .value. */
const resolve = (v, depth = 0) => {
  if (depth > 12) throw new Error('token reference cycle');
  if (v && typeof v === 'object' && 'value' in v) return resolve(v.value, depth + 1);
  if (typeof v !== 'string') throw new Error(`unresolvable token: ${JSON.stringify(v)}`);
  const m = /^\{(.+)\}$/.exec(v);
  return m ? resolve(get(m[1]), depth + 1) : v;
};

const T = (path) => resolve(get(path));

/* ----------------------------------------------------------------- pairs -- */

const REQ = { text: 4.5, largeText: 3.0, nonText: 3.0 };

/** [label, foreground, background, requirement] */
function pairsFor(theme) {
  const t = `theme.${theme}`;
  const s = (k) => T(`${t}.surface.${k}`);
  const x = (k) => T(`${t}.text.${k}`);
  const b = (k) => T(`${t}.border.${k}`);
  const a = (g, k) => T(`${t}.action.${g}.${k}`);
  const st = (g, k) => T(`${t}.status.${g}.${k}`);

  const bodySurfaces = [
    ['canvas', s('canvas')],
    ['panel', s('panel')],
    ['raised', s('raised')],
    ['overlay', s('overlay')],
    ['hover', s('hover')],
    ['pressed', s('pressed')],
    ['selected', s('selected')],
  ];

  const out = [];

  // Text roles must hold on every surface they can legally land on.
  for (const [name, bg] of bodySurfaces) {
    out.push([`text.primary on ${name}`, x('primary'), bg, 'text']);
    out.push([`text.secondary on ${name}`, x('secondary'), bg, 'text']);
    out.push([`text.tertiary on ${name}`, x('tertiary'), bg, 'text']);
    out.push([`text.accent on ${name}`, x('accent'), bg, 'text']);
  }

  // Disabled text is exempt from 1.4.3 but must stay legible; held to
  // largeText so a disabled control reads as a control, not a grey smear.
  out.push(['text.disabled on raised', x('disabled'), s('raised'), 'largeText']);
  out.push(['text.disabled on panel', x('disabled'), s('panel'), 'largeText']);

  // Filled actions: label on fill, at rest / hover / active.
  for (const state of ['rest', 'hover', 'active']) {
    out.push([`action.primary.text on primary.${state}`, a('primary', 'text'), a('primary', state), 'text']);
    out.push([`action.danger.text on danger.${state}`, a('danger', 'text'), a('danger', state), 'text']);
  }
  out.push(['action.secondary.text on secondary.rest', a('secondary', 'text'), a('secondary', 'rest'), 'text']);
  out.push(['action.ghost.text on canvas', a('ghost', 'text'), s('canvas'), 'text']);
  out.push(['action.disabled.text on disabled.fill', T(`${t}.action.disabled.text`), T(`${t}.action.disabled.fill`), 'largeText']);

  // Status text on its own tinted surface and on the neutral ones it appears on.
  for (const g of ['success', 'warning', 'danger', 'info']) {
    out.push([`status.${g}.fg on ${g}.surface`, st(g, 'fg'), st(g, 'surface'), 'text']);
    out.push([`status.${g}.fg on panel`, st(g, 'fg'), s('panel'), 'text']);
    out.push([`status.${g}.fg on raised`, st(g, 'fg'), s('raised'), 'text']);
    // Indicators are graphical objects: 1.4.11 applies, not 1.4.3.
    out.push([`status.${g}.indicator on panel`, st(g, 'indicator'), s('panel'), 'nonText']);
    out.push([`status.${g}.indicator on raised`, st(g, 'indicator'), s('raised'), 'nonText']);
  }

  // Boundaries.
  //
  // border.subtle and border.default are decorative dividers and card edges;
  // 1.4.11 does not apply to them and they are deliberately not checked.
  // border.strong is the token for anything that *identifies* a control --
  // input outlines, secondary-button edges, toggle tracks -- so it is held to
  // the 3:1 non-text threshold on every surface a control can sit on.
  out.push(['border.strong on canvas', b('strong'), s('canvas'), 'nonText']);
  out.push(['border.strong on panel', b('strong'), s('panel'), 'nonText']);
  out.push(['border.strong on raised', b('strong'), s('raised'), 'nonText']);

  // A secondary button's fill differs from the canvas by roughly 1.3:1, so its
  // edge is what identifies it as a control. That puts it under 1.4.11 too.
  out.push(['action.secondary.border on canvas', a('secondary', 'border'), s('canvas'), 'nonText']);
  out.push(['action.secondary.border on panel', a('secondary', 'border'), s('panel'), 'nonText']);

  // Focus. The ring is always drawn with a 2px offset, so it lands on the
  // surface *behind* the control, never on the control's own fill. That is why
  // the ring is checked against surfaces and not against action.primary.rest:
  // a ring sitting directly on an accent button is unreadable at any hue, which
  // is what the 1px inner contrast ring in tokens.json exists to prevent.
  out.push(['border.focus on canvas', b('focus'), s('canvas'), 'nonText']);
  out.push(['border.focus on panel', b('focus'), s('panel'), 'nonText']);
  out.push(['border.focus on raised', b('focus'), s('raised'), 'nonText']);
  out.push(['border.focus on selected', b('focus'), s('selected'), 'nonText']);

  // Environment badge: deliberately identical in both themes.
  // The badge marks a non-production build and looks the same everywhere; only
  // the stroke shifts, and only because a light surface needs a darker one.
  const badgeStroke = theme === 'light'
    ? tokens.invariant['env.badge.stroke.light']
    : tokens.invariant['env.badge.stroke.dark'];
  const badgeFill = over('#F5A623', 0.20, s('panel'));
  out.push(['env.badge.stroke on env.badge.fill', badgeStroke, badgeFill, 'text']);

  return out;
}

/**
 * Video-adjacent chrome. Checked once, not per theme.
 *
 * The mirror body, the install scrim, the drop overlay and the floating
 * fullscreen bar all sit against a mirrored phone screen, so they keep a
 * near-black backdrop in every theme. Chrome drawn on them therefore uses
 * invariant.text.*, not theme.*.text.* -- resolving the light theme's #0F141B
 * here would put near-black text on a near-black bar.
 */
function invariantPairs() {
  const iv = tokens.invariant;
  const backdrop = iv['video.backdrop'];
  const out = [];

  out.push(['invariant.text.primary on video.backdrop', iv['text.primary'], backdrop, 'text']);
  out.push(['invariant.text.secondary on video.backdrop', iv['text.secondary'], backdrop, 'text']);
  out.push(['focus.ring on video.backdrop', iv['focus.ring'], backdrop, 'nonText']);

  // Flattened translucent chrome: the floating control pill, the install
  // scrim and the APK drop overlay are where text lands on a partial fill.
  const bar = over('#121720', 0.90, backdrop);
  out.push(['invariant.text.primary on overlay.bar over video', iv['text.primary'], bar, 'text']);
  out.push(['record.pulse on overlay.bar over video', iv['record.pulse'], bar, 'nonText']);

  const scrim = over('#0B0E13', 0.80, backdrop);
  out.push(['#FFFFFF on overlay.scrim over video', '#FFFFFF', scrim, 'text']);

  const drop = over('#2F6FE4', 0.60, backdrop);
  out.push(['#FFFFFF on drop.highlight over video', '#FFFFFF', drop, 'text']);
  out.push(['drop.border on drop.highlight over video', iv['drop.border'], drop, 'nonText']);

  return out;
}

/* ------------------------------------------------------------------- run -- */

const md = process.argv.includes('--md');
let failures = 0;
const rows = [];

// Every theme in tokens.json, not just the two full systems. A variant that
// skips the gate is how an inaccessible palette ships.
const groups = [
  ...Object.keys(tokens.theme).map((t) => [t, pairsFor(t)]),
  ['invariant', invariantPairs()],
];

for (const [theme, pairs] of groups) {
  for (const [label, fg, bg, req] of pairs) {
    const r = ratio(fg, bg);
    const need = REQ[req];
    const ok = r >= need;
    if (!ok) failures++;
    rows.push({ theme, label, fg, bg, req, need, ratio: r, ok });
  }
}

if (md) {
  for (const theme of [...Object.keys(tokens.theme), 'invariant']) {
    console.log(`\n### ${theme[0].toUpperCase() + theme.slice(1)}\n`);
    console.log('| Pair | Foreground | Background | Requirement | Measured | |');
    console.log('|---|---|---|---|---:|:-:|');
    for (const r of rows.filter((x) => x.theme === theme)) {
      console.log(
        `| ${r.label} | \`${r.fg.toUpperCase()}\` | \`${r.bg.toUpperCase()}\` | ` +
        `${r.req} ${r.need.toFixed(1)}:1 | **${r.ratio.toFixed(2)}:1** | ${r.ok ? 'PASS' : 'FAIL'} |`
      );
    }
  }
} else {
  for (const r of rows) {
    const mark = r.ok ? 'PASS' : 'FAIL';
    console.log(
      `${mark}  ${r.theme.padEnd(9)}  ${r.ratio.toFixed(2).padStart(6)}:1  ` +
      `(need ${r.need.toFixed(1)})  ${r.label}`
    );
  }
}

const total = rows.length;
console.log(
  `\n${total - failures}/${total} pairs pass` +
  (failures ? `  --  ${failures} FAILING` : '  --  all clear')
);
process.exit(failures ? 1 : 0);
