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
assert(/chrome\.tabs\.create\(\{ url: stored\.lastPageUrl, active: false \}\)/.test(background), 'scheduled tab must be inactive')
assert(background.includes('chrome.tabs.remove(tabId)'), 'temporary tabs must be closed')
assert(background.includes('temporaryTabTimeoutMinutes'), 'temporary tabs must have timeout cleanup')
assert(background.includes('lastPageUrl: page.pageUrl'), 'successful relay must remember the observed URL')
assert(content.includes('document.documentElement.outerHTML'), 'content script must capture rendered HTML')
assert(!background.includes('cookies'), 'background must not reference cookie export')
assert(!content.includes('cookies'), 'content script must not reference cookie export')

console.log('browser relay static validation passed')
