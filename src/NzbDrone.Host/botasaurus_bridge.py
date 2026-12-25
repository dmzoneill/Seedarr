#!/usr/bin/env python3
"""Manual-only Botasaurus browser bridge for the PrivateHD HnR session.

The process speaks one JSON request and one JSON response per line on stdin/stdout.
It deliberately does not expose cookies, storage, arbitrary JavaScript, proxy
configuration, or CAPTCHA automation. The user completes any login challenge
through the screenshot/input endpoints owned by Seedarr.
"""

import base64
import json
import os
import psutil
import subprocess
import sys
import tempfile
import time
import traceback
import urllib.parse
import uuid
from pathlib import Path

# Botasaurus and Chrome may write diagnostic output. Keep stdout reserved for RPC.
_PROTOCOL_OUT = sys.stdout
sys.stdout = sys.stderr

from botasaurus_driver import Driver, cdp  # noqa: E402
from botasaurus_driver.core import browser as _botasaurus_browser  # noqa: E402

_ALLOWED_HOSTS = {"privatehd.to", "www.privatehd.to", "tracker.privatehd.to"}
_PRIVATEHD_LOGIN_URL = "https://privatehd.to/auth/login"
_ORIGINAL_ENSURE_CHROME_IS_ALIVE = _botasaurus_browser.ensure_chrome_is_alive


def _wait_for_chrome(url):
    deadline = time.monotonic() + 30
    last_error = None
    while time.monotonic() < deadline:
        try:
            return _ORIGINAL_ENSURE_CHROME_IS_ALIVE(url)
        except Exception as exc:
            last_error = exc
            time.sleep(0.25)
    raise last_error or RuntimeError("Chrome did not become ready.")


_botasaurus_browser.ensure_chrome_is_alive = _wait_for_chrome


def _profile_is_in_use(profile: Path) -> bool:
    profile_text = str(profile)
    for process in psutil.process_iter(["name", "cmdline", "status"]):
        try:
            name = (process.info.get("name") or "").lower()
            status = (process.info.get("status") or "").lower()
            command_line = " ".join(process.info.get("cmdline") or [])
            if "chrome" in name and status != psutil.STATUS_ZOMBIE and profile_text in command_line:
                return True
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            continue
    return False


def _remove_stale_profile_locks(profile: Path) -> None:
    if _profile_is_in_use(profile):
        raise RuntimeError("The PrivateHD browser profile is already in use.")
    for lock_name in ("SingletonLock", "SingletonCookie", "SingletonSocket"):
        try:
            (profile / lock_name).unlink(missing_ok=True)
        except OSError:
            pass


def _allowed_url(value: str) -> bool:
    parsed = urllib.parse.urlparse(value or "")
    return parsed.scheme == "https" and (parsed.hostname or "").lower() in _ALLOWED_HOSTS


def _status(driver, session_id: str, plugin_id: str, created_at: str, expires_at: str):
    url = driver.current_url or "about:blank"
    page_text = (driver.page_text or "").lower()
    challenge = any(marker in page_text for marker in (
        "cloudflare", "turnstile", "just a moment", "security verification",
        "verify you are human", "performing security verification",
    ))
    path = urllib.parse.urlparse(url).path.lower()
    authenticated = (
        not challenge
        and not path.startswith("/auth/login")
        and not path.rstrip("/").endswith("/login")
        and (path.startswith("/profile/") or bool(driver.run_js(
            "return !!document.querySelector(\"a[href*='/logout' i], form[action*='/logout' i]\")"
        )))
    )
    state = "challenge_required" if challenge else "authenticated" if authenticated else "login_required"
    return {
        "sessionId": session_id,
        "pluginId": plugin_id,
        "status": state,
        "url": url,
        "createdAt": created_at,
        "expiresAt": expires_at,
        "authenticated": authenticated,
    }


class Bridge:
    def __init__(self):
        self.driver = None
        self.session_id = None
        self.plugin_id = None
        self.created_at = None
        self.expires_at = None
        self.challenge_seen = False
        self.challenge_clear_polls = 0
        configured_profile = os.environ.get(
            "SEEDARR__BOTASAURUS_PROFILE", "/config/hnr/browser/privatehd"
        )
        self.profile = Path(configured_profile)
        self.profile.mkdir(parents=True, exist_ok=True)
        os.chmod(self.profile, 0o700)
        self.display = None
        self.display_name = os.environ.get("SEEDARR__BOTASAURUS_DISPLAY", ":99")
        self.display = subprocess.Popen([
            "Xvfb",
            self.display_name,
            "-screen", "0", "1920x1080x24",
            "-nolisten", "tcp",
        ], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        os.environ["DISPLAY"] = self.display_name
        time.sleep(0.5)

    def start(self, plugin_id: str, url: str):
        if not _allowed_url(url):
            raise ValueError("Browser navigation is restricted to PrivateHD.")
        if self.driver is None:
            _remove_stale_profile_locks(self.profile)
            self.driver = Driver(
                headless=False,
                enable_xvfb_virtual_display=False,
                profile=str(self.profile),
                window_size=(1280, 900),
                chrome_executable_path="/usr/bin/google-chrome-stable",
                arguments=[
                    "--no-sandbox",
                    "--disable-dev-shm-usage",
                    "--disable-gpu",
                    "--disable-software-rasterizer",
                    "--no-zygote",
                    "--no-first-run",
                    "--no-default-browser-check",
                ],
            )
        self.driver.get(url, timeout=60)
        self.session_id = self.session_id or uuid.uuid4().hex
        self.plugin_id = plugin_id
        from datetime import datetime, timedelta, timezone
        now = datetime.now(timezone.utc)
        self.created_at = self.created_at or now.isoformat()
        self.expires_at = (now + timedelta(minutes=30)).isoformat()
        return _status(self.driver, self.session_id, plugin_id, self.created_at, self.expires_at)

    def status(self):
        result = _status(self.driver, self.session_id, self.plugin_id, self.created_at, self.expires_at)
        if result["status"] == "challenge_required":
            self.challenge_seen = True
            self.challenge_clear_polls = 0
            return result

        if self.challenge_seen and not result["authenticated"]:
            self.challenge_clear_polls += 1
            path = urllib.parse.urlparse(result["url"]).path.lower()
            if self.challenge_clear_polls >= 2 and not path.startswith("/auth/login"):
                # The user has completed the challenge, but the site returned
                # to an intermediate page. Resume the normal login flow. This
                # never attempts to solve or bypass the challenge itself.
                self.driver.get(_PRIVATEHD_LOGIN_URL, timeout=60)
                self.challenge_clear_polls = 0
                result = _status(self.driver, self.session_id, self.plugin_id, self.created_at, self.expires_at)

        return result

    def input(self, value):
        if self.driver is None:
            raise RuntimeError("Browser session is not started.")
        # System.Text.Json may serialize the BrowserInput record with PascalCase
        # property names. Normalize keys at the protocol boundary so both
        # direct bridge calls and provider calls use the same contract.
        value = {str(key).lower(): item for key, item in (value or {}).items()}
        kind = str(value.get("type", "")).lower()
        x = float(value.get("x", 0))
        y = float(value.get("y", 0))
        if kind in ("click", "mouse"):
            # click_at_point does not reliably deliver the complete browser
            # event sequence for challenge widgets. Dispatch both transitions
            # through CDP so the page receives mousedown, mouseup, and click.
            self._dispatch_mouse("mousePressed", x, y, buttons=1, click_count=1)
            time.sleep(0.04)
            self._dispatch_mouse("mouseReleased", x, y, buttons=0, click_count=1)
        elif kind in ("mousedown", "mouse_down", "press"):
            self._dispatch_mouse("mousePressed", x, y, buttons=1, click_count=1)
        elif kind in ("mouseup", "mouse_up", "release"):
            self._dispatch_mouse("mouseReleased", x, y, buttons=0, click_count=1)
        elif kind == "wheel":
            self.driver.run_cdp_command(cdp.input_.dispatch_mouse_event(
                "mouseWheel", x=x, y=y,
                delta_x=float(value.get("deltaX", 0)),
                delta_y=float(value.get("deltaY", 0)),
            ))
        elif kind == "text":
            self.driver.run_cdp_command(cdp.input_.insert_text(str(value.get("text", ""))))
        elif kind == "key":
            key = str(value.get("key", ""))
            text = value.get("text")
            self.driver.run_cdp_command(cdp.input_.dispatch_key_event("keyDown", key=key, text=text))
            self.driver.run_cdp_command(cdp.input_.dispatch_key_event("keyUp", key=key))
        else:
            raise ValueError("Unsupported browser input type.")

    def _dispatch_mouse(self, event_type, x, y, buttons, click_count=0):
        self.driver.run_cdp_command(cdp.input_.dispatch_mouse_event(
            event_type,
            x=x,
            y=y,
            button=cdp.input_.MouseButton.LEFT,
            buttons=buttons,
            click_count=click_count,
            pointer_type="mouse",
        ))

    def screenshot(self):
        if self.driver is None:
            raise RuntimeError("Browser session is not started.")
        fd, filename = tempfile.mkstemp(prefix="seedarr-hnr-", suffix=".png")
        os.close(fd)
        try:
            self.driver.save_screenshot(filename)
            return base64.b64encode(Path(filename).read_bytes()).decode("ascii")
        finally:
            try:
                os.unlink(filename)
            except FileNotFoundError:
                pass

    def html(self, url: str):
        if self.driver is None or not self.session_id:
            raise RuntimeError("Browser session is not started.")
        if not _allowed_url(url):
            raise ValueError("Browser navigation is restricted to PrivateHD.")
        state = _status(self.driver, self.session_id, self.plugin_id, self.created_at, self.expires_at)
        if not state["authenticated"]:
            raise RuntimeError("Manual PrivateHD login is required before fetching HnR pages.")
        self.driver.get(url, timeout=60)
        return self.driver.page_html or ""

    def download(self, url: str):
        if self.driver is None or not self.session_id:
            raise RuntimeError("Browser session is not started.")
        if not _allowed_url(url):
            raise ValueError("Browser navigation is restricted to PrivateHD.")
        state = _status(self.driver, self.session_id, self.plugin_id, self.created_at, self.expires_at)
        if not state["authenticated"]:
            raise RuntimeError("Manual PrivateHD login is required before downloading.")
        encoded = json.dumps(url)
        result = self.driver.run_js(
            f"(async()=>{{const r=await fetch({encoded},{{credentials:'include'}});"
            "if(!r.ok) throw new Error('HTTP '+r.status);"
            "const b=new Uint8Array(await r.arrayBuffer());let s='';"
            "for(let i=0;i<b.length;i+=32768)s+=String.fromCharCode(...b.subarray(i,i+32768));"
            "return btoa(s);}})()"
        )
        return result or ""

    def stop(self):
        if self.driver is not None:
            try:
                self.driver.close()
            finally:
                self.driver = None
                self.session_id = None
                self.plugin_id = None
        if self.display is not None:
            self.display.terminate()
            try:
                self.display.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self.display.kill()
            self.display = None

    def handle(self, request):
        operation = request.get("op")
        if operation == "start":
            return self.start(str(request.get("pluginId", "")), str(request.get("url", "")))
        if operation == "status":
            if self.driver is None or not self.session_id:
                return {"status": "stopped"}
            return self.status()
        if operation == "input":
            self.input(request.get("input") or {})
            return {"accepted": True}
        if operation == "screenshot":
            return {"data": self.screenshot()}
        if operation == "html":
            return {"html": self.html(str(request.get("url", "")))}
        if operation == "download":
            return {"data": self.download(str(request.get("url", "")))}
        if operation == "stop":
            self.stop()
            return {"stopped": True}
        raise ValueError("Unsupported browser bridge operation.")


def emit(value):
    _PROTOCOL_OUT.write(json.dumps(value, separators=(",", ":")) + "\n")
    _PROTOCOL_OUT.flush()


def main():
    bridge = Bridge()
    for line in sys.stdin:
        try:
            request = json.loads(line)
            emit({"ok": True, "result": bridge.handle(request)})
        except Exception as exc:
            emit({"ok": False, "error": str(exc)[:300]})
    bridge.stop()


if __name__ == "__main__":
    try:
        main()
    except Exception:
        traceback.print_exc(file=sys.stderr)
        raise
