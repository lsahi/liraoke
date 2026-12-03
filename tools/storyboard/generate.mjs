import { readFile, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const layers = ['Background', 'Fail', 'Pass', 'Foreground'];
const origins = ['TopLeft', 'TopCentre', 'TopRight', 'CentreLeft', 'Centre', 'CentreRight', 'BottomLeft', 'BottomCentre', 'BottomRight'];
const commands = {
  move: ['M', 2], moveX: ['MX', 1], moveY: ['MY', 1], fade: ['F', 1],
  scale: ['S', 1], vectorScale: ['V', 2], rotate: ['R', 1], colour: ['C', 3],
};

function check(condition, message) {
  if (!condition) throw new TypeError(message);
}

export async function generate(design, data = {}) {
  const objects = [];
  function sprite(path, { layer = 'Foreground', origin = 'Centre', x = 320, y = 240 } = {}) {
    check(typeof path === 'string' && path.length > 0 && !/[",:\r\n]/.test(path) &&
      path.split(/[\\/]/).every(part => part && part !== '.' && part !== '..'), 'Expected a relative sprite path');
    check(layers.includes(layer) && origins.includes(origin), 'Invalid layer or origin');
    check(Number.isFinite(x) && Number.isFinite(y), 'Invalid sprite coordinates');
    const lines = [`Sprite,${layer},${origin},"${path}",${x},${y}`];
    objects.push(lines);
    const api = {};
    for (const [name, [code, count]] of Object.entries(commands)) {
      api[name] = (start, end, from, to = from, easing = 0) => {
        check(Number.isSafeInteger(start) && Number.isSafeInteger(end) && end >= start, `${name}: invalid interval in milliseconds`);
        check(Number.isInteger(easing) && easing >= 0 && easing <= 34, `${name}: invalid easing`);
        const values = [from, to].flatMap(value => {
          const row = Array.isArray(value) ? value : [value];
          check(row.length === count && row.every(Number.isFinite), `${name}: expected ${count} finite values`);
          if (code === 'F') check(row.every(n => n >= 0 && n <= 1), 'fade: expected 0..1');
          if (code === 'C') check(row.every(n => Number.isInteger(n) && n >= 0 && n <= 255), 'colour: expected RGB bytes');
          return row;
        });
        lines.push(` ${[code, easing, start, end, ...values].join(',')}`);
        return api;
      };
    }
    return api;
  }
  await design({ sprite }, data);
  check(objects.length > 0 && objects.every(lines => lines.length > 1), 'Expected sprites with at least one timed command each');
  return ['[Events]', ...objects.flat(), ''].join('\r\n');
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  try {
    const [source, target, input] = process.argv.slice(2);
    check(source && target && target.toLowerCase().endsWith('.osb'), 'Usage: generate.mjs design.mjs output.osb [data.json]');
    const { default: design } = await import(pathToFileURL(resolve(source)).href);
    const data = input ? JSON.parse(await readFile(input, 'utf8')) : {};
    const script = await generate(design, data);
    await writeFile(target, script, { flag: 'wx' });
    console.log(resolve(target));
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}
