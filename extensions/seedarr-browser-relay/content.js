const relayMessage = 'seedarr-capture-rendered-page'

function isPrivateHdHnrPage() {
  const host = window.location.hostname.toLowerCase()
  return (host === 'privatehd.to' || host === 'www.privatehd.to') &&
    /^\/profile\/[^/]+\/(?:history|reseed)\/?$/i.test(window.location.pathname)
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
  if (!isPrivateHdHnrPage() || looksLikeSecurityChallenge()) return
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
  if (message?.type === 'seedarr-trigger-capture') captureAndRelay()
})

captureAndRelay()
