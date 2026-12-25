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

async function startFromInput() {
  try {
    const baseUrl = normalizeBaseUrl(seedarrUrl.value.trim())
    await ensureSeedarrPermission(baseUrl)
    const stored = (await chrome.storage.local.get(storageKey))[storageKey] || {}
    await chrome.storage.local.set({
      [storageKey]: { ...stored, baseUrl, clientId: stored.clientId || crypto.randomUUID() }
    })
    setStatus('Automatic PrivateHD H&R capture is enabled. No popup interaction is needed.')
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
    setStatus('Automatic PrivateHD H&R capture is enabled. No popup interaction is needed.')
  } else {
    setStatus('Enter the Seedarr URL once. PrivateHD H&R pages will then be captured automatically.')
  }
})()
