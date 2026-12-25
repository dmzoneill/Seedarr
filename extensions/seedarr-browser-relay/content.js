if (document.documentElement && !document.documentElement.dataset.seedarrBrowserRelayLoaded) {
  document.documentElement.dataset.seedarrBrowserRelayLoaded = 'true'
  ;(async () => {
    const relayMessage = 'seedarr-capture-rendered-page'
    const discoveryMessage = 'seedarr-discover-hnr-page'
    const debugMessage = 'seedarr-relay-debug'
    let toastTimer
    let lastDebugKey
    let capturePromise

    function showToast(message, isError = false) {
      let toast = document.querySelector('[data-seedarr-relay-toast]')
      if (!toast) {
        toast = document.createElement('div')
        toast.dataset.seedarrRelayToast = 'true'
        Object.assign(toast.style, {
          position: 'fixed',
          right: '16px',
          bottom: '16px',
          zIndex: '2147483647',
          maxWidth: '360px',
          padding: '10px 12px',
          borderRadius: '6px',
          background: '#202124',
          color: '#fff',
          font: '13px system-ui, sans-serif',
          boxShadow: '0 2px 12px rgba(0,0,0,.35)'
        })
        document.documentElement.appendChild(toast)
      }
      toast.style.borderLeft = `4px solid ${isError ? '#f28b82' : '#8ab4f8'}`
      toast.textContent = `Seedarr relay: ${message}`
      clearTimeout(toastTimer)
      toastTimer = window.setTimeout(() => toast.remove(), 7000)
    }

    function debug(stage, message, details = {}) {
      const key = `${stage}:${message}`
      if (key === lastDebugKey && stage !== 'relay') return
      lastDebugKey = key
      const event = {
        stage,
        message,
        pageUrl: window.location.href,
        at: new Date().toISOString(),
        ...details
      }
      const log = stage === 'error' || stage === 'relay-error' ? console.warn : console.info
      log('[Seedarr Browser Relay]', message, details)
      showToast(message, stage === 'error' || stage === 'relay-error')
      chrome.runtime.sendMessage({ type: debugMessage, event }).catch(() => {})
    }

    function isPrivateHdPage() {
      const host = window.location.hostname.toLowerCase()
      return host === 'privatehd.to' || host === 'www.privatehd.to'
    }

    function isPrivateHdHnrPage() {
      return isPrivateHdPage() && /^\/profile\/[^/]+\/(?:history|reseed)\/?$/i.test(window.location.pathname)
    }

    function findHnrUrl() {
      const current = new URL(window.location.href)
      const currentParts = current.pathname.split('/').filter(Boolean)
      if (currentParts[0]?.toLowerCase() === 'profile' && currentParts[1]) {
        return `${current.origin}/profile/${encodeURIComponent(currentParts[1])}/history?hnr=1`
      }

      const links = [...document.querySelectorAll('a[href]')]
      const direct = links.find(link => {
        try {
          const url = new URL(link.href, window.location.href)
          return isPrivateHdPage() && /^\/profile\/[^/]+\/(?:history|reseed)\/?$/i.test(url.pathname)
        } catch (_) {
          return false
        }
      })
      if (direct) return direct.href

      const profile = links.find(link => {
        try {
          const url = new URL(link.href, window.location.href)
          return /^\/profile\/[^/]+\/?$/i.test(url.pathname)
        } catch (_) {
          return false
        }
      })
      if (!profile) return null

      const url = new URL(profile.href, window.location.href)
      const username = url.pathname.split('/').filter(Boolean)[1]
      return username
        ? `${url.origin}/profile/${encodeURIComponent(username)}/history?hnr=1`
        : null
    }

    async function discoverHnrPage() {
      const pageUrl = findHnrUrl()
      if (!pageUrl) {
        debug('discovery', 'No PrivateHD profile or HnR link found on this page.')
        return
      }
      debug('discovery', `Found HnR URL ${pageUrl}`)
      try {
        const response = await chrome.runtime.sendMessage({ type: discoveryMessage, pageUrl })
        if (!response?.ok) {
          debug('error', response?.error || 'Seedarr rejected the discovered HnR URL.')
          return
        }
        debug('discovery', 'Seedarr accepted the HnR URL and opened a capture tab.')
      } catch (error) {
        debug('error', `Discovery message failed: ${error.message || String(error)}`)
      }
    }

    function scheduleDiscoveryRetries() {
      discoverHnrPage()
      window.setTimeout(discoverHnrPage, 2000)
      window.setTimeout(discoverHnrPage, 5000)
    }

    function looksLikeSecurityChallenge() {
      const text = `${document.title}\n${document.body?.innerText || ''}`.toLowerCase()
      return /(cloudflare|checking your browser|verify you are human|captcha|security check)/i.test(text)
    }

    function waitForRenderedPage() {
      return new Promise(resolve => {
        let timer
        const finish = () => {
          clearTimeout(timer)
          observer.disconnect()
          resolve()
        }
        const observer = new MutationObserver(() => {
          clearTimeout(timer)
          timer = setTimeout(finish, 1200)
        })
        observer.observe(document.documentElement, { childList: true, subtree: true, attributes: true })
        timer = setTimeout(finish, 1500)
        setTimeout(finish, 10000)
      })
    }

    async function captureAndRelay() {
      if (!isPrivateHdPage()) return
      debug('loaded', `Content script active at ${window.location.pathname || '/'}`)
      if (!isPrivateHdHnrPage()) {
        scheduleDiscoveryRetries()
        return
      }
      debug('capture', 'HnR page detected; waiting for rendered content.')
      if (looksLikeSecurityChallenge()) {
        debug('challenge', 'Security challenge detected; waiting for the page to finish.')
        return
      }
      await waitForRenderedPage()
      if (looksLikeSecurityChallenge()) {
        debug('challenge', 'Security challenge is still present; no HTML was sent.')
        return
      }
      if (!document.querySelector('table [data-hnr], a[href*="/torrent/"]')) {
        debug('capture', 'Rendered page has no HnR table or torrent links.')
        return
      }

      const page = {
        pageUrl: window.location.href,
        html: document.documentElement.outerHTML
      }
      if (!page.html) {
        debug('error', 'Rendered page HTML was empty.')
        return
      }
      debug('relay', `Sending rendered HnR page (${page.html.length} bytes).`)
      try {
        const response = await chrome.runtime.sendMessage({ type: relayMessage, page })
        if (!response?.ok) {
          debug('relay-error', response?.error || 'Seedarr rejected the rendered HnR page.')
          return
        }
        debug('relay', `Snapshot relayed successfully (${response.result?.rows?.length ?? 0} rows).`)
      } catch (error) {
        debug('relay-error', `Relay message failed: ${error.message || String(error)}`)
      }
    }

    function requestCapture() {
      if (capturePromise) return capturePromise
      capturePromise = captureAndRelay().finally(() => {
        capturePromise = null
      })
      return capturePromise
    }

    chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
      if (message?.type === 'seedarr-trigger-capture-v031') {
        requestCapture().catch(error => debug('error', `Capture request failed: ${error.message || String(error)}`))
        sendResponse({ ok: true })
      }
    })

    debug('loaded', 'Content script loaded.')
    requestCapture()
  })()
}
