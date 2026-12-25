const seedarrUrl = document.querySelector('#seedarrUrl')
const pairingCode = document.querySelector('#pairingCode')
const pairButton = document.querySelector('#pair')
const captureButton = document.querySelector('#capture')
const status = document.querySelector('#status')

const storageKey = 'seedarrBrowserRelay'

function setStatus(message, isError = false) {
  status.textContent = message
  status.style.color = isError ? '#b3261e' : ''
}

function normalizeBaseUrl(value) {
  const url = new URL(value)
  if (!['http:', 'https:'].includes(url.protocol)) {
    throw new Error('Seedarr URL must use HTTP or HTTPS')
  }
  return url.origin + (url.pathname === '/' ? '' : url.pathname.replace(/\/$/, ''))
}

async function activeTab() {
  const tabs = await chrome.tabs.query({ active: true, currentWindow: true })
  if (!tabs[0]?.id || !tabs[0].url) {
    throw new Error('No active browser tab is available')
  }
  return tabs[0]
}

async function ensureSeedarrPermission(baseUrl) {
  const origin = new URL(baseUrl).origin + '/*'
  const granted = await chrome.permissions.request({ origins: [origin] })
  if (!granted) {
    throw new Error('Seedarr access permission was not granted')
  }
}

async function pair() {
  try {
    const baseUrl = normalizeBaseUrl(seedarrUrl.value.trim())
    const tab = await activeTab()
    const pageUrl = new URL(tab.url)
    await ensureSeedarrPermission(baseUrl)
    const clientId = crypto.randomUUID()
    const response = await fetch(`${baseUrl}/api/v1/hnr/relay/claim`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        pairingCode: pairingCode.value.trim(),
        clientId,
        hosts: [pageUrl.hostname]
      })
    })
    if (!response.ok) {
      throw new Error(await response.text() || `Pairing failed with HTTP ${response.status}`)
    }
    const capability = await response.json()
    await chrome.storage.local.set({ [storageKey]: { baseUrl, clientId, capability } })
    captureButton.disabled = false
    setStatus(`Paired to ${capability.pluginId}. Open the indexer's H&R page, then capture it.`)
  } catch (error) {
    setStatus(error.message, true)
  }
}

async function capture() {
  try {
    const stored = (await chrome.storage.local.get(storageKey))[storageKey]
    if (!stored?.capability?.token) {
      throw new Error('Pair the browser first')
    }
    const tab = await activeTab()
    const page = (await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: () => ({
        pageUrl: window.location.href,
        html: document.documentElement.outerHTML
      })
    }))[0]?.result
    if (!page?.pageUrl || !page.html) {
      throw new Error('The active page did not provide rendered HTML')
    }
    const response = await fetch(`${stored.baseUrl}/api/v1/hnr/relay/import`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'X-Seedarr-Relay-Token': stored.capability.token,
        'X-Seedarr-Relay-Client': stored.clientId
      },
      body: JSON.stringify({
        pluginId: stored.capability.pluginId,
        pageUrl: page.pageUrl,
        html: page.html,
        apply: false
      })
    })
    if (!response.ok) {
      throw new Error(await response.text() || `Import failed with HTTP ${response.status}`)
    }
    const result = await response.json()
    setStatus(`Imported ${result.rows?.length ?? 0} row(s) from ${new URL(page.pageUrl).hostname}.`)
  } catch (error) {
    setStatus(error.message, true)
  }
}

pairButton.addEventListener('click', pair)
captureButton.addEventListener('click', capture)

;(async () => {
  const stored = (await chrome.storage.local.get(storageKey))[storageKey]
  if (stored?.capability?.token && new Date(stored.capability.expiresAt) > new Date()) {
    seedarrUrl.value = stored.baseUrl
    captureButton.disabled = false
    setStatus(`Paired to ${stored.capability.pluginId}.`)
  }
})()
