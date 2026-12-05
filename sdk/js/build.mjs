import { build } from 'esbuild'
import { readFileSync } from 'node:fs'

const { version } = JSON.parse(readFileSync('package.json', 'utf8'))
const common = {
  bundle: true,
  target: 'es2020',
  define: { __VERSION__: JSON.stringify(version) },
  logLevel: 'info',
}

await build({ ...common, entryPoints: ['src/index.ts'], format: 'esm', outfile: 'dist/reapdeep.esm.js' })
await build({ ...common, entryPoints: ['src/index.ts'], format: 'iife', globalName: 'reapdeep', minify: true, outfile: 'dist/reapdeep.min.js' })
await build({ ...common, entryPoints: ['src/autocapture.ts'], format: 'esm', outfile: 'dist/autocapture.js' })
await build({ ...common, entryPoints: ['src/autocapture.ts'], format: 'iife', globalName: 'ReapDeepAutocapture', minify: true, outfile: 'dist/reapdeep-autocapture.min.js' })
await build({ ...common, entryPoints: ['src/replay.ts'], format: 'esm', outfile: 'dist/replay.js' })
await build({ ...common, entryPoints: ['src/replay.ts'], format: 'iife', globalName: 'ReapDeepReplay', minify: true, outfile: 'dist/reapdeep-replay.min.js' })
