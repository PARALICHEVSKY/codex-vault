#!/usr/bin/env python3
"""Publish a Codex Vault Windows build to the update server.

Uploads the Windows installer, verifies SHA-256 on the server, and atomically replaces
the update manifest. SSH password is read from an environment variable (SRV_PASS
by default) and is never written to disk or printed.

Example:
  python publish_update.py --exe ..\\release\\2.13.0\\Codex-Vault-Setup-2.13.0-win-x64.exe --version 2.13.0 \
      --notes-file notes-ru.txt
"""
from __future__ import annotations

import argparse
import gzip
import hashlib
import json
import os
import shutil
import sys
import tempfile
import time

import paramiko


def sha256_file(path: str) -> tuple[str, int]:
    digest = hashlib.sha256()
    size = 0
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
            size += len(chunk)
    return digest.hexdigest(), size


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--notes", default="")
    parser.add_argument("--notes-file", default="")
    parser.add_argument("--host", default="vault.oreoai.online")
    parser.add_argument("--user", default="root")
    parser.add_argument("--base-url", default="https://vault.oreoai.online")
    parser.add_argument("--remote-dir", default="/var/www/vault-updates")
    parser.add_argument("--password-env", default="SRV_PASS")
    args = parser.parse_args()

    exe = os.path.abspath(args.exe)
    if not os.path.isfile(exe):
        print(f"exe not found: {exe}", file=sys.stderr)
        return 2
    version = args.version.strip().lstrip("vV")
    parts = version.split(".")
    if len(parts) != 3 or not all(p.isdigit() for p in parts):
        print("version must be X.Y.Z", file=sys.stderr)
        return 2
    notes = args.notes
    if args.notes_file:
        with open(args.notes_file, "r", encoding="utf-8") as handle:
            notes = handle.read()
    notes = notes.strip()[:4000]

    password = os.environ.get(args.password_env)
    if not password:
        print(f"environment variable {args.password_env} is not set", file=sys.stderr)
        return 2

    digest, size = sha256_file(exe)
    filename = f"Codex-Vault-Setup-{version}-win-x64.exe"
    if os.path.basename(exe) != filename:
        parser.error(f"Expected installer {filename}")
    print(f"local: {exe}\nsize={size} sha256={digest}")

    client = paramiko.SSHClient()
    client.set_missing_host_key_policy(paramiko.AutoAddPolicy())
    client.connect(args.host, username=args.user, password=password, timeout=25, look_for_keys=False, allow_agent=False)
    tmp = tempfile.mkdtemp(prefix="vault-publish-")
    gz_path = os.path.join(tmp, filename + ".gz")
    manifest_path = os.path.join(tmp, "win-x64.json")
    try:
        # Keep the server transfer format. Setup already compresses the payload.
        with open(exe, "rb") as src, gzip.open(gz_path, "wb", compresslevel=1) as dst:
            shutil.copyfileobj(src, dst, 1024 * 1024)
        manifest = {
            "version": version,
            "url": f"{args.base_url.rstrip('/')}/updates/{filename}",
            "sha256": digest,
            "size": size,
            "notes": notes,
            "publishedAt": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        }
        with open(manifest_path, "w", encoding="utf-8", newline="\n") as handle:
            json.dump(manifest, handle, ensure_ascii=False, indent=2)
            handle.write("\n")

        sftp = client.open_sftp()
        for command in (
            f"mkdir -p {args.remote_dir}",
            f"chown root:www-data {args.remote_dir}",
            f"chmod 755 {args.remote_dir}",
        ):
            _stdin, stdout, stderr = client.exec_command(command)
            if stdout.channel.recv_exit_status() != 0:
                raise RuntimeError(stderr.read().decode("utf-8", "replace"))
        remote_gz = f"{args.remote_dir}/.{filename}.gz.tmp"
        remote_exe_tmp = f"{args.remote_dir}/.{filename}.tmp"
        remote_exe = f"{args.remote_dir}/{filename}"
        remote_manifest_tmp = f"{args.remote_dir}/.win-x64.json.tmp"
        remote_manifest = f"{args.remote_dir}/win-x64.json"
        print(f"uploading {os.path.getsize(gz_path) / 1048576:.1f} MiB compressed...")
        sftp.put(gz_path, remote_gz)
        sftp.put(manifest_path, remote_manifest_tmp)
        sftp.close()
        remote_script = (
            f"set -e; gunzip -c {remote_gz} > {remote_exe_tmp}; "
            f"got=$(sha256sum {remote_exe_tmp} | cut -d' ' -f1); "
            f"test \"$got\" = \"{digest}\"; "
            f"chmod 644 {remote_exe_tmp} {remote_manifest_tmp}; "
            f"mv -f {remote_exe_tmp} {remote_exe}; rm -f {remote_gz}; "
            f"mv -f {remote_manifest_tmp} {remote_manifest}; "
            f"ls -lh {remote_exe} {remote_manifest}"
        )
        _stdin, stdout, stderr = client.exec_command(remote_script, timeout=180)
        out = stdout.read().decode("utf-8", "replace")
        err = stderr.read().decode("utf-8", "replace")
        code = stdout.channel.recv_exit_status()
        if code != 0:
            print(out, err, file=sys.stderr)
            return 1
        print(out.strip())
        print(f"published {manifest['url']}")
        return 0
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
        client.close()


if __name__ == "__main__":
    raise SystemExit(main())
