const seedarrUrl = document.querySelector('#seedarrUrl')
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

async function ensureSeedarrPermission(baseUrl) {
  const origin = new URL(baseUrl).origin + '/*'
  const granted = await chrome.permissions.request({ origins: [origin] })
  if (!granted) {
    throw new Error('Seedarr access permission was not granted')
  }
}

function formatRelayStatus(stored) {
  const debug = stored?.lastDebug
    ? `\nLast event: ${stored.lastDebug.stage} - ${stored.lastDebug.message}`
    : ''
  if (stored?.lastRelayError) {
    return `Last capture failed: ${stored.lastRelayError.message}${debug}`
  }
  if (stored?.lastRelay) {
    const rows = stored.lastRelay.rows ?? 0
    const when = new Date(stored.lastRelay.at).toLocaleString()
    const kind = stored.lastRelay.kind === 'active' ? 'active/seeding' : 'HnR/history'
    return `Last capture: ${kind}, ${rows} rows at ${when}${debug}`
  }
  return `No PrivateHD HnR or active/seeding snapshot has been relayed yet.${debug}`
}

async function startFromInput() {
  try {
    const baseUrl = normalizeBaseUrl(seedarrUrl.value.trim())
    await ensureSeedarrPermission(baseUrl)
    const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
    await chrome.storage.local.set({
      [storageKey]: { ...stored, baseUrl, clientId: stored.clientId || crypto.randomUUID() }
    })
    setStatus(`Automatic PrivateHD HnR and active/seeding capture is enabled. No popup interaction is needed.\n${formatRelayStatus(stored)}`)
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
    setStatus(`Automatic PrivateHD HnR and active/seeding capture is enabled. No popup interaction is needed.\n${formatRelayStatus(stored)}`)
  } else {
    setStatus('Enter the Seedarr URL once. PrivateHD HnR and active/seeding pages will then be captured automatically.')
  }
})()
