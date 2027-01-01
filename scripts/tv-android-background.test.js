// SPDX-License-Identifier: AGPL-3.0-only
// tv-android/platform.js: uygulama içi modda Activity arka plana düşünce sayfaya "gizlendi" denir ve bağlantı bırakılır
// (closeWhenHidden); katman penceresinde bırakılmaz. Çalıştırma: node --test scripts/tv-android-background.test.js
'use strict';

const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const code = fs.readFileSync(path.join(__dirname, '..', 'tv-android', 'platform.js'), 'utf8');

function load(overlay) {
  const calls = [];
  const window = {
    AndroidTV: { isOverlay: () => overlay, appVersion: () => '' },
    addEventListener() {},
    __pageHidden: (hidden) => calls.push(hidden)
  };
  window.window = window;
  vm.runInNewContext(code, { window, document: { createElement: () => ({ style: {} }), head: { appendChild() {} }, body: { appendChild() {}, className: '' }, getElementById: () => null } });
  return { window, calls };
}

test('uygulama içi modda arka plana düşüş sayfaya iletilir ve bağlantı bırakılır', () => {
  const { window, calls } = load(false);
  assert.strictEqual(window.COUCHSUBS_PLATFORM.closeWhenHidden, true);
  window.__onBackground(true);
  window.__onBackground(false);
  assert.deepStrictEqual(calls, [true, false]);
});

test('katman modunda bağlantı arka planda bırakılmaz', () => {
  const { window, calls } = load(true);
  assert.strictEqual(window.COUCHSUBS_PLATFORM.closeWhenHidden, false);
  window.__onBackground(true);
  assert.deepStrictEqual(calls, []);
});

// Açılıştaki giriş (HdmiInputs.pick): elle seçilen giriş Android'e işaretiyle sorulur, nedeni sayfaya döner.
test('kayıtlı giriş elle seçildiyse Android\'e öyle sorulur; seçimin nedeni sayfaya iletilir', () => {
  const asked = [];
  const window = {
    AndroidTV: { isOverlay: () => false, appVersion: () => '', pickPort: (saved, byHand) => { asked.push([saved, byHand]); return byHand ? saved + ':hand' : '3:console'; } },
    addEventListener() {}
  };
  window.window = window;
  vm.runInNewContext(code, { window, document: { createElement: () => ({ style: {} }), head: { appendChild() {} }, body: { appendChild() {}, className: '' }, getElementById: () => null } });
  const picks = [];
  const note = (port, auto, reason) => picks.push([port, auto, reason]);
  window.COUCHSUBS_PLATFORM.pickPort(2, note, true);
  window.COUCHSUBS_PLATFORM.pickPort(2, note, false);
  window.COUCHSUBS_PLATFORM.pickPort(0, note);
  assert.deepStrictEqual(asked, [[2, true], [2, false], [0, false]]);
  assert.deepStrictEqual(picks, [[2, false, 'hand'], [3, true, 'console'], [3, true, 'console']]);
});
