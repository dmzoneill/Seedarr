# Seedarr Browser Relay extension

This Chrome MV3 extension lets a user import rendered PrivateHD HnR/history and active/seeding pages from an already-authenticated desktop tab into Seedarr.

## What it does

1. Configure the Seedarr URL once in the extension popup and grant access to that Seedarr origin.
2. Keep an authenticated PrivateHD tab open once. The content script discovers available HnR/history and active/seeding links from the authenticated page, then the service worker queues them in inactive temporary tabs.
3. The content script uses a site adapter to classify HnR/history or active/seeding pages, waits for the rendered page to settle, reads only `document.documentElement.outerHTML` and the page URL, and sends a typed payload to the service worker.
4. The service worker claims a short-lived capability and imports the rendered HTML into Seedarr automatically.

The extension does not read cookies, local storage, passwords, browser history, downloads, or page network traffic. It does not navigate the tab, execute arbitrary page JavaScript, or automate challenges. The user completes any site login or security challenge in normal Chrome first.

## Automatic intermittent capture

After discovery, the service worker remembers the capture URLs and schedules a Chrome alarm every 15 minutes. Each alarm queues the discovered URLs and opens them one at a time in inactive temporary tabs (`active: false`), allowing the existing content script to wait for rendered HTML and relay it. The payload includes `pageType: hnr` for HnR/history and `pageType: active` for active/seeding pages. Each temporary tab is closed after relay or after a two-minute timeout. If PrivateHD presents a login or security challenge, complete it manually in Chrome. The extension never exports cookies, bypasses challenges, or automates login.

The scheduled flow starts after Seedarr has been configured and an authenticated PrivateHD page exposes the account profile or HnR URL. No popup interaction is needed after setup.

## Load locally

1. Open `chrome://extensions`.
2. Enable **Developer mode**.
3. Select **Load unpacked** and choose this directory.
4. If the extension was already loaded, click **Reload** on its card so Chrome loads version 0.4.2.
5. Configure the Seedarr URL in the extension popup once.

The extension requests access only to the configured Seedarr origin. PrivateHD pages are detected by the content script's adapter. Additional sites can implement the same adapter shape and generic typed payload without changing the relay transport.

## API flow

The extension claims a short-lived capability directly from the active indexer host:

```http
POST /api/v1/hnr/relay/claim
Content-Type: application/json

{"clientId":"<generated-client-id>","hosts":["privatehd.to"]}
```

The extension then imports rendered HTML through `/api/v1/hnr/relay/import`. The capability is preview-only.

This no-code development mode is intentionally insecure. Any client that can reach Seedarr and presents an allowlisted indexer host can request a capability.

Capabilities are memory-only, expire automatically, and are bound to the extension installation's client ID and one plugin. No browser cookie or Seedarr master API key is transferred.
