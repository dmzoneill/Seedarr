const storageKey = 'seedarrBrowserRelay'
const relayMessage = 'seedarr-capture-rendered-page'
const triggerMessage = 'seedarr-trigger-capture'
const privateHdHosts = new Set(['privatehd.to', 'www.privatehd.to'])

function normalizeBaseUrl(value) {
  const url = new URL(value)
  if (!['http:', 'https:'].includes(url.protocol)) throw new Error('Seedarr URL must use HTTP or HTTPS')
  return url.origin + (url.pathname === '/' ? '' : url.pathname.replace(/\/$/, ''))
}

function isPrivateHdHnrPage(pageUrl) {
  let url
  try {
    url = new URL(pageUrl)
  } catch (_) {
    return false
  }

  return url.protocol === 'https:' && privateHdHosts.has(url.hostname.toLowerCase()) &&
    /^\/profile\/[^/]+\/(?:history|reseed)\/?$/i.test(url.pathname)
}

async function claim(baseUrl, clientId, host) {
  const response = await fetch(`${baseUrl}/api/v1/hnr/relay/claim`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ clientId, hosts: [host] })
  })
  if (!response.ok) throw new Error(await response.text() || `Relay claim failed with HTTP ${response.status}`)
  return response.json()
}

function importPage(baseUrl, capability, clientId, page) {
  return fetch(`${baseUrl}/api/v1/hnr/relay/import`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      'X-Seedarr-Relay-Token': capability.token,
      'X-Seedarr-Relay-Client': clientId
    },
    body: JSON.stringify({ pluginId: capability.pluginId, pageUrl: page.pageUrl, html: page.html, apply: false })
  })
}

async function relayPage(page) {
  const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
  if (!stored.baseUrl || !isPrivateHdHnrPage(page.pageUrl) || page.html.length > 4 * 1024 * 1024) {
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
      lastRelay: {
        pageUrl: page.pageUrl,
        rows: result.rows?.length ?? 0,
        at: new Date().toISOString()
      }
    }
  })
  return result
}

async function triggerExistingPrivateHdTabs() {
  const tabs = await chrome.tabs.query({ url: ['https://privatehd.to/*', 'https://www.privatehd.to/*'] })
  await Promise.all(tabs.filter(tab => tab.id).map(async tab => {
    try {
      await chrome.tabs.sendMessage(tab.id, { type: triggerMessage })
    } catch (_) {
      try {
        await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ['content.js'] })
      } catch (_) {
        // The tab may be a restricted browser page or have navigated away.
      }
    }
  }))
}

chrome.runtime.onInstalled.addListener(() => triggerExistingPrivateHdTabs())
chrome.runtime.onStartup.addListener(() => triggerExistingPrivateHdTabs())
chrome.storage.onChanged.addListener((changes, area) => {
  if (area === 'local' && changes[storageKey]?.newValue?.baseUrl) {
    triggerExistingPrivateHdTabs()
  }
})

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message?.type === triggerMessage) return false
  if (message?.type !== relayMessage || !message.page?.html || !message.page?.pageUrl) return false
  if (!sender.tab?.id || !isPrivateHdHnrPage(message.page.pageUrl) || sender.tab.url !== message.page.pageUrl) {
    sendResponse({ ok: false, error: 'The captured page is not an eligible PrivateHD H&R page.' })
    return false
  }

  relayPage(message.page)
    .then(result => sendResponse({ ok: true, result }))
    .catch(error => sendResponse({ ok: false, error: error.message || String(error) }))
  return true
})
