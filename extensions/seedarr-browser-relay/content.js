if (!window.__seedarrBrowserRelayLoaded) {
  window.__seedarrBrowserRelayLoaded = true
  ;(async () => {
    const relayMessage = 'seedarr-capture-rendered-page'
    const discoveryMessage = 'seedarr-discover-hnr-page'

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
      if (!pageUrl) return
      try {
        await chrome.runtime.sendMessage({ type: discoveryMessage, pageUrl })
      } catch (_) {
        // The service worker may be restarting. A later navigation will retry.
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
      if (!isPrivateHdHnrPage()) {
        scheduleDiscoveryRetries()
        return
      }
      if (looksLikeSecurityChallenge()) return
      await waitForRenderedPage()
      if (looksLikeSecurityChallenge()) return
      if (!document.querySelector('table [data-hnr], a[href*="/torrent/"]')) return

      const page = {
        pageUrl: window.location.href,
        html: document.documentElement.outerHTML
      }
      if (!page.html) return
      try {
        await chrome.runtime.sendMessage({ type: relayMessage, page })
      } catch (_) {
        // The service worker may be restarting. A later navigation will retry.
      }
    }

    chrome.runtime.onMessage.addListener(message => {
      if (message?.type === 'seedarr-trigger-capture-v031') captureAndRelay()
    })

    captureAndRelay()
  })()
}
