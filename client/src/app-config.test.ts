import { describe, expect, it } from 'vitest'
import config from './app-config.json'
import text from '../shells/tizen/boot.js?raw'

// TVs keep their cached UI and rollback state under the names derived here (dbName, stateKey);
// changing any of them strands those installs.
describe('app-config', () => {
  it('pins the names installed TVs use', () => {
    expect(config.id).toBe('tube')
    expect(config.name).toBe('Tube')
    expect(config.storagePrefix).toBe('tube:')
    expect(config.tokenHeader).toBeNull()
    expect(config.wgtName).toBe('Tube.wgt')
  })
  it('the vendored loader is shell 2 and derives the default db and state names', () => {
    const mod: { exports: { SHELL_VERSION: number; appConfig(c: unknown): unknown } | null } = { exports: null }
    new Function('module', text)(mod)
    const core = mod.exports!
    expect(core.SHELL_VERSION).toBe(2)
    expect(core.appConfig(config)).toEqual({ id: 'tube', dbName: 'tube-ui', stateKey: 'tube.shell' })
  })
})
