const relayMessage = 'seedarr-capture-rendered-page'

function isPrivateHdHnrPage() {
  const host = window.location.hostname.toLowerCase()
  const path = `${window.location.pathname}${window.location.search}`.toLowerCase()
  return (host === 'privatehd.to' || host.endsWith('.privatehd.to')) &&
    /(hit.?and.?run|hnr|history|my.?hit)/i.test(path)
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

captureAndRelay()
