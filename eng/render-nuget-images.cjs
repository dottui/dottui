// Renders the PNG copies of the README pictures that the nuget.org README uses.
//
// Usage: mise run docs:nuget-images, or node eng/render-nuget-images.cjs from the repository root.
// Needs Node.js with Playwright and its Chromium installed.
//
// nuget.org does not show SVG images, so eng/NUGET-README.md points at PNG copies of the pictures in
// docs/public/src/images. Run this after `mise run docs:screenshots` redraws the SVGs, and commit the PNGs
// it writes to docs/public/src/images/nuget. The wordmark is drawn on the screenshots' dark background,
// so it reads the same in nuget.org's light and dark themes.
const { readFile, mkdir } = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require('playwright');

const images = path.resolve('docs/public/src/images');
const output = path.join(images, 'nuget');
const background = '#1e1e1e';

// [source SVG, output PNG, padding in CSS pixels around the picture]
const jobs = [
  ['dottui-wordmark-for-dark.svg', 'dottui-wordmark.png', 16],
  ['gallery-charts.svg', 'gallery-charts.png', 0],
  ['gallery-table-tree.svg', 'gallery-table-tree.png', 0],
  ['gallery-textmate.svg', 'gallery-textmate.png', 0],
  ['gallery-markdown.svg', 'gallery-markdown.png', 0],
  ['gallery-counter.svg', 'gallery-counter.png', 0],
];

async function main() {
  await mkdir(output, { recursive: true });
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({ deviceScaleFactor: 2 });
    for (const [source, target, padding] of jobs) {
      const svg = await readFile(path.join(images, source), 'utf8');
      const width = Number(/\bwidth="(\d+)"/.exec(svg)[1]);
      const height = Number(/\bheight="(\d+)"/.exec(svg)[1]);
      await page.setViewportSize({ width: width + 2 * padding, height: height + 2 * padding });
      await page.setContent(
        `<!doctype html><html><body style="margin:0;padding:${padding}px;background:${background}">` +
          `<div style="width:${width}px;height:${height}px">${svg}</div></body></html>`,
      );
      await page.screenshot({ path: path.join(output, target), omitBackground: false });
      console.log(`${source} -> nuget/${target}`);
    }
  } finally {
    await browser.close();
  }
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
