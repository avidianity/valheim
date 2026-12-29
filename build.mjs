import { execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { copyFileSync, mkdirSync, mkdtempSync, readFileSync, renameSync, rmSync } from 'node:fs'
import { join } from 'node:path'

const packages = [
  ['shudnal/ExtraSlots/1.2.25', 'EFBCAC3707ACB8AB9F5667B4FF5E80C2B43A065346DC232DC4602B7B7827AEDB', ['ExtraSlots.dll']],
  ['ValheimModding/YamlDotNet/16.3.1', '2280480D2ADD7D6A7A17B882F9B755145160C852E89A14794D1493D08495D2AC', ['plugins/YamlDotNet.dll', 'plugins/YamlDotNetDetector.dll', 'LICENSE.txt']],
  ['shudnal/ConditionalConfigSync/1.0.5', 'EF0FB4F2D37E36224BE619AFC9F311863E364111112F64D75A776F66656A3B5E', ['ConditionalConfigSync.dll', 'ConditionalConfigSync.Plugin.dll']]
]

function install(root, [id, hash, files]) {
  const archive = join(root, 'download.zip')
  const dest = join(root, 'BepInEx', 'plugins', id.split('/')[1])
  mkdirSync(dest, {recursive: true})
  execFileSync('curl', ['-qfsSL', '--proto', '=https', '--max-time', '90', '-o', archive,
    'https://thunderstore.io/package/download/' + id + '/'])
  const actual = createHash('sha256').update(readFileSync(archive)).digest('hex')
  if (actual !== hash.toLowerCase()) throw Error('Checksum mismatch for ' + id)
  execFileSync('tar', ['-xf', archive, '-C', dest, ...files])
}

const stage = mkdtempSync('.stage-')
try {
  for (const entry of packages) install(stage, entry)
  const config = join(stage, 'BepInEx', 'config')
  mkdirSync(config)
  const file = 'shudnal.ExtraSlots.cfg'
  copyFileSync(file, join(config, file))
  mkdirSync('dist', {recursive: true})
  renameSync(join(stage, 'BepInEx'), 'dist/BepInEx')
} finally {
  rmSync(stage, {recursive: true, force: true})
}
