#!/usr/bin/env node
/**
 * Generates MirrorHub.App/Resources/Palette.{Dark,Light}.xaml from tokens.json.
 *
 *     node docs/design/tokens/build-palettes.mjs
 *     node docs/design/tokens/build-palettes.mjs --check   # CI: fail if stale
 *
 * The palettes are generated so the application's colours and the design
 * specification cannot disagree. Editing the XAML by hand is a mistake: the
 * next run overwrites it. Change tokens.json instead, re-run this, then re-run
 * check-contrast.mjs.
 *
 * Each file has two sections:
 *
 *   ROLES   the semantic layer from tokens.json. This is what new and migrated
 *           code consumes.
 *   LEGACY  the original key set, carried at its exact current value so the
 *           first run is purely additive and nothing shifts visually. Entries
 *           are deleted as their usages migrate to roles.
 */

import { readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const here = dirname(fileURLToPath(import.meta.url));
const repo = join(here, '..', '..', '..');
const tokens = JSON.parse(readFileSync(join(here, 'tokens.json'), 'utf8'));

const cap = (s) => s[0].toUpperCase() + s.slice(1);

/* ------------------------------------------------------------ resolution -- */

const get = (p) => p.split('.').reduce((o, k) => (o == null ? o : o[k]), tokens);

const resolve = (v, d = 0) => {
  if (d > 12) throw new Error('token reference cycle');
  if (v && typeof v === 'object' && 'value' in v) return resolve(v.value, d + 1);
  if (typeof v !== 'string') throw new Error('unresolvable: ' + JSON.stringify(v));
  const m = v.match(/^\{(.+)\}$/);
  return m ? resolve(get(m[1]), d + 1) : v;
};

/** WPF wants #AARRGGBB; tokens carry CSS rgba() for the translucent ones. */
const wpf = (css) => {
  const rgba = css.match(/^rgba\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*([\d.]+)\s*\)$/);
  if (!rgba) return css.toUpperCase();
  const [, r, g, b, a] = rgba;
  const byte = (n) => Math.round(n).toString(16).padStart(2, '0').toUpperCase();
  return '#' + byte(parseFloat(a) * 255) + byte(+r) + byte(+g) + byte(+b);
};

/* ---------------------------------------------------------------- output -- */

/**
 * XML forbids "--" inside a comment, so any run of hyphens in prose becomes an
 * em dash before it reaches the file. Getting this wrong produces a palette
 * that does not parse, and it surfaces at runtime as a XamlParseException
 * rather than at build time.
 */
const safe = (s) => String(s).replace(/-{2,}/g, '—');

/** A well-formed, wrapped XML comment block. */
function block(text, indent = '    ', width = 70) {
  const lines = safe(text).split(/\s+/).filter(Boolean).reduce((acc, w) => {
    const last = acc[acc.length - 1];
    if (last && (last + ' ' + w).length <= width) acc[acc.length - 1] = last + ' ' + w;
    else acc.push(w);
    return acc;
  }, []);
  if (lines.length <= 1) return [`${indent}<!-- ${lines[0] ?? ''} -->`];
  return [
    `${indent}<!-- ${lines[0]}`,
    ...lines.slice(1, -1).map((l) => `${indent}     ${l}`),
    `${indent}     ${lines[lines.length - 1]} -->`,
  ];
}

/* ----------------------------------------------------------------- roles -- */

/** Returns ['@section', title] markers interleaved with [key, value, note]. */
function roles(theme) {
  const t = `theme.${theme}`;
  const T = tokens.theme[theme];
  const out = [];
  const add = (key, path, note) => out.push([key, resolve(get(path)), note]);

  out.push(['@section', 'Surfaces: depth. ' + T.elevation.$model]);
  for (const k of ['sunken', 'canvas', 'panel', 'raised', 'overlay', 'hover', 'pressed', 'selected'])
    add('Surface' + cap(k), `${t}.surface.${k}`, T.surface[k].use);

  out.push(['@section', 'Text. Every role below clears WCAG AA on every surface above.']);
  for (const k of ['primary', 'secondary', 'tertiary', 'disabled', 'accent', 'onAccent'])
    add('Text' + cap(k), `${t}.text.${k}`);

  out.push(['@section',
    'Borders. Subtle and Default are decorative dividers and card edges. ' +
    'Strong is the only one that identifies a control (input outlines, ' +
    'secondary-button edges, toggle tracks) and is held to 3:1. Focus is the ring.']);
  for (const k of ['subtle', 'default', 'strong', 'focus'])
    add('Border' + cap(k), `${t}.border.${k}`);

  out.push(['@section',
    'Actions. Filled buttons DEEPEN on hover in both themes: brightening a ' +
    'dark-theme accent drops the white label below 4.5:1.']);
  for (const [g, keys] of [
    ['primary', ['rest', 'hover', 'active', 'text']],
    ['secondary', ['rest', 'hover', 'active', 'text', 'border']],
    ['danger', ['rest', 'hover', 'active', 'text']],
    ['disabled', ['fill', 'text', 'border']],
  ]) for (const k of keys) add(`Action${cap(g)}${cap(k)}`, `${t}.action.${g}.${k}`);
  for (const k of ['hover', 'active', 'text'])
    add(`ActionGhost${cap(k)}`, `${t}.action.ghost.${k}`);

  out.push(['@section',
    'Status. Fg is text, Indicator is the shape (3:1 non-text), Surface and ' +
    'Border are for banners and chips. Never the only cue: see 09-accessibility.']);
  for (const g of ['success', 'warning', 'danger', 'info'])
    for (const k of ['fg', 'indicator', 'surface', 'border'])
      add(`Status${cap(g)}${cap(k)}`, `${t}.status.${g}.${k}`);

  return out;
}

/** Theme-independent: these sit against mirrored device video. */
const INVARIANT = [
  ['@section',
    'Invariant. These sit against a mirrored phone screen rather than against ' +
    "MirrorHub's own surfaces, so they do not flip with the theme. Resolving " +
    "the light theme's near-black text onto the floating fullscreen bar would " +
    'measure 1.01:1.'],
  ['InvariantTextPrimary', tokens.invariant['text.primary']],
  ['InvariantTextSecondary', tokens.invariant['text.secondary']],
  ['InvariantVideoBackdrop', tokens.invariant['video.backdrop']],
  ['InvariantOverlayBar', tokens.invariant['overlay.bar']],
  ['InvariantOverlayScrim', tokens.invariant['overlay.scrim']],
  ['InvariantDropHighlight', tokens.invariant['drop.highlight']],
  ['InvariantDropBorder', tokens.invariant['drop.border']],
  ['InvariantOverlayBorder', tokens.invariant['overlay.border']],
  ['InvariantOverlayHover', tokens.invariant['overlay.hover']],
  ['InvariantOverlayActive', tokens.invariant['overlay.active']],
  ['InvariantFocusRing', tokens.invariant['focus.ring']],
  ['InvariantRecordPulse', tokens.invariant['record.pulse']],
];

/* ---------------------------------------------------------------- legacy -- */

/**
 * The original key set at its exact pre-migration value, carried verbatim so
 * the first generated run changes nothing on screen. Delete an entry only once
 * every usage of it has moved to a role.
 */
const LEGACY = {
  dark: {
    colors: [
      ['Bg0Color', '#0B0E13', 'app background'],
      ['Bg1Color', '#12161D', 'sidebar / panels'],
      ['Bg2Color', '#1A1F28', 'cards / tiles'],
      ['Bg3Color', '#242A35', 'hover'],
      ['BorderColor', '#2A3140'],
      ['FgColor', '#E7EAF0'],
      ['Fg2Color', '#A5AEBC'],
      ['MutedColor', '#8B929F'],
      ['AccentColor', '#4C8DFF'],
      ['AccentHoverColor', '#679EFF'],
      ['AccentPressedColor', '#3A79E6'],
      ['SuccessColor', '#3DDC97'],
      ['WarnColor', '#F0B048'],
      ['DangerColor', '#F26D6D'],
    ],
    literals: [
      ['VideoBackdrop', '#050708'],
      ['OverlayBar', '#E60F1319'],
      ['OverlayScrim', '#CC0B0E13'],
      ['DropHighlight', '#992A5FAF'],
      ['EnvBadgeFill', '#33F5A623'],
    ],
    envStroke: '#F5A623',
  },
  light: {
    colors: [
      ['Bg0Color', '#EDF0F4', 'app background'],
      ['Bg1Color', '#F7F9FB', 'sidebar / panels'],
      ['Bg2Color', '#FFFFFF', 'cards / tiles'],
      ['Bg3Color', '#E6EBF1', 'hover'],
      ['BorderColor', '#BCC7D4'],
      ['FgColor', '#171C24'],
      ['Fg2Color', '#4F5A68'],
      ['MutedColor', '#5E6874'],
      ['AccentColor', '#1D4ED8'],
      ['AccentHoverColor', '#1E40AF'],
      ['AccentPressedColor', '#1E3A8A'],
      ['SuccessColor', '#0B6B44'],
      ['WarnColor', '#7A4F00'],
      ['DangerColor', '#B02A1E'],
    ],
    literals: [
      ['VideoBackdrop', '#050708'],
      ['OverlayBar', '#E60F1319'],
      ['OverlayScrim', '#CC0B0E13'],
      ['DropHighlight', '#992A5FAF'],
      ['EnvBadgeFill', '#33F5A623'],
    ],
    envStroke: '#8A5A00',
  },
  nordic: {
    colors: [
      ['Bg0Color', '#15161A', 'app background'],
      ['Bg1Color', '#1C1D22', 'sidebar / panels'],
      ['Bg2Color', '#24262E', 'cards / tiles'],
      ['Bg3Color', '#2E313C', 'hover'],
      ['BorderColor', '#323642'],
      ['FgColor', '#EDEDF0'],
      ['Fg2Color', '#9CA3AF'],
      ['MutedColor', '#7D8799'],
      ['AccentColor', '#6366F1'],
      ['AccentHoverColor', '#818CF8'],
      ['AccentPressedColor', '#4F46E5'],
      ['SuccessColor', '#10B981'],
      ['WarnColor', '#F59E0B'],
      ['DangerColor', '#EF4444'],
    ],
    literals: [
      ['VideoBackdrop', '#050708'],
      ['OverlayBar', '#E61C1D22'],
      ['OverlayScrim', '#CC15161A'],
      ['DropHighlight', '#996366F1'],
      ['EnvBadgeFill', '#33F5A623'],
    ],
    envStroke: '#F5A623',
  },
  cyberpunk: {
    colors: [
      ['Bg0Color', '#050508', 'pitch black canvas'],
      ['Bg1Color', '#0B0C12', 'sidebar / panels'],
      ['Bg2Color', '#12141E', 'cards / tiles'],
      ['Bg3Color', '#1A1D2B', 'hover'],
      ['BorderColor', '#22273A'],
      ['FgColor', '#F8FAFC'],
      ['Fg2Color', '#94A3B8'],
      ['MutedColor', '#64748B'],
      ['AccentColor', '#00F0FF'],
      ['AccentHoverColor', '#38BDF8'],
      ['AccentPressedColor', '#0284C7'],
      ['SuccessColor', '#00FF9D'],
      ['WarnColor', '#FBBF24'],
      ['DangerColor', '#FF3366'],
    ],
    literals: [
      ['VideoBackdrop', '#000000'],
      ['OverlayBar', '#E60B0C12'],
      ['OverlayScrim', '#CC050508'],
      ['DropHighlight', '#9900F0FF'],
      ['EnvBadgeFill', '#33F5A623'],
    ],
    envStroke: '#F5A623',
  },
};

/** Legacy brush key to legacy colour key. */
const LEGACY_BRUSHES = [
  ['Bg0', 'Bg0Color'], ['Bg1', 'Bg1Color'], ['Bg2', 'Bg2Color'], ['Bg3', 'Bg3Color'],
  ['BorderBrush2', 'BorderColor'], ['Fg', 'FgColor'], ['Fg2', 'Fg2Color'],
  ['Muted', 'MutedColor'], ['Accent', 'AccentColor'], ['AccentHover', 'AccentHoverColor'],
  ['AccentPressed', 'AccentPressedColor'], ['Success', 'SuccessColor'],
  ['Warn', 'WarnColor'], ['Danger', 'DangerColor'],
  ['AppBackground', 'Bg0Color'], ['SidebarBackground', 'Bg1Color'],
  ['AccentBrush', 'AccentColor'], ['ForegroundBrush', 'FgColor'], ['MutedBrush', 'MutedColor'],
];


/* ------------------------------------------------------------------ emit -- */

const RULE = '    <!-- =============================================================== -->';

function emit(theme, shell = 'wpf') {
  const L = LEGACY[theme];
  const out = [];

  // The only dialect difference that matters. Avalonia takes the same
  // #AARRGGBB literals, the same Color and SolidColorBrush elements and the
  // same StaticResource references — so one generator serves both shells, and
  // a token cannot mean one thing on Windows and another everywhere else.
  if (shell === 'avalonia') {
    out.push('<ResourceDictionary xmlns="https://github.com/avaloniaui"');
    out.push('                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">');
  } else {
    out.push('<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"');
    out.push('                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">');
  }
  out.push('<!--');
  out.push(`    ${cap(theme)} palette.`);
  out.push('');
  out.push('    GENERATED FILE. Do not edit by hand — the next run overwrites it.');
  out.push('        node docs/design/tokens/build-palettes.mjs');
  out.push('');
  out.push('    Source of truth: docs/design/tokens/tokens.json');
  out.push('    Contrast gate:   node docs/design/tokens/check-contrast.mjs');
  out.push('');
  out.push('    Only colours live here. Everything structural — styles, templates,');

  if (shell === 'avalonia') {
    out.push('    icon glyphs, spacing, text sizes — is in the views, which refer to');
    out.push('    these keys by name. A palette therefore only has to supply the');
    out.push('    same key set, which PaletteParityTests enforces: a key missing');
    out.push('    from one palette is an invisible control after a theme switch.');
  } else {
    out.push('    icon glyphs, spacing, text sizes — is in Theme.xaml, which refers');
    out.push('    to these keys by name. A palette therefore only has to supply the');
    out.push('    same key set, which PaletteParityTests enforces.');
  }

  out.push('-->');

  const section = (title) => {
    out.push('');
    out.push(RULE);
    out.push(...block(title));
    out.push(RULE);
  };

  const entries = [...roles(theme), ...INVARIANT];

  section('R O L E S : the semantic layer. New and migrated code uses these.');

  for (const entry of entries) {
    if (entry[0] === '@section') {
      out.push('');
      out.push(...block(entry[1]));
      continue;
    }
    const [key, val, note] = entry;
    out.push(
      `    <Color x:Key="${key}Color">${wpf(val)}</Color>` +
      (note ? `   <!-- ${safe(note)} -->` : '')
    );
  }

  out.push('');
  for (const entry of entries) {
    if (entry[0] === '@section') continue;
    out.push(
      `    <SolidColorBrush x:Key="${entry[0]}"`.padEnd(52) +
      ` Color="{StaticResource ${entry[0]}Color}" />`
    );
  }

  section(
    'L E G A C Y : the original key set, at its exact pre-migration value. ' +
    'Purely additive, so nothing on screen changes until a usage is repointed ' +
    'at a role above. Delete an entry when its last usage has migrated.'
  );

  for (const [key, val, note] of L.colors) {
    out.push(`    <Color x:Key="${key}">${val}</Color>` + (note ? `   <!-- ${safe(note)} -->` : ''));
  }

  out.push('');
  for (const [brush, colour] of LEGACY_BRUSHES) {
    out.push(`    <SolidColorBrush x:Key="${brush}"`.padEnd(52) +
             ` Color="{StaticResource ${colour}}" />`);
  }

  out.push('');
  for (const [key, val] of L.literals) {
    out.push(`    <SolidColorBrush x:Key="${key}"`.padEnd(52) + ` Color="${val}" />`);
  }
  out.push(`    <SolidColorBrush x:Key="EnvBadgeStroke"`.padEnd(52) +
           ` Color="${L.envStroke}" />`);

  out.push('');
  out.push('</ResourceDictionary>');
  return out.join('\r\n') + '\r\n';
}

/* ------------------------------------------------------------------- run -- */

const check = process.argv.includes('--check');
let stale = 0;

// Both shells, from the one token file. Generating the Avalonia palettes by
// hand from the WPF ones would be a second copy to keep in step, which is the
// failure this generator exists to prevent.
const SHELLS = [
  { shell: 'wpf',      dir: ['MirrorHub.App', 'Resources'],      ext: 'xaml' },
  { shell: 'avalonia', dir: ['MirrorHub.UI.Avalonia', 'Themes'], ext: 'axaml' },
];

for (const { shell, dir, ext } of SHELLS) {
  for (const theme of Object.keys(LEGACY)) {
    const name = `Palette.${cap(theme)}.${ext}`;
    const path = join(repo, ...dir, name);
    const next = emit(theme, shell);

    if (check) {
      let current = null;
      try { current = readFileSync(path, 'utf8'); } catch { /* missing counts as stale */ }

      if (current !== next) { stale++; console.error(`STALE  ${path}`); }
      else console.log(`ok     ${shell}/${name}`);
    } else {
      writeFileSync(path, next, 'utf8');
      console.log(`wrote  ${shell}/${name}  (${(next.match(/x:Key=/g) || []).length} keys)`);
    }
  }
}

if (check && stale) {
  console.error('\nPalettes are out of date. Run: node docs/design/tokens/build-palettes.mjs');
  process.exit(1);
}
