const storageKey = 'seedarrBrowserRelay'
const relayMessage = 'seedarr-capture-rendered-page'

function normalizeBaseUrl(value) {
  const url = new URL(value)
  if (!['http:', 'https:'].includes(url.protocol)) throw new Error('Seedarr URL must use HTTP or HTTPS')
  return url.origin + (url.pathname === '/' ? '' : url.pathname.replace(/\/$/, ''))
}

async function relayPage(page) {
  const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
  if (!stored.baseUrl) return { skipped: true }
  const baseUrl = normalizeBaseUrl(stored.baseUrl)
  const clientId = stored.clientId || crypto.randomUUID()
  const host = new URL(page.pageUrl).hostname
  const claimResponse = await fetch(`${baseUrl}/api/v1/hnr/relay/claim`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ clientId, hosts: [host] })
  })
  if (!claimResponse.ok) throw new Error(await claimResponse.text() || `Relay claim failed with HTTP ${claimResponse.status}`)
  const capability = await claimResponse.json()
  const importResponse = await fetch(`${baseUrl}/api/v1/hnr/relay/import`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      'X-Seedarr-Relay-Token': capability.token,
      'X-Seedarr-Relay-Client': clientId
    },
    body: JSON.stringify({ pluginId: capability.pluginId, pageUrl: page.pageUrl, html: page.html, apply: false })
  })
  if (!importResponse.ok) throw new Error(await importResponse.text() || `Import failed with HTTP ${importResponse.status}`)
  const result = await importResponse.json()
  await chrome.storage.local.set({ [storageKey]: { ...stored, baseUrl, clientId, capability, lastRelay: { pageUrl: page.pageUrl, rows: result.rows?.length ?? 0, at: new Date().toISOString() } } })
  return result
}

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message?.type !== relayMessage || !message.page?.html || !message.page?.pageUrl) return false
  relayPage(message.page)
    .then(result => sendResponse({ ok: true, result }))
    .catch(error => sendResponse({ ok: false, error: error.message || String(error) }))
  return true
})
