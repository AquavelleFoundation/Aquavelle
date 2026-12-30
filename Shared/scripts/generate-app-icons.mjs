#!/usr/bin/env node
// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors
// Native icon exports share the exact original SVG; no hand-drawn platform copy.
import { createHash } from 'node:crypto';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import sharp from 'sharp';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const brand = path.join(root, 'design/brand');
const output = path.join(brand, 'app-icons');
const check = process.argv.slice(2).includes('--check');
if (process.argv.slice(2).some(arg => arg !== '--check')) {
  throw new Error('Usage: node Shared/scripts/generate-app-icons.mjs [--check]');
}
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const source = await readFile(path.join(brand, 'aquavelle-mark.svg'));
const configBytes = await readFile(path.join(brand, 'app-icons.json'));
const config = JSON.parse(configBytes);
if (config.schema !== 1 || hash(source) !== config.sourceSha256) {
  throw new Error('The app-icon policy must identify the unchanged original SVG.');
}
const viewBox = source.toString().match(/viewBox="([\d.\s]+)"/)?.[1].trim().split(/\s+/).map(Number);
if (viewBox?.length !== 4 || viewBox.some(n => !Number.isFinite(n)) || viewBox[2] <= 0 || viewBox[3] <= 0) {
  throw new Error('The source needs a finite, positive SVG viewBox.');
}
if (!/^#[\da-f]{6}$/i.test(config.background)) throw new Error('Use an opaque RGB background.');
for (const [name, policy] of [['square', config.square], ['desktop', config.desktop], ['android', config.android]]) {
  if (!Array.isArray(policy.centre) || policy.centre.length !== 2 || policy.centre.some(n => !Number.isFinite(n))) {
    throw new Error(`${name}: a finite original-coordinate centre is required.`);
  }
}
for (const fraction of [config.square.markWidth, config.desktop.markWidth, config.desktop.plateInset,
  config.desktop.cornerRadius, config.android.legacyMarkWidth]) {
  if (!Number.isFinite(fraction) || fraction <= 0 || fraction >= 1) throw new Error('Icon fractions must be between zero and one.');
}
const android = config.android;
if (![android.foregroundDp, android.safeCircleDp, android.markWidthDp].every(n => Number.isFinite(n) && n > 0)
  || android.safeCircleDp > android.foregroundDp || android.markWidthDp > android.safeCircleDp) {
  throw new Error('Android foreground and safe circle dimensions are invalid.');
}
// A convex polygon fits the protected circle when all vertices fit. Uniform scale
// and the enclosing-circle centre retain the entire original, including its tail.
const points = [...source.toString().matchAll(/<polygon points="([^"]+)"/g)]
  .flatMap(match => match[1].trim().split(/\s+/).map(pair => pair.split(',').map(Number)));
if (points.length === 0 || points.some(point => point.length !== 2 || point.some(n => !Number.isFinite(n)))) {
  throw new Error('Expected the original polygon logo.');
}
const safeScale = android.markWidthDp / viewBox[2];
if (points.some(([x, y]) => Math.hypot(x - android.centre[0], y - android.centre[1]) * safeScale >= android.safeCircleDp / 2)) {
  throw new Error('The unchanged Android logo must fit inside the protected circle.');
}
const originalRaster = await sharp(source, { density: 144 }).png().toBuffer();
const pngOptions = { compressionLevel: 9, adaptiveFiltering: false, palette: false };
const exports = new Map();

async function render(size, fraction, centre, background) {
  const width = Math.round(size * fraction);
  const height = Math.round(width * viewBox[3] / viewBox[2]);
  const scale = width / viewBox[2];
  const left = Math.round(size / 2 - (centre[0] - viewBox[0]) * scale);
  const top = Math.round(size / 2 - (centre[1] - viewBox[1]) * scale);
  if (left < 0 || top < 0 || left + width > size || top + height > size) throw new Error('The complete logo must fit the export.');
  const mark = await sharp(originalRaster).resize(width, height, { fit: 'fill' }).png(pngOptions).toBuffer();
  return sharp(background).composite([{ input: mark, left, top }]).png(pngOptions).toBuffer();
}
const opaque = size => ({ create: { width: size, height: size, channels: 4, background: config.background } });
const clear = size => ({ create: { width: size, height: size, channels: 4, background: '#00000000' } });
const desktopCache = new Map();
async function desktopPng(size) {
  if (!desktopCache.has(size)) {
    const inset = size * config.desktop.plateInset;
    const width = size - 2 * inset;
    const plate = Buffer.from(`<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}"><rect x="${inset}" y="${inset}" width="${width}" height="${width}" rx="${width * config.desktop.cornerRadius}" fill="${config.background}"/></svg>`);
    desktopCache.set(size, await render(size, config.desktop.markWidth, config.desktop.centre, plate));
  }
  return desktopCache.get(size);
}
exports.set('app-icon.png', await desktopPng(1024));
exports.set('ios/Assets.xcassets/Contents.json', Buffer.from(JSON.stringify({ info: { author: 'xcode', version: 1 } }, null, 2) + '\n'));
const squareIcon = await sharp(await render(1024, config.square.markWidth, config.square.centre, opaque(1024)))
  .removeAlpha().png(pngOptions).toBuffer();
exports.set('ios/Assets.xcassets/AppIcon.appiconset/AppIcon-1024.png', squareIcon);
// One generated Watch branding output, from the same unchanged master/policy.
// Native Xcode references this Shared catalog directly; no editable App copy.
exports.set('watchos/Assets.xcassets/Contents.json', Buffer.from(JSON.stringify({ info: { author: 'xcode', version: 1 } }, null, 2) + '\n'));
exports.set('watchos/Assets.xcassets/AppIcon.appiconset/AppIcon-1024.png', squareIcon);
exports.set('watchos/Assets.xcassets/AppIcon.appiconset/Contents.json', Buffer.from(JSON.stringify({
  images: [{ filename: 'AppIcon-1024.png', idiom: 'universal', platform: 'watchos', size: '1024x1024' }],
  info: { author: 'xcode', version: 1 },
}, null, 2) + '\n'));
exports.set('ios/Assets.xcassets/AppIcon.appiconset/Contents.json', Buffer.from(JSON.stringify({
  images: [{ filename: 'AppIcon-1024.png', idiom: 'universal', platform: 'ios', size: '1024x1024' }],
  info: { author: 'xcode', version: 1 },
}, null, 2) + '\n'));

// PNG entries support all modern Windows versions; the directory retains small
// native sizes so Explorer and the taskbar do not have to scale a giant bitmap.
const icoSizes = [16, 24, 32, 48, 64, 128, 256];
const icoImages = await Promise.all(icoSizes.map(desktopPng));
const icoHeader = Buffer.alloc(6 + icoSizes.length * 16);
icoHeader.writeUInt16LE(1, 2); icoHeader.writeUInt16LE(icoSizes.length, 4);
let offset = icoHeader.length;
icoImages.forEach((bytes, index) => {
  const entry = 6 + index * 16;
  icoHeader[entry] = icoSizes[index] % 256; icoHeader[entry + 1] = icoSizes[index] % 256;
  icoHeader.writeUInt16LE(1, entry + 4); icoHeader.writeUInt16LE(32, entry + 6);
  icoHeader.writeUInt32LE(bytes.length, entry + 8); icoHeader.writeUInt32LE(offset, entry + 12);
  offset += bytes.length;
});
exports.set('app-icon.ico', Buffer.concat([icoHeader, ...icoImages]));

const icnsTypes = [['icp4', 16], ['icp5', 32], ['icp6', 64], ['ic07', 128], ['ic08', 256],
  ['ic09', 512], ['ic10', 1024], ['ic11', 32], ['ic12', 64], ['ic13', 256], ['ic14', 512]];
const chunks = [];
for (const [type, size] of icnsTypes) {
  const png = await desktopPng(size);
  const header = Buffer.alloc(8); header.write(type, 0, 4, 'ascii'); header.writeUInt32BE(png.length + 8, 4);
  chunks.push(header, png);
}
const icnsHeader = Buffer.alloc(8); icnsHeader.write('icns', 0, 4, 'ascii');
icnsHeader.writeUInt32BE(8 + chunks.reduce((total, chunk) => total + chunk.length, 0), 4);
exports.set('app-icon.icns', Buffer.concat([icnsHeader, ...chunks]));

exports.set('android/values/app_icon.xml', Buffer.from(
  `<?xml version="1.0" encoding="utf-8"?>\n<resources>\n  <color name="ic_launcher_background">${config.background}</color>\n</resources>\n`));
for (const [density, factor] of [['mdpi', 1], ['hdpi', 1.5], ['xhdpi', 2], ['xxhdpi', 3], ['xxxhdpi', 4]]) {
  const legacySize = Math.round(48 * factor);
  const foregroundSize = Math.round(android.foregroundDp * factor);
  exports.set(`android/mipmap-${density}/ic_launcher.png`,
    await render(legacySize, android.legacyMarkWidth, android.centre, opaque(legacySize)));
  exports.set(`android/mipmap-${density}/ic_launcher_foreground.png`,
    await render(foregroundSize, android.markWidthDp / android.foregroundDp, android.centre, clear(foregroundSize)));
}
const manifest = {
  schema: 1, sourceSha256: hash(source), policySha256: hash(configBytes),
  renderer: { sharp: sharp.versions.sharp, vips: sharp.versions.vips },
  files: [...exports].map(([file, bytes]) => ({ file, bytes: bytes.length, sha256: hash(bytes) })),
};
exports.set('manifest.json', Buffer.from(JSON.stringify(manifest, null, 2) + '\n'));
const drift = [];
for (const [file, bytes] of exports) {
  const target = path.join(output, file);
  if (check) {
    try { if (!(await readFile(target)).equals(bytes)) drift.push(file); }
    catch (error) { if (error.code === 'ENOENT') drift.push(file); else throw error; }
  } else {
    await mkdir(path.dirname(target), { recursive: true });
    await writeFile(target, bytes);
  }
}
if (drift.length) throw new Error(`App-icon exports need regeneration: ${drift.join(', ')}`);
console.log(`${check ? 'Checked' : 'Generated'} ${exports.size} app-icon files from the unchanged original SVG.`);
