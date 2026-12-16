import { createReadStream, existsSync, lstatSync, mkdirSync, readFileSync, realpathSync, renameSync, watch, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { homedir } from 'node:os'
import { extname, join } from 'node:path'

const { version } = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8'))
// Resolve the active DSH distribution's schema library, not another package from the profile.
const installDir = process.env.DSH_INSTALL_DIR || (process.versions.electron
  ? join(process.resourcesPath, 'app.asar', 'dsh', 'node_modules', '@deepseek-ai', 'dsh') : undefined)
const installManifest = installDir && join(installDir, 'package.json')
function loadDshSchema() {
  if (!installManifest || !existsSync(installManifest)) return
  const requireDsh = createRequire(installManifest)
  let schemaPath
  try {
    schemaPath = requireDsh.resolve('@deepseek-ai/schemastery')
  } catch (error) {
    if (error.code === 'MODULE_NOT_FOUND') return
    throw error
  }
  return requireDsh(schemaPath)
}
const z = loadDshSchema()
const panelSetting = z?.boolean().default(false)
export const Config = panelSetting?.volatile ? z.object({ styleThirdPartyPanels: panelSetting.volatile() }) : undefined

const panelHeader = 'x-skinmanager-style-third-party-panels'

const types = {
  '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.gif': 'image/gif',
  '.mp4': 'video/mp4', '.webm': 'video/webm', '.m4a': 'audio/mp4'
}

function readSkin(directory) {
  const path = join(directory, 'current.json')
  if (!existsSync(path)) return { skin: null, files: new Set() }
  if (!lstatSync(path).isFile()) throw new Error('Invalid skin manifest')
  const skin = JSON.parse(readFileSync(path, 'utf8'))
  if (skin.schema !== 1 || !/^[a-f0-9]{32}$/.test(skin.revision)) throw new Error('Invalid skin revision')
  const files = new Set()
  if (skin.skinId != null) {
    for (const scheme of ['light', 'dark']) {
      for (const scene of ['home', 'conversation']) {
        const { background } = skin.styles[scheme][scene]
        for (const file of [background?.image, background?.audio]) {
          if (file == null) continue
          if (typeof file !== 'string' || !/^[a-f0-9]{64}\.[a-z0-9]+$/.test(file) || !types[extname(file)]) {
            throw new Error('Invalid skin media name')
          }
          files.add(file)
        }
      }
    }
  }
  return { skin, files }
}

function serveMedia(request, response, path) {
  const stat = lstatSync(path, { throwIfNoEntry: false })
  if (!stat?.isFile() || realpathSync(path) !== path) return response.writeHead(404).end()
  const size = stat.size
  const range = request.headers.range
  let start = 0, end = size - 1
  response.setHeader('Accept-Ranges', 'bytes')
  if (range) {
    const bytes = /^bytes=(\d*)-(\d*)$/.exec(range)
    if (bytes?.[1]) {
      start = Number(bytes[1])
      if (bytes[2]) end = Math.min(end, Number(bytes[2]))
    } else if (bytes?.[2]) start = Math.max(0, size - Number(bytes[2]))
    else start = size
    if (start > end) return response.writeHead(416, { 'Content-Range': `bytes */${size}` }).end()
    response.setHeader('Content-Range', `bytes ${start}-${end}/${size}`)
  }
  response.writeHead(range ? 206 : 200, {
    'Content-Type': types[extname(path)], 'Content-Length': end - start + 1
  })
  if (request.method === 'HEAD' || size === 0) return response.end()
  const stream = createReadStream(path, { start, end })
  response.on('close', () => stream.destroy())
  stream.on('error', error => response.destroy(error)).pipe(response)
}

export function apply(ctx, { styleThirdPartyPanels } = {}) {
  const home = process.env.DSH_HOME?.trim() || '~/.dsh'
  const path = join(home.replace(/^~(?=[/\\]|$)/, homedir()), 'skinmanager')
  mkdirSync(path, { recursive: true })
  const directory = realpathSync(path)
  const status = join(directory, 'status.json')
  const panelPreference = () => String(styleThirdPartyPanels?.get() === true)
  ctx.effect(() => {
    const waiting = new Set()
    const wake = () => { for (const resume of waiting) resume() }
    const watcher = watch(directory, (_, name) => {
      if (!name || name === 'current.json') wake()
    })
    const unregister = ctx.webServer.register({
      kind: 'prefix', path: '/skinmanager', auth: 'required',
      handler(request, response, peer) {
        response.setHeader('Cache-Control', 'no-store')
        response.setHeader('X-Content-Type-Options', 'nosniff')
        if (peer.principal.kind !== 'owner' || !['127.0.0.1', '::1', '::ffff:127.0.0.1'].includes(request.socket.remoteAddress)) {
          return response.writeHead(403).end()
        }
        const { skin, files } = readSkin(directory)
        const target = request.url
        if (target === '/skinmanager/sync' && request.method === 'POST') {
          const revision = skin?.revision ?? null
          if (request.headers['x-skinmanager-applied'] !== (revision ?? 'empty')) {
            response.setHeader(panelHeader, panelPreference())
            response.writeHead(200, { 'Content-Type': 'application/json' })
            return response.end(JSON.stringify(skin))
          }
          writeFileSync(status + '.tmp', JSON.stringify({ pid: process.pid, revision, version, timestamp: Date.now() }))
          renameSync(status + '.tmp', status)
          // Acknowledged revisions wait for a file change or the next heartbeat.
          const resume = () => {
            waiting.delete(resume)
            clearTimeout(timeout)
            response.setHeader(panelHeader, panelPreference())
            response.writeHead(204).end()
          }
          const timeout = setTimeout(resume, 10000)
          waiting.add(resume)
          response.on('close', () => {
            waiting.delete(resume)
            clearTimeout(timeout)
          })
          const knownPanels = request.headers[panelHeader]
          if (knownPanels !== undefined && knownPanels !== panelPreference()) resume()
          return
        }
        if (target.startsWith('/skinmanager/media/') && ['GET', 'HEAD'].includes(request.method)) {
          const file = target.slice('/skinmanager/media/'.length)
          if (files.has(file)) return serveMedia(request, response, join(directory, 'media', file))
        }
        response.writeHead(404).end()
      }
    })
    const offConfig = styleThirdPartyPanels && ctx.on('loader/volatile-update', wake)
    return () => {
      offConfig?.()
      unregister()
      watcher.close()
      wake()
    }
  })
}
