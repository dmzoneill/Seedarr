const storageKey = 'seedarrBrowserRelay'
const relayMessage = 'seedarr-capture-rendered-page'
const discoveryMessage = 'seedarr-discover-capture-page'
const triggerMessage = 'seedarr-trigger-capture-v031'
const privateHdHosts = new Set(['privatehd.to', 'www.privatehd.to'])
const captureAlarm = 'seedarr-periodic-capture'
const capturePeriodMinutes = 45
const temporaryTabKey = 'scheduledTabId'
const temporaryTabTimeoutMinutes = 2

function scheduleCaptureAlarm() {
  chrome.alarms.create(captureAlarm, { periodInMinutes: capturePeriodMinutes })
}

async function closeTemporaryTab(tabId) {
  await chrome.alarms.clear(`${captureAlarm}-timeout-${tabId}`)
  const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
  if (stored[temporaryTabKey] === tabId) {
    const { [temporaryTabKey]: _, ...remaining } = stored
    await chrome.storage.local.set({ [storageKey]: remaining })
  }
  try {
    await chrome.tabs.remove(tabId)
  } catch (_) {
    // The tab may already have been closed by Chrome or the user.
  }
}

async function openCapturePage(pageUrl, stored) {
  if (!stored.baseUrl) return
  const queue = [...(stored.captureQueue || [])]
  if (pageUrl && isPrivateHdCapturePage(pageUrl) && !queue.includes(pageUrl)) queue.push(pageUrl)
  if (stored[temporaryTabKey]) {
    try {
      await chrome.tabs.get(stored[temporaryTabKey])
      return
    } catch (_) {
      await closeTemporaryTab(stored[temporaryTabKey])
    }
  }

  const nextPageUrl = queue.shift()
  if (!nextPageUrl || !isPrivateHdCapturePage(nextPageUrl)) return

  const tab = await chrome.tabs.create({ url: nextPageUrl, active: false })
  if (!tab.id) return
  await chrome.storage.local.set({
    [storageKey]: { ...stored, lastPageUrl: nextPageUrl, captureQueue: queue, [temporaryTabKey]: tab.id }
  })
  await chrome.alarms.create(`${captureAlarm}-timeout-${tab.id}`, { delayInMinutes: temporaryTabTimeoutMinutes })
}

async function openScheduledCapture() {
  const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
  await openCapturePage(stored.lastPageUrl, stored)
}


function normalizeBaseUrl(value) {
  const url = new URL(value)
  if (!['http:', 'https:'].includes(url.protocol)) throw new Error('Seedarr URL must use HTTP or HTTPS')
  return url.origin + (url.pathname === '/' ? '' : url.pathname.replace(/\/$/, ''))
}

function isPrivateHdPage(pageUrl) {
  let url
  try {
    url = new URL(pageUrl)
  } catch (_) {
    return false
  }
  return ['http:', 'https:'].includes(url.protocol) && privateHdHosts.has(url.hostname.toLowerCase())
}

function captureKind(pageUrl) {
  let url
  try { url = new URL(pageUrl) } catch (_) { return null }
  if (url.protocol !== 'https:' || !privateHdHosts.has(url.hostname.toLowerCase())) return null
  if (/^\/profile\/[^/]+\/(?:history|reseed)\/?$/i.test(url.pathname)) return 'hnr'
  if (/^\/(?:torrents|seeding|active)\/?$/i.test(url.pathname) ||
      /^\/profile\/[^/]+\/(?:seeding|active)\/?$/i.test(url.pathname)) return 'active'
  return null
}

function isPrivateHdHnrPage(pageUrl) { return captureKind(pageUrl) === 'hnr' }
function isPrivateHdActivePage(pageUrl) { return captureKind(pageUrl) === 'active' }
function isPrivateHdCapturePage(pageUrl) { return captureKind(pageUrl) !== null }

async function rememberDiscoveredHnrPage(pageUrl) {
  const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
  if (!stored.baseUrl) return
  const updated = { ...stored, lastPageUrl: pageUrl }
  await chrome.storage.local.set({ [storageKey]: updated })
  await openCapturePage(pageUrl, updated)
}

async function rememberDiscoveredCapturePages(pageUrls) {
  const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
  if (!stored.baseUrl) return
  const urls = (pageUrls || []).filter(isPrivateHdCapturePage)
  if (urls.length === 0) return
  const updated = {
    ...stored,
    lastPageUrl: urls[0],
    captureQueue: [...new Set([...(stored.captureQueue || []), ...urls])]
  }
  await chrome.storage.local.set({ [storageKey]: updated })
  await openCapturePage(null, updated)
}

async function claim(baseUrl, clientId, host) {
  const response = await fetch(`${baseUrl}/api/v1/hnr/relay/claim`, {
    method: 'POST',
    credentials: 'omit',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ clientId, hosts: [host] })
  })
  if (!response.ok) throw new Error(await response.text() || `Relay claim failed with HTTP ${response.status}`)
  return response.json()
}

function importPage(baseUrl, capability, clientId, page) {
  return fetch(`${baseUrl}/api/v1/hnr/relay/import`, {
    method: 'POST',
    credentials: 'omit',
    headers: {
      'Content-Type': 'application/json',
      'X-Seedarr-Relay-Token': capability.token,
      'X-Seedarr-Relay-Client': clientId
    },
    body: JSON.stringify({ pluginId: capability.pluginId, pageType: page.kind || 'hnr', pageUrl: page.pageUrl, html: page.html, apply: false })
  })
}

async function relayPage(page) {
  const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
  if (!stored.baseUrl || !isPrivateHdCapturePage(page.pageUrl) || page.html.length > 4 * 1024 * 1024) {
    return { skipped: true }
  }

  const baseUrl = normalizeBaseUrl(stored.baseUrl)
  const clientId = stored.clientId || crypto.randomUUID()
  const host = new URL(page.pageUrl).hostname
  let capability = stored.capability
  if (!capability?.token || new Date(capability.expiresAt).getTime() <= Date.now() || capability.pluginId !== 'privatehd') {
    capability = await claim(baseUrl, clientId, host)
  }

  let importResponse = await importPage(baseUrl, capability, clientId, page)
  if (importResponse.status === 401) {
    capability = await claim(baseUrl, clientId, host)
    importResponse = await importPage(baseUrl, capability, clientId, page)
  }
  if (!importResponse.ok) throw new Error(await importResponse.text() || `Import failed with HTTP ${importResponse.status}`)

  const result = await importResponse.json()
  await chrome.storage.local.set({
    [storageKey]: {
      ...stored,
      baseUrl,
      clientId,
      capability,
      lastPageUrl: page.pageUrl,
      lastRelay: {
        kind: page.kind || captureKind(page.pageUrl),
        pageUrl: page.pageUrl,
        rows: page.kind === 'active'
          ? result.cleanup?.rowCount ?? result.rows?.length ?? 0
          : result.rows?.length ?? 0,
        at: new Date().toISOString()
      },
      lastRelayError: null
    }
  })
  return result
}

async function triggerPrivateHdTab(tabId) {
  try {
    await chrome.tabs.sendMessage(tabId, { type: triggerMessage })
    return
  } catch (_) {
    // The current content script may not be installed yet or may be stale.
  }
  try {
    await chrome.scripting.executeScript({ target: { tabId }, files: ['content.js'] })
    await chrome.tabs.sendMessage(tabId, { type: triggerMessage })
  } catch (_) {
    // The tab may have navigated away or become restricted.
  }
}

async function triggerExistingPrivateHdTabs() {
  const tabs = await chrome.tabs.query({ url: ['https://privatehd.to/*', 'https://www.privatehd.to/*'] })
  await Promise.all(tabs.filter(tab => tab.id).map(tab => triggerPrivateHdTab(tab.id)))
}

chrome.runtime.onInstalled.addListener(() => {
  scheduleCaptureAlarm()
  triggerExistingPrivateHdTabs()
})
chrome.runtime.onStartup.addListener(() => {
  scheduleCaptureAlarm()
  triggerExistingPrivateHdTabs()
})
chrome.alarms.get(captureAlarm).then(alarm => {
  if (!alarm) scheduleCaptureAlarm()
}).catch(() => {})
chrome.alarms.onAlarm.addListener(alarm => {
  if (alarm.name === captureAlarm) {
    openScheduledCapture().catch(() => {})
    return
  }

  const prefix = `${captureAlarm}-timeout-`
  if (alarm.name.startsWith(prefix)) {
    const tabId = Number(alarm.name.slice(prefix.length))
    if (Number.isInteger(tabId)) {
      closeTemporaryTab(tabId)
        .then(async () => {
          const latest = (await chrome.storage.local.get(storageKey))[storageKey] || {}
          await openCapturePage(null, latest)
        })
        .catch(() => {})
    }
  }
})
chrome.tabs.onUpdated.addListener((tabId, changeInfo, tab) => {
  if (changeInfo.status === 'complete' && isPrivateHdPage(tab.url)) {
    triggerPrivateHdTab(tabId)
  }
})
chrome.storage.onChanged.addListener((changes, area) => {
  const change = changes[storageKey]
  const oldBaseUrl = change?.oldValue?.baseUrl
  const newBaseUrl = change?.newValue?.baseUrl
  if (area === 'local' && newBaseUrl && oldBaseUrl !== newBaseUrl) {
    triggerExistingPrivateHdTabs()
  }
})

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message?.type === 'seedarr-relay-debug') {
    if (sender.tab?.url && isPrivateHdPage(sender.tab.url) && message.event?.stage && message.event?.message) {
      chrome.storage.local.get(storageKey).then(result => {
        const stored = result[storageKey] || {}
        return chrome.storage.local.set({
          [storageKey]: {
            ...stored,
            lastDebug: {
              stage: String(message.event.stage).slice(0, 40),
              message: String(message.event.message).slice(0, 500),
              pageUrl: sender.tab.url,
              at: message.event.at || new Date().toISOString()
            }
          }
        })
      }).then(() => {
        console.info('[Seedarr Browser Relay]', message.event.stage, message.event.message)
      }).catch(() => {})
    }
    sendResponse({ ok: true })
    return false
  }

  if (message?.type === discoveryMessage) {
    const pageUrls = Array.isArray(message.pageUrls) ? message.pageUrls : [message.pageUrl]
    if (!sender.tab?.id || !isPrivateHdPage(sender.tab.url) || pageUrls.some(pageUrl => !isPrivateHdCapturePage(pageUrl))) {
      sendResponse({ ok: false, error: 'The discovered page is not an eligible PrivateHD capture page.' })
      return false
    }

    rememberDiscoveredCapturePages(pageUrls)
      .then(() => sendResponse({ ok: true }))
      .catch(error => sendResponse({ ok: false, error: error.message || String(error) }))
    return true
  }

  if (message?.type !== relayMessage || !message.page?.html || !message.page?.pageUrl) return false
  if (!sender.tab?.id || !isPrivateHdCapturePage(message.page.pageUrl) || sender.tab.url !== message.page.pageUrl) {
    sendResponse({ ok: false, error: 'The captured page is not an eligible PrivateHD capture page.' })
    return false
  }

  relayPage(message.page)
    .then(async result => {
      const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
      if (stored[temporaryTabKey] === sender.tab.id) {
        await closeTemporaryTab(sender.tab.id)
        const latest = (await chrome.storage.local.get(storageKey))[storageKey] || {}
        await openCapturePage(null, latest)
      }
      sendResponse({ ok: true, result })
    })
    .catch(async error => {
      const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
      await chrome.storage.local.set({
        [storageKey]: {
          ...stored,
          lastRelayError: {
            pageUrl: message.page.pageUrl,
            message: error.message || String(error),
            at: new Date().toISOString()
          }
        }
      })
      if (stored[temporaryTabKey] === sender.tab.id) {
        await closeTemporaryTab(sender.tab.id)
        const latest = (await chrome.storage.local.get(storageKey))[storageKey] || {}
        await openCapturePage(null, latest)
      }
      sendResponse({ ok: false, error: error.message || String(error) })
    })
  return true
})
