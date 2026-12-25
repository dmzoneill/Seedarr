const seedarrUrl = document.querySelector('#seedarrUrl')
const status = document.querySelector('#status')

const storageKey = 'seedarrBrowserRelay'
let running = false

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

async function capturePage(tab) {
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
  return page
}

async function relayCurrentTab(baseUrl) {
  if (running) {
    return
  }

  running = true
  try {
    const tab = await activeTab()
    const pageUrl = new URL(tab.url)
    if (!['http:', 'https:'].includes(pageUrl.protocol)) {
      throw new Error('Open the authenticated indexer H&R page before opening the extension')
    }

    await ensureSeedarrPermission(baseUrl)
    const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
    const clientId = stored.clientId || crypto.randomUUID()
    await chrome.storage.local.set({ [storageKey]: { baseUrl, clientId } })
    setStatus(`Connecting to ${pageUrl.hostname}...`)

    const claimResponse = await fetch(`${baseUrl}/api/v1/hnr/relay/claim`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ clientId, hosts: [pageUrl.hostname] })
    })
    if (!claimResponse.ok) {
      throw new Error(await claimResponse.text() || `Relay claim failed with HTTP ${claimResponse.status}`)
    }

    const capability = await claimResponse.json()
    const page = await capturePage(tab)
    const importResponse = await fetch(`${baseUrl}/api/v1/hnr/relay/import`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'X-Seedarr-Relay-Token': capability.token,
        'X-Seedarr-Relay-Client': clientId
      },
      body: JSON.stringify({
        pluginId: capability.pluginId,
        pageUrl: page.pageUrl,
        html: page.html,
        apply: false
      })
    })
    if (!importResponse.ok) {
      throw new Error(await importResponse.text() || `Import failed with HTTP ${importResponse.status}`)
    }

    const result = await importResponse.json()
    await chrome.storage.local.set({ [storageKey]: { baseUrl, clientId, capability } })
    setStatus(`Imported ${result.rows?.length ?? 0} row(s) from ${pageUrl.hostname}.`)
  } catch (error) {
    setStatus(error.message || String(error), true)
  } finally {
    running = false
  }
}

async function startFromInput() {
  try {
    const baseUrl = normalizeBaseUrl(seedarrUrl.value.trim())
    await chrome.storage.local.set({
      [storageKey]: {
        ...((await chrome.storage.local.get(storageKey))[storageKey] || {}),
        baseUrl
      }
    })
    await relayCurrentTab(baseUrl)
  } catch (error) {
    setStatus(error.message || String(error), true)
  }
}

seedarrUrl.addEventListener('change', startFromInput)
seedarrUrl.addEventListener('blur', startFromInput)

;(async () => {
  const stored = (await chrome.storage.local.get(storageKey))[storageKey]
  if (stored?.baseUrl) {
    seedarrUrl.value = stored.baseUrl
    await relayCurrentTab(stored.baseUrl)
  } else {
    setStatus('Enter the Seedarr URL. Keep the authenticated indexer H&R tab active.')
  }
})()
