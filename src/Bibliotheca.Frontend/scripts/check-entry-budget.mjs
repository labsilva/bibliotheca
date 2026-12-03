import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { gzipSync } from 'node:zlib'

const directory = process.argv[2] ?? 'dist'
const html = readFileSync(join(directory, 'index.html'), 'utf8')
const entry = html.match(/<script\b[^>]*\bsrc="\/?(assets\/[^"]+\.js)"[^>]*>/)?.[1]
if (!entry) throw new Error('Could not find the application entry in index.html.')

const size = gzipSync(readFileSync(join(directory, entry))).length
const budget = 256 * 1024
console.log(`Entry gzip size: ${size} bytes (budget: ${budget}).`)
if (size > budget) process.exitCode = 1
