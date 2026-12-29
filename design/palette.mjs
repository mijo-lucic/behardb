// BeharDB palette: source of truth for tokens.json, with a WCAG contrast check.
import { writeFileSync, mkdirSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));

// name: [light, dark, usage]
export const colors = {
  // --- brand scale (same in both themes) ---
  'blossom-100': ['#F8DDE5', '#F8DDE5', 'Palest blossom tint. Selection and highlight grounds in light theme.'],
  'blossom-300': ['#E88BA6', '#E88BA6', 'Open petal. Accent on dark surfaces; the single coloured petal of the mark on dark.'],
  'blossom-500': ['#C4476A', '#C4476A', 'Blossom core, the identity colour. Logo petal, cover blocks, illustration. Not for text on light.'],
  'blossom-600': ['#A93859', '#A93859', 'Deep blossom. Accent on light surfaces: links, primary buttons, focus.'],
  'blossom-800': ['#5E1F33', '#5E1F33', 'Blossom shadow. Pressed states and accent grounds in dark theme.'],
  'bark-950': ['#1B171A', '#1B171A', 'Darkest branch. App ground in dark theme, ink of the mark.'],
  'bark-900': ['#231E22', '#231E22', 'Branch. Panels in dark theme, app icon tile.'],
  'bark-800': ['#2E272C', '#2E272C', 'Raised surfaces in dark theme.'],
  'bark-600': ['#5E525A', '#5E525A', 'Weathered bark. Muted text on light surfaces.'],
  'bark-400': ['#9A8E95', '#9A8E95', 'Dry twig. Decorative neutral, disabled glyphs.'],
  'petal-50': ['#FBF7F8', '#FBF7F8', 'Petal white. App ground in light theme.'],
  'petal-100': ['#F3ECEE', '#F3ECEE', 'Petal shade. Panels in light theme, text on dark.'],
  'petal-200': ['#E3D7DB', '#E3D7DB', 'Petal edge. Hairline borders in light theme.'],
  'sprout-300': ['#9CC48D', '#9CC48D', 'New leaf, light. Success on dark surfaces.'],
  'sprout-600': ['#3F6B35', '#3F6B35', 'New leaf, deep. Success on light surfaces; secondary identity colour.'],
  'pollen-400': ['#E3B95C', '#E3B95C', 'Stamen gold. Centre of the mark; warning on dark surfaces.'],
  'pollen-700': ['#815B10', '#815B10', 'Dark pollen. Warning text on light surfaces.'],
  'sky-300': ['#8FB8DD', '#8FB8DD', 'Spring sky, light. Info on dark surfaces.'],
  'sky-600': ['#2F6593', '#2F6593', 'Spring sky, deep. Info on light surfaces.'],
  'ember-300': ['#F08A6E', '#F08A6E', 'Error on dark surfaces. Orange-red, kept apart from blossom by hue and by always carrying an icon or label.'],
  'ember-600': ['#B5391F', '#B5391F', 'Error on light surfaces.'],

  // --- semantic (theme-aware) ---
  'surface-app': ['#FBF7F8', '#1B171A', 'Window background. Ground for text and text-muted.'],
  'surface-panel': ['#F3ECEE', '#231E22', 'Object tree, toolbars, status bar. Ground for text and text-muted.'],
  'surface-raised': ['#FFFFFF', '#2E272C', 'Editors, grids, dialogs, inputs. Ground for text and text-muted.'],
  'border': ['#E3D7DB', '#3F363D', 'Hairlines between regions and grid lines. Decorative; not for control outlines.'],
  'border-strong': ['#8E8088', '#84787F', 'Outlines of inputs and buttons (3:1 on every surface).'],
  'text': ['#1F1A1E', '#F3ECEE', 'Primary text on surface-app, surface-panel, surface-raised and accent-subtle.'],
  'text-muted': ['#5E525A', '#B3A7AE', 'Secondary text, captions and placeholders on the three surfaces.'],
  'accent': ['#A93859', '#E88BA6', 'Primary buttons, links, selected tab, focus ring. Text-safe on the three surfaces.'],
  'accent-hover': ['#8F2E4A', '#F0A3B9', 'Hover and pressed state of accent.'],
  'on-accent': ['#FFFFFF', '#1F1A1E', 'Text and icons on accent and accent-hover.'],
  'accent-subtle': ['#F8DDE5', '#4A2734', 'Selected row or tree item, current-line highlight. Ground for text.'],
  'success': ['#3F6B35', '#9CC48D', 'Connected state, committed, rows affected. Text-safe on the three surfaces.'],
  'warning': ['#815B10', '#E3B95C', 'Open transaction, row limit reached. Text-safe on the three surfaces.'],
  'danger': ['#B5391F', '#F08A6E', 'Query errors, destructive actions, production marker. Text-safe on the three surfaces.'],
  'info': ['#2F6593', '#8FB8DD', 'Neutral notices and server messages. Text-safe on the three surfaces.'],
};

// Colour schemes the user can choose in the app. Each gives the semantic tokens of the interface (surfaces,
// text, borders, accent) in its own hue, for both themes; the brand scale, the status colours and the mark stay
// as above. fluent: the accent given to Fluent for its controls (in dark theme Fluent lightens it, so it gets a
// mid shade) and the window ground. Behar is the default and takes the semantic tokens above unchanged.
const semanticNames = ['surface-app', 'surface-panel', 'surface-raised', 'border', 'border-strong', 'text', 'text-muted',
  'accent', 'accent-hover', 'on-accent', 'accent-subtle'];
// name: [light, dark]
const scheme = (name, tokens, fluent) => ({ name, tokens, fluent });
export const schemes = {
  behar: scheme('Behar', Object.fromEntries(semanticNames.map(n => [n, colors[n].slice(0, 2)])),
    { light: '#A93859', dark: '#C4476A' }),
  ocean: scheme('Ocean', {
    'surface-app': ['#F6F8FB', '#14181E'],
    'surface-panel': ['#ECF0F5', '#1A1F26'],
    'surface-raised': ['#FFFFFF', '#232A33'],
    'border': ['#D6DEE8', '#333C47'],
    'border-strong': ['#7D8A99', '#77838F'],
    'text': ['#18202A', '#E9EEF4'],
    'text-muted': ['#4F5B69', '#A6B1BD'],
    'accent': ['#2459A6', '#7FB0EE'],
    'accent-hover': ['#1D4A8C', '#9CC2F3'],
    'on-accent': ['#FFFFFF', '#10161D'],
    'accent-subtle': ['#DCE8F8', '#1F3550'],
  }, { light: '#2459A6', dark: '#3A78C9' }),
  rose: scheme('Rose', {
    'surface-app': ['#FCF7F7', '#1C1617'],
    'surface-panel': ['#F6ECED', '#241C1E'],
    'surface-raised': ['#FFFFFF', '#2F2528'],
    'border': ['#EAD6D8', '#42353A'],
    'border-strong': ['#93797D', '#8A787D'],
    'text': ['#221A1B', '#F5ECEE'],
    'text-muted': ['#645054', '#B9A6AB'],
    'accent': ['#B3263D', '#F48A98'],
    'accent-hover': ['#962033', '#F7A5B0'],
    'on-accent': ['#FFFFFF', '#201416'],
    'accent-subtle': ['#FBDDE1', '#4F2329'],
  }, { light: '#B3263D', dark: '#D53A4F' }),
  forest: scheme('Forest', {
    'surface-app': ['#F6F9F6', '#141A16'],
    'surface-panel': ['#EBF1EC', '#1A211C'],
    'surface-raised': ['#FFFFFF', '#232C25'],
    'border': ['#D3DFD5', '#334036'],
    'border-strong': ['#788B7C', '#758579'],
    'text': ['#18211A', '#E8F0EA'],
    'text-muted': ['#4E5D51', '#A5B4A9'],
    'accent': ['#2E7046', '#7CC795'],
    'accent-hover': ['#255C39', '#98D5AC'],
    'on-accent': ['#FFFFFF', '#0F1A13'],
    'accent-subtle': ['#D9EDDF', '#1F3A28'],
  }, { light: '#2E7046', dark: '#3F9460' }),
  slate: scheme('Slate', {
    'surface-app': ['#F7F7F8', '#161718'],
    'surface-panel': ['#EDEEF0', '#1C1D20'],
    'surface-raised': ['#FFFFFF', '#26272B'],
    'border': ['#D9DBDF', '#37393E'],
    'border-strong': ['#80848C', '#7D8088'],
    'text': ['#1B1C1F', '#ECEDEF'],
    'text-muted': ['#55585F', '#AAADB3'],
    'accent': ['#4A5568', '#B3BBC8'],
    'accent-hover': ['#3C4555', '#C7CDD7'],
    'on-accent': ['#FFFFFF', '#16181B'],
    'accent-subtle': ['#E2E5EA', '#343941'],
  }, { light: '#4A5568', dark: '#6B7688' }),
};
// The full token table of a scheme: its semantic tokens over the shared ones.
const schemeColors = id => ({
  ...colors,
  ...Object.fromEntries(Object.entries(schemes[id].tokens).map(([n, [light, dark]]) => [n, [light, dark, colors[n][2]]])),
});

const lum = hex => {
  const [r, g, b] = [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16) / 255)
    .map(c => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
};
export const contrast = (a, b) => {
  const [hi, lo] = [lum(a), lum(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
};

const surfaces = ['surface-app', 'surface-panel', 'surface-raised'];
const pairs = [
  ...['text', 'text-muted', 'accent', 'success', 'warning', 'danger', 'info'].flatMap(fg => surfaces.map(bg => [fg, bg, 4.5])),
  ['on-accent', 'accent', 4.5], ['on-accent', 'accent-hover', 4.5], ['text', 'accent-subtle', 4.5],
  ...surfaces.map(bg => ['border-strong', bg, 3]),
  ...surfaces.map(bg => ['accent', bg, 3]),
];

let failures = 0;
for (const id of Object.keys(schemes)) {
  const table = schemeColors(id);
  for (const [theme, index] of [['light', 0], ['dark', 1]]) {
    for (const [fg, bg, min] of pairs) {
      const ratio = contrast(table[fg][index], table[bg][index]);
      if (ratio < min) {
        failures++;
        console.log(`FAIL ${id} ${theme} ${fg} on ${bg}: ${ratio.toFixed(2)} < ${min}`);
      }
    }
  }
}
// Fixed brand pairs used by the logo and cover.
for (const [fg, bg, min, why] of [
  ['#C4476A', '#FBF7F8', 3, 'blossom-500 petal on petal-50'],
  ['#E88BA6', '#231E22', 3, 'blossom-300 petal on bark-900'],
  ['#1B171A', '#FBF7F8', 3, 'ink petals on petal-50'],
  ['#F3ECEE', '#231E22', 3, 'petal-100 petals on bark-900'],
  ['#E3B95C', '#231E22', 3, 'pollen centre on bark-900'],
]) {
  const ratio = contrast(fg, bg);
  if (ratio < min) { failures++; console.log(`FAIL ${why}: ${ratio.toFixed(2)} < ${min}`); }
}
console.log(failures ? `${failures} contrast failures` : `all ${pairs.length * 2 * Object.keys(schemes).length + 5} contrast checks pass`);

const tokens = {
  name: 'BeharDB',
  version: 1,
  color: {
    themes: [{ id: 'light', name: 'Light' }, { id: 'dark', name: 'Dark' }],
    tokens: Object.entries(colors).map(([name, [light, dark, usage]]) => ({ name, value: { light, dark }, usage })),
  },
  type: {
    fonts: [],
    families: {
      sans: 'Inter, "Segoe UI Variable", "Segoe UI", system-ui, sans-serif',
      mono: '"Cascadia Code", "JetBrains Mono", Consolas, monospace',
    },
    groups: [
      { name: 'Interface', family: 'sans', styles: [
        { name: 'display', fontSize: '28px', lineHeight: '34px', fontWeight: 650, letterSpacing: '-0.01em' },
        { name: 'title', fontSize: '18px', lineHeight: '24px', fontWeight: 600 },
        { name: 'body', fontSize: '14px', lineHeight: '20px', fontWeight: 400 },
        { name: 'body-strong', fontSize: '14px', lineHeight: '20px', fontWeight: 600 },
        { name: 'caption', fontSize: '12px', lineHeight: '16px', fontWeight: 400 },
      ] },
      { name: 'Data', family: 'mono', styles: [
        { name: 'code', fontSize: '13px', lineHeight: '20px', fontWeight: 400 },
        { name: 'grid', fontSize: '12px', lineHeight: '18px', fontWeight: 400 },
      ] },
    ],
  },
  spacing: { tokens: [
    { name: 'space-1', value: '4px', usage: 'Gap between an icon and its label; grid cell padding.' },
    { name: 'space-2', value: '8px', usage: 'Gap between buttons in a toolbar; padding inside controls.' },
    { name: 'space-3', value: '12px', usage: 'Gap between form rows.' },
    { name: 'space-4', value: '16px', usage: 'Panel padding.' },
    { name: 'space-6', value: '24px', usage: 'Dialog padding; gap between sections.' },
  ] },
  radius: { tokens: [
    { name: 'radius-sm', value: '3px', usage: 'Badges, grid cell selection.' },
    { name: 'radius-md', value: '6px', usage: 'Buttons, inputs, tabs.' },
    { name: 'radius-lg', value: '10px', usage: 'Dialogs, cards, the app icon tile at small sizes.' },
  ] },
};

const out = join(here, 'project', 'tokens.json');
mkdirSync(dirname(out), { recursive: true });
writeFileSync(out, JSON.stringify(tokens, null, 2));

// --- Avalonia resources for the app: one brush per token, per theme, plus the mark ---
const pascal = name => name.split('-').map(p => p[0].toUpperCase() + p.slice(1)).join('');
const PETAL = 'M0,-10 C-5,-14 -13,-21 -13,-30 C-13,-38 -7.5,-43 0,-43 C7.5,-43 13,-38 13,-30 C13,-21 5,-14 0,-10 Z';
const mark = (petal, accent, centre) => [
  '      <DrawingImage x:Key="BeharMarkImage">',
  '        <DrawingGroup>',
  ...[72, 144, 216, 288].map(angle =>
    `          <DrawingGroup><DrawingGroup.Transform><RotateTransform Angle="${angle}" /></DrawingGroup.Transform><GeometryDrawing Brush="${petal}" Geometry="${PETAL}" /></DrawingGroup>`),
  `          <GeometryDrawing Brush="${accent}" Geometry="${PETAL}" />`,
  `          <GeometryDrawing Brush="${centre}"><GeometryDrawing.Geometry><EllipseGeometry Center="0,0" RadiusX="5.5" RadiusY="5.5" /></GeometryDrawing.Geometry></GeometryDrawing>`,
  '        </DrawingGroup>',
  '      </DrawingImage>',
].join('\n');
const themeDictionary = (table, key, index, markXaml) => [
  `    <ResourceDictionary x:Key="${key}">`,
  ...Object.entries(table).map(([name, value]) =>
    `      <SolidColorBrush x:Key="Behar${pascal(name)}Brush" Color="${value[index]}" />`),
  markXaml,
  '    </ResourceDictionary>',
].join('\n');
const colorsDir = join(here, '..', 'src', 'BeharDB.App', 'Themes', 'Colors');
mkdirSync(colorsDir, { recursive: true });
for (const [id, { name }] of Object.entries(schemes)) {
  const table = schemeColors(id);
  const axaml = `<ResourceDictionary xmlns="https://github.com/avaloniaui"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <!-- Generated by design/palette.mjs. Do not edit by hand: change the palette there and run it. -->
  <!-- Colour scheme ${name}: a brush per token for both themes, and the mark. -->
  <ResourceDictionary.ThemeDictionaries>
${themeDictionary(table, 'Light', 0, mark('#1B171A', '#C4476A', '#E3B95C'))}
${themeDictionary(table, 'Dark', 1, mark('#F3ECEE', '#E88BA6', '#E3B95C'))}
  </ResourceDictionary.ThemeDictionaries>
</ResourceDictionary>
`;
  writeFileSync(join(colorsDir, `${pascal(id)}.axaml`), axaml);
}

// The list of schemes for the app: the swatch shown in the menu (the mid accent), and the accent and window
// ground given to Fluent in each theme.
const csharp = `// <auto-generated>Generated by design/palette.mjs. Do not edit by hand: change the palette there and run it.</auto-generated>
using System.Collections.Generic;
using Avalonia.Media;

namespace BeharDB.App.Services;

public static partial class ColorSchemes
{
    /// <summary>Every colour scheme, the default first.</summary>
    public static IReadOnlyList<ColorScheme> All { get; } =
    [
${Object.entries(schemes).map(([id, { name, tokens, fluent }]) => [
  `        new("${id}", "${name}", Color.Parse("${fluent.dark}"),`,
  `            Light: new(Color.Parse("${fluent.light}"), Color.Parse("${tokens['surface-app'][0]}")),`,
  `            Dark: new(Color.Parse("${fluent.dark}"), Color.Parse("${tokens['surface-app'][1]}"))),`,
].join('\n')).join('\n')}
    ];
}
`;
writeFileSync(join(here, '..', 'src', 'BeharDB.App', 'Services', 'ColorSchemes.g.cs'), csharp);

process.exitCode = failures ? 1 : 0;
