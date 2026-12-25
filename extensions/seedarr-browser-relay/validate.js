#!/usr/bin/env node
const fs = require('fs')
const path = require('path')

const root = __dirname
const manifest = JSON.parse(fs.readFileSync(path.join(root, 'manifest.json'), 'utf8'))
const background = fs.readFileSync(path.join(root, 'background.js'), 'utf8')
const content = fs.readFileSync(path.join(root, 'content.js'), 'utf8')

function assert(condition, message) {
  if (!condition) throw new Error(message)
}

assert(manifest.permissions.includes('alarms'), 'manifest must include alarms permission')
assert(manifest.permissions.includes('tabs'), 'manifest must include tabs permission')
assert(background.includes('chrome.alarms.onAlarm'), 'background must listen for alarms')
assert(/chrome\.tabs\.create\(\{ url: [^,]+, active: false \}\)/.test(background), 'capture tabs must be inactive')
assert(background.includes('chrome.tabs.remove(tabId)'), 'temporary tabs must be closed')
assert(background.includes('temporaryTabTimeoutMinutes'), 'temporary tabs must have timeout cleanup')
assert(background.includes('captureQueue'), 'background must queue multiple capture pages')
assert(background.includes('openCapturePage(null, latest)'), 'background must advance the capture queue')
assert(background.includes('seedarr-discover-capture-page'), 'background must accept discovered capture pages')
assert(content.includes('siteAdapters'), 'content script must expose pluggable site adapters')
assert(content.includes("'active'"), 'content script must capture active/seeding pages')
assert(background.includes('pageType: page.kind'), 'background must relay the generic page type')
assert(background.includes('result.cleanup?.rowCount'), 'background must report active cleanup row counts')
assert(background.includes('seedarr-relay-debug'), 'background must persist relay diagnostics')
assert(background.match(/credentials: 'omit'/g)?.length === 2, 'claim and import must omit ambient cookies')
assert(background.includes('await chrome.tabs.sendMessage(tabId, { type: triggerMessage })'), 'background must ping content scripts before reinjection')
assert(background.includes('oldValue?.baseUrl'), 'storage diagnostics must not retrigger capture')
assert(content.includes('data-seedarr-relay-toast'), 'content script must show relay diagnostics')
assert(content.includes('document.documentElement.dataset.seedarrBrowserRelayLoaded'), 'content script must use a shared DOM load marker')
assert(content.includes('document.documentElement.outerHTML'), 'content script must capture rendered HTML')
assert(content.includes('active/seeding'), 'content script must report active capture diagnostics')
assert(!background.includes('cookies'), 'background must not reference cookie export')
assert(!content.includes('cookies'), 'content script must not reference cookie export')
assert(!content.includes('executeScript'), 'content script must not automate page JavaScript')

console.log('browser relay static validation passed')
