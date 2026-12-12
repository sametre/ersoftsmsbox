"""Run as root on the existing update host after uploading this directory."""

import hashlib
import json
import os
import pwd
import secrets
import shutil
import subprocess
import tempfile
import time
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

SOURCE = Path(__file__).resolve().parent
CONFIG = Path("/etc/cloudflared/config.yml")
ENVIRONMENT = Path("/etc/ersoft-whatsapp.env")
SERVICE = "ersoft-whatsapp-webhook.service"
DESTINATION = Path("/opt/ersoft-whatsapp")


def run(*args):
    return subprocess.check_output(args, text=True).strip()


def atomic_write(path, data, mode):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        temporary = Path(stream.name)
        stream.write(data)
    temporary.chmod(mode)
    os.replace(temporary, path)


def health():
    with urllib.request.urlopen("http://127.0.0.1:9081/health", timeout=3) as response:
        assert json.load(response)["ok"]


def main():
    assert os.geteuid() == 0, "Run with sudo"
    compile((SOURCE / "webhook.py").read_bytes(), "webhook.py", "exec")
    package = Path("/opt/ersoft-update/releases/ERSoftSMSBox.zip")
    update_hash = hashlib.sha256(package.read_bytes()).hexdigest()
    update_pid = run("systemctl", "show", "ersoft-update.service", "-p", "MainPID", "--value")
    update_environment = dict(item.split(b"=", 1) for item in Path(f"/proc/{update_pid}/environ").read_bytes().split(b"\0") if b"=" in item)
    update_key = update_environment[b"APP_KEY"].decode()

    def update_version():
        request = urllib.request.Request("http://127.0.0.1:8080/version", headers={"X-App-Key": update_key})
        with urllib.request.urlopen(request, timeout=5) as response:
            return json.load(response)["version"]

    previous_version = update_version()
    original = CONFIG.read_text()
    marker = "  - hostname: temasre.shop\n"
    route = marker + "    path: ^/webhooks/netgsm/whatsapp/.*$\n    service: http://127.0.0.1:9081\n"
    updated = original if route in original else original.replace(marker, route + marker, 1)
    assert route in updated and "service: http://localhost:8080" in updated, "Unexpected tunnel configuration"
    backup = Path("/var/backups/ersoft-whatsapp") / datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    backup.mkdir(parents=True, mode=0o700)
    shutil.copy2(CONFIG, backup / "cloudflared-config.yml")
    for name in ["webhook.py", SERVICE]:
        previous = DESTINATION / name if name == "webhook.py" else Path("/etc/systemd/system") / name
        if previous.exists():
            shutil.copy2(previous, backup / name)
    try:
        pwd.getpwnam("ersoft-whatsapp")
    except KeyError:
        run("useradd", "--system", "--user-group", "--home-dir", "/nonexistent", "--shell", "/usr/sbin/nologin", "ersoft-whatsapp")
    if not ENVIRONMENT.exists():
        atomic_write(ENVIRONMENT, ("WHATSAPP_WEBHOOK_TOKEN=" + secrets.token_hex(32) + "\n").encode(), 0o600)
    else:
        ENVIRONMENT.chmod(0o600)
    DESTINATION.mkdir(exist_ok=True, mode=0o755)
    atomic_write(DESTINATION / "webhook.py", (SOURCE / "webhook.py").read_bytes(), 0o644)
    atomic_write(Path("/etc/systemd/system") / SERVICE, (SOURCE / SERVICE).read_bytes(), 0o644)
    run("systemctl", "daemon-reload")
    run("systemctl", "enable", SERVICE)
    run("systemctl", "restart", SERVICE)
    for attempt in range(15):
        try:
            health()
            break
        except (OSError, ValueError):
            if attempt == 14:
                raise
            time.sleep(1)
    validation = backup / "candidate-config.yml"
    validation.write_text(updated)
    try:
        run("cloudflared", "tunnel", "--config", str(validation), "ingress", "validate")
        if updated != original:
            atomic_write(CONFIG, updated.encode(), 0o600)
            run("systemctl", "restart", "cloudflared.service")
        assert run("systemctl", "is-active", "cloudflared.service") == "active"
        assert update_version() == previous_version, "Update service version changed"
        assert hashlib.sha256(package.read_bytes()).hexdigest() == update_hash, "Update package changed"
        print(json.dumps({"ok": True, "backup": str(backup), "webhook_service": run("systemctl", "is-active", SERVICE), "update_version": previous_version, "update_package_preserved": True, "external_https_verification_required": True}))
    except Exception:
        atomic_write(CONFIG, original.encode(), 0o600)
        run("systemctl", "restart", "cloudflared.service")
        raise


if __name__ == "__main__":
    main()
