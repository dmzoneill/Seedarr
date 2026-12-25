# Seedarr Browser Relay extension

This Chrome MV3 extension lets a user import a rendered HnR page from an already-authenticated desktop tab into Seedarr.

## What it does

1. The user opens the indexer's HnR page in Chrome and opens the extension popup.
2. The user enters the Seedarr URL once. The extension automatically requests a short-lived capability for the active indexer host without a pairing code.
3. The extension automatically reads only `document.documentElement.outerHTML` and the page URL from the active tab.
4. Seedarr validates the short-lived capability, plugin binding, client binding, HTTPS scheme, and indexer host before parsing the page with the existing HnR plugin.

The extension does not read cookies, local storage, passwords, browser history, downloads, or page network traffic. It does not navigate the tab, execute arbitrary page JavaScript, or automate challenges. The user completes any site login or security challenge in normal Chrome first.

## Load locally

1. Open `chrome://extensions`.
2. Enable **Developer mode**.
3. Select **Load unpacked** and choose this directory.
4. Configure the Seedarr URL in the extension popup.

The extension requests access only to the configured Seedarr origin and uses `activeTab` for the current indexer tab after the user presses a button.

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
