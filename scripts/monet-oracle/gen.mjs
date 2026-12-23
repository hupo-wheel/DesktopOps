// 生成 Monet 取色黄金向量。依赖官方 @material/material-color-utilities@0.3.0：
//   npm i @material/material-color-utilities@0.3.0
//   node scripts/monet-oracle/gen.mjs
// 可用 MCU_PKG 指定已解压包目录（含 index.js）。结果写入 Core 测试 Fixtures 目录。
import { writeFileSync, mkdirSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(here, '..', '..');
const pkgDir = process.env.MCU_PKG ?? resolve(here, 'node_modules', '@material', 'material-color-utilities');
const outDir = resolve(repoRoot, 'tests', 'DesktopOps.Core.Tests', 'Design', 'MaterialColor', 'Fixtures');
const mcu = await import(pathToFileURL(resolve(pkgDir, 'index.js')).href);

const RNG_SEED = 0x9E3779B9;

// 与 C# DeterministicRandom 一致的 mulberry32；每次量化前重置，保证可复现。
function mulberry32(seed) {
  let a = seed >>> 0;
  return function () {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t = (t + Math.imul(t ^ (t >>> 7), t | 61)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function resetRandom() {
  Math.random = mulberry32(RNG_SEED);
}

const ROLE_ORDER = [
  'Primary', 'OnPrimary', 'PrimaryContainer', 'OnPrimaryContainer',
  'Secondary', 'OnSecondary', 'SecondaryContainer', 'OnSecondaryContainer',
  'Tertiary', 'OnTertiary', 'TertiaryContainer', 'OnTertiaryContainer',
  'Error', 'OnError', 'ErrorContainer', 'OnErrorContainer',
  'Background', 'OnBackground', 'Surface', 'OnSurface',
  'SurfaceVariant', 'OnSurfaceVariant', 'Outline', 'OutlineVariant',
  'InverseSurface', 'InverseOnSurface', 'InversePrimary', 'Scrim', 'Shadow',
  'SurfaceDim', 'SurfaceBright',
  'SurfaceContainerLowest', 'SurfaceContainerLow', 'SurfaceContainer',
  'SurfaceContainerHigh', 'SurfaceContainerHighest',
  'SurfaceTint',
  'PrimaryFixed', 'PrimaryFixedDim', 'OnPrimaryFixed', 'OnPrimaryFixedVariant',
  'SecondaryFixed', 'SecondaryFixedDim', 'OnSecondaryFixed', 'OnSecondaryFixedVariant',
  'TertiaryFixed', 'TertiaryFixedDim', 'OnTertiaryFixed', 'OnTertiaryFixedVariant',
];

const SCHEME_CLASSES = {
  TonalSpot: 'SchemeTonalSpot',
  Neutral: 'SchemeNeutral',
  Vibrant: 'SchemeVibrant',
  Expressive: 'SchemeExpressive',
  Fidelity: 'SchemeFidelity',
  Content: 'SchemeContent',
  Rainbow: 'SchemeRainbow',
  FruitSalad: 'SchemeFruitSalad',
  Monochrome: 'SchemeMonochrome',
};

function readScheme(variant, argb, isDark, contrastLevel) {
  const SchemeClass = mcu[SCHEME_CLASSES[variant]];
  const scheme = new SchemeClass(mcu.Hct.fromInt(argb), isDark, contrastLevel);
  return ROLE_ORDER.map((role) => {
    const prop = role[0].toLowerCase() + role.slice(1);
    const value = scheme[prop];
    if (typeof value !== 'number') {
      throw new Error(`role ${role} missing on ${variant}`);
    }
    return value >>> 0;
  });
}

function buildSchemes() {
  const seeds = [
    { name: 'baseline-purple', argb: 0xFF6750A4, full: true },
    { name: 'default-blue', argb: 0xFF00639B, full: true },
    { name: 'vivid-blue', argb: 0xFF1E6FD9, full: true },
    { name: 'red', argb: 0xFFB3261E, full: true },
    { name: 'green', argb: 0xFF2E7D32, full: false },
    { name: 'gray', argb: 0xFF808080, full: false },
  ];
  const contrastLevels = [-1.0, 0.0, 0.5, 1.0];
  const variants = Object.keys(SCHEME_CLASSES);
  const cases = [];
  for (const seed of seeds) {
    const levels = seed.full ? contrastLevels : [0.0];
    for (const variant of variants) {
      for (const isDark of [false, true]) {
        for (const contrastLevel of levels) {
          cases.push({
            seed: seed.name,
            variant,
            isDark,
            contrastLevel,
            roles: readScheme(variant, seed.argb, isDark, contrastLevel),
          });
        }
      }
    }
  }
  return { roleOrder: ROLE_ORDER, seeds: seeds.map(({ name, argb }) => ({ name, argb })), cases };
}

function buildScoreFixture() {
  const cases = [
    {
      name: 'balanced',
      desired: 4,
      filter: true,
      colors: [
        [0xFF6750A4, 40], [0xFF00639B, 30], [0xFF2E7D32, 20],
        [0xFFEF6C00, 15], [0xFF8D6E63, 10], [0xFF9E9E9E, 25],
      ],
    },
    {
      name: 'muted-vs-vivid',
      desired: 4,
      filter: true,
      colors: [
        [0xFF7A8A9A, 60], [0xFF1E6FD9, 25], [0xFF9A9A9A, 50], [0xFF1050A0, 15],
      ],
    },
    {
      name: 'single-hue',
      desired: 4,
      filter: true,
      colors: [
        [0xFFD32F2F, 30], [0xFFB3261E, 25], [0xFFE57373, 20], [0xFF8E1B1B, 10],
      ],
    },
    {
      name: 'unfiltered',
      desired: 6,
      filter: false,
      colors: [
        [0xFF808080, 50], [0xFFFFFFFF, 20], [0xFF000000, 20], [0xFF1E6FD9, 10],
      ],
    },
    {
      name: 'rich-eight',
      desired: 8,
      filter: true,
      colors: [
        [0xFFD32F2F, 12], [0xFF1976D2, 11], [0xFF388E3C, 10], [0xFFFBC02D, 9],
        [0xFF7B1FA2, 8], [0xFF00838F, 7], [0xFFE64A19, 6], [0xFF5D4037, 5],
        [0xFF757575, 20], [0xFFE0E0E0, 20],
      ],
    },
  ];
  return {
    cases: cases.map((c) => {
      const map = new Map(c.colors.map(([argb, population]) => [argb >>> 0, population]));
      const expected = mcu.Score.score(map, { desired: c.desired, filter: c.filter }).map((v) => v >>> 0);
      return { ...c, colors: c.colors.map(([argb, population]) => ({ argb: argb >>> 0, population })), expected };
    }),
  };
}

function expandBlocks(blocks) {
  const pixels = [];
  for (const [argb, count] of blocks) {
    for (let i = 0; i < count; i++) pixels.push(argb >>> 0);
  }
  return pixels;
}

function buildMosaic(w, h) {
  const palette = [
    0xFF6750A4, 0xFF00639B, 0xFF2E7D32, 0xFFEF6C00,
    0xFF8D6E63, 0xFF9E9E9E, 0xFF263238, 0xFFF5F5F5, 0xFFB3261E,
  ];
  const pixels = [];
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const idx = Math.floor(((x * 3 + y * 5) % 23) / 23 * palette.length) % palette.length;
      pixels.push(palette[idx] >>> 0);
    }
  }
  return pixels;
}

function buildKeyColorsFixture() {
  const cases = [
    { name: 'blocks', pixels: expandBlocks([[0xFF6750A4, 120], [0xFF00639B, 80], [0xFF2E7D32, 60], [0xFFEF6C00, 40], [0xFF8D6E63, 30], [0xFF9E9E9E, 50], [0xFF263238, 40], [0xFFFFF59D, 30]]) },
    { name: 'mosaic', pixels: buildMosaic(24, 24) },
    { name: 'grayscale', pixels: expandBlocks([[0xFF808080, 60], [0xFF000000, 20], [0xFFFFFFFF, 20]]) },
    { name: 'transparent', pixels: [0x00FF0000, 0xFF1E6FD9, 0x80FF0000, 0xFF1E6FD9] },
  ];
  return {
    rngSeed: RNG_SEED,
    cases: cases.map((c) => {
      resetRandom();
      const quantized = mcu.QuantizerCelebi.quantize(c.pixels, 128);
      resetRandom();
      const ranked = mcu.Score.score(new Map(quantized), { desired: 4 }).map((v) => v >>> 0);
      return {
        name: c.name,
        pixels: c.pixels.map((p) => p >>> 0),
        quantized: [...quantized.entries()].map(([argb, count]) => [argb >>> 0, count]),
        ranked,
      };
    }),
  };
}

mkdirSync(outDir, { recursive: true });
writeFileSync(resolve(outDir, 'schemes.json'), JSON.stringify(buildSchemes()) + '\n');
writeFileSync(resolve(outDir, 'score.json'), JSON.stringify(buildScoreFixture()) + '\n');
writeFileSync(resolve(outDir, 'keycolors.json'), JSON.stringify(buildKeyColorsFixture()) + '\n');
console.log(`fixtures written to ${outDir}`);
