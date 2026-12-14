import assert from 'node:assert/strict';
import {test} from 'node:test';
import {inspectSandbox} from '../../src/SkinManager.WebWallGL/sandbox.mjs';

const renderer = '10 Renderer Lockdown S-1-16-0 S-1-15-2-100';
const network = '11 Network Service S-1-15-2-200';

// Each synthetic page represents one fixed process table until explicitly reloaded.
function browserWithTables(...tables) {
  const state = {index:0, closed:false};
  const page = {
    async goto(url) { assert.equal(url, 'chrome://sandbox'); },
    async waitForTimeout() {},
    async reload() { state.index++; },
    async waitForFunction() {
      const rows = tables[state.index];
      if (!rows) throw Object.assign(new Error('table timeout'), {name:'TimeoutError'});
      return {jsonValue:async () => rows};
    }
  };
  return {
    version:() => 'test',
    state,
    async newContext(options) {
      assert.equal(options.offline, true);
      return {newPage:async () => page, close:async () => { state.closed = true; }};
    }
  };
}

test('reload a stale process table and require both checks on the new snapshot', async () => {
  const browser = browserWithTables([renderer], null, [renderer, network]);
  assert.deepEqual(await inspectSandbox(browser), {version:'test', appContainer:true, networkSandbox:true});
  assert.deepEqual(browser.state, {index:2, closed:true});
});

test('never combine different snapshots and report the missing rows', async () => {
  const browser = browserWithTables([renderer], [network], null);
  await assert.rejects(inspectSandbox(browser), /Network Service row.*Renderer row.*process table timeout/);
  assert.deepEqual(browser.state, {index:2, closed:true});
});

test('require every renderer and an isolated network service', async () => {
  for (const flag of ['Lockdown', 'S-1-16-0', 'S-1-15-2-']) {
    const rows = [renderer, renderer.replace(flag, ''), network];
    await assert.rejects(inspectSandbox(browserWithTables(rows, rows, rows)), new RegExp('Renderer ' + flag));
  }
  const missing = [renderer, '11 Network Service'];
  await assert.rejects(inspectSandbox(browserWithTables(missing, missing, missing)), /Network Service S-1-15-2-/);
});
