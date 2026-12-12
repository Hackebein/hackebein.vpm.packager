from __future__ import annotations

import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import zipfile
from dataclasses import dataclass

VPMM = "https://vpmm.dev"
BRANDED_FEED = "https://vpm.hackebein.dev/index.json"
SHARED_FEED = f"{VPMM}/hackebein.json"
REPOSITORIES = {
    "hackebein/hackebein.vpm.packager": ("hackebein.vpm.packager", "v"),
    "hackebein/hackebein.dependency-finder": ("hackebein.dependency-finder", "dependency-finder-v"),
}
RELEASE_GROUPS = ("Public", "Hackebein Listing")
NUMBER = r"(?:0|[1-9][0-9]*)"
PRERELEASE_ID = r"(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)"
SEMVER = re.compile(
    rf"{NUMBER}\.{NUMBER}\.{NUMBER}(?P<prerelease>-(?:{PRERELEASE_ID})(?:\.{PRERELEASE_ID})*)?"
    r"(?:\+[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?"
)
TRANSIENT_HTTP = {429, 502, 503, 504}
ARCHIVE_LIMIT = 1_000_000_000


@dataclass(frozen=True)
class Release:
    repository: str
    tag: str
    package: str
    version: str
    asset_id: int
    url: str
    sha256: str

    @property
    def groups_path(self) -> str:
        fields = (self.package, self.version, self.sha256)
        escaped = "/".join(urllib.parse.quote(value, safe="") for value in fields)
        return f"/api/packages/{escaped}/groups"


class TemporaryReadError(RuntimeError):
    pass


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def github_release(repository: str, tag: str) -> dict:
    encoded_tag = urllib.parse.quote(tag, safe="")
    result = subprocess.run(
        ["gh", "api", f"repos/{repository}/releases/tags/{encoded_tag}"],
        check=True, stdout=subprocess.PIPE, text=True, timeout=60,
    )
    return json.loads(result.stdout)


def resolve_release(repository: str, tag: str) -> Release | None:
    try:
        package, prefix = REPOSITORIES[repository.lower()]
    except KeyError:
        raise RuntimeError("The workflow repository has no VPM release route.") from None
    version = tag.removeprefix(prefix)
    semver = SEMVER.fullmatch(version)
    if not tag.startswith(prefix) or semver is None:
        raise RuntimeError("The tag does not match the repository's release version format.")
    doc = github_release(repository, tag)
    if doc.get("tag_name") != tag or doc.get("draft") is not False or not doc.get("published_at"):
        raise RuntimeError("The specified tag has no published GitHub release.")
    if doc.get("prerelease") or semver["prerelease"]:
        return None
    filename = f"{package}-{version}.zip"
    assets = [asset for asset in doc.get("assets", []) if asset.get("name") == filename]
    if len(assets) != 1 or assets[0].get("state") != "uploaded":
        raise RuntimeError(f"Expected one published ZIP asset named {filename}.")
    asset = assets[0]
    digest = str(asset.get("digest") or "").removeprefix("sha256:")
    url = str(asset.get("browser_download_url") or "")
    parsed = urllib.parse.urlsplit(url)
    expected_path = f"/{repository}/releases/download/{tag}/{filename}"
    if (
        not re.fullmatch(r"[a-f0-9]{64}", digest)
        or parsed.scheme != "https"
        or parsed.netloc != "github.com"
        or urllib.parse.unquote(parsed.path).casefold() != expected_path.casefold()
        or parsed.query or parsed.fragment
    ):
        raise RuntimeError("GitHub did not provide a verified digest and publisher URL for the ZIP.")
    return Release(repository, tag, package, version, int(asset["id"]), url, digest)


def check_archive(url: str, release: Release, *, inspect_manifest: bool) -> None:
    parsed = urllib.parse.urlsplit(url)
    if parsed.scheme != "https" or not parsed.hostname or parsed.username is not None:
        raise RuntimeError("The download URL is invalid.")
    request = urllib.request.Request(url, headers={"User-Agent": "Hackebein VPM publisher"})
    with tempfile.TemporaryFile(dir=os.environ.get("RUNNER_TEMP") or os.getcwd()) as file:
        digest = hashlib.sha256()
        size = 0
        with urllib.request.urlopen(request, timeout=60) as response:
            for chunk in iter(lambda: response.read(1024 * 1024), b""):
                size += len(chunk)
                if size > ARCHIVE_LIMIT:
                    raise RuntimeError("The VPM ZIP exceeds the supported archive size.")
                digest.update(chunk)
                if inspect_manifest:
                    file.write(chunk)
        if digest.hexdigest() != release.sha256:
            raise RuntimeError("The download SHA-256 differs from the GitHub release ZIP.")
        if inspect_manifest:
            with zipfile.ZipFile(file) as archive:
                if archive.namelist().count("package.json") != 1:
                    raise RuntimeError("The ZIP must contain one root package.json.")
                manifest = json.loads(archive.read("package.json"))
            if (manifest.get("name"), manifest.get("version")) != (release.package, release.version):
                raise RuntimeError("The ZIP manifest does not match the published release tag.")


def request_json(method: str, url: str, *, key: str = "", body: dict | None = None, allow_missing: bool = False):
    headers = {"User-Agent": "Hackebein VPM publisher", "Cache-Control": "no-cache"}
    if key:
        headers["Authorization"] = f"Bearer {key}"
    payload = None
    if body is not None:
        payload = json.dumps(body).encode("utf-8")
        headers["Content-Type"] = "application/json"
    request = urllib.request.Request(url, data=payload, headers=headers, method=method)
    opener = urllib.request.build_opener(NoRedirect()) if key else urllib.request.build_opener()
    try:
        with opener.open(request, timeout=60) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        if allow_missing and error.code == 404:
            return None
        if method == "GET" and error.code in TRANSIENT_HTTP:
            raise TemporaryReadError(f"temporarily unavailable (HTTP {error.code})") from None
        raise RuntimeError(f"{method} {urllib.parse.urlsplit(url).path} returned HTTP {error.code}") from None
    except (TimeoutError, urllib.error.URLError):
        if method == "GET":
            raise TemporaryReadError("temporary connection failure") from None
        raise RuntimeError(f"{method} {urllib.parse.urlsplit(url).path} did not complete") from None


def group_ids(key: str) -> list[str]:
    groups = request_json("GET", f"{VPMM}/api/groups", key=key)
    result = []
    for name in RELEASE_GROUPS:
        matches = [group["id"] for group in groups if group.get("name") == name and group.get("id")]
        if len(matches) != 1:
            raise RuntimeError(f"Expected exactly one VPMM group named {name}.")
        result.append(matches[0])
    if len(set(result)) != len(RELEASE_GROUPS):
        raise RuntimeError("The release groups must be distinct.")
    return result


def lookup_release(release: Release, key: str) -> dict | None:
    query = urllib.parse.urlencode({
        "name": release.package, "version": release.version,
        "archiveSha256": release.sha256, "latestOnly": "false",
    })
    result = request_json("GET", f"{VPMM}/api/search/packages?{query}", key=key)
    return next((
        doc for doc in result.get("results", [])
        if (doc.get("name"), doc.get("version"), doc.get("sha256"))
        == (release.package, release.version, release.sha256)
    ), None)


def feed_release(feed: str, release: Release) -> dict | None:
    doc = request_json("GET", feed)
    package = doc["packages"].get(release.package, {})
    entry = package.get("versions", {}).get(release.version)
    if entry is not None:
        hashes = {entry[key].lower() for key in ("sha256", "zipSHA256") if entry.get(key)}
        if hashes != {release.sha256} or (entry.get("name"), entry.get("version")) != (release.package, release.version):
            raise RuntimeError(f"Conflicting release identity in {feed}")
    return entry


def wait_for(check, description: str, *, seconds: int):
    deadline = time.monotonic() + seconds
    heartbeat = 0
    while True:
        try:
            result = check()
            if result:
                return result
        except TemporaryReadError:
            pass
        now = time.monotonic()
        if now >= deadline:
            raise RuntimeError(f"Timed out waiting for {description}.")
        if now >= heartbeat:
            print(f"Waiting for {description}", flush=True)
            heartbeat = now + 60
        time.sleep(10)


def import_release(release: Release, key: str) -> str:
    result = request_json("POST", f"{VPMM}/upload", key=key, body={
        "url": f"https://github.com/{release.repository}",
        "packages": [{"name": release.package, "releases": [release.url]}],
    })
    return str(result["id"])


def check_import(job: str, key: str) -> bool:
    data = request_json("GET", f"{VPMM}/api/queue/{urllib.parse.quote(job, safe='')}", key=key)
    counts = {name.lower(): value for name, value in data.items()}
    if counts.get("failed", 0):
        raise RuntimeError(f"VPMM import {job} failed.")
    return counts.get("completed", 0) > 0 and not (counts.get("pending", 0) or counts.get("processing", 0))


def verified_release(release: Release, key: str) -> dict | None:
    doc = lookup_release(release, key)
    if not doc or not (doc.get("compat") or {}).get("verify", {}).get("matrix"):
        return None
    if release.url not in (doc.get("urls") or []):
        return None
    if doc.get("indexEligible") is not True:
        raise RuntimeError("VPMM marks the exact release archive ineligible for public installation.")
    return doc


def publish(release: Release, key: str, *, validate_only: bool) -> None:
    targets = group_ids(key)
    url = f"{VPMM}{release.groups_path}"
    memberships = request_json("GET", url, key=key, allow_missing=True)
    for feed in (BRANDED_FEED, SHARED_FEED):
        feed_release(feed, release)
    if validate_only:
        if memberships is None or verified_release(release, key) is None:
            raise RuntimeError("VPMM has no verified account link for this exact publisher ZIP.")
        if not set(targets).issubset(memberships.get("groupIds") or []):
            raise RuntimeError("The exact archive is missing a release group.")
    else:
        doc = lookup_release(release, key)
        if memberships is None or not doc or release.url not in (doc.get("urls") or []):
            job = import_release(release, key)
            print(f"VPMM import job {job}", flush=True)
            wait_for(lambda: check_import(job, key), "the VPMM import", seconds=18000)
        wait_for(lambda: verified_release(release, key), "exact VPMM verification", seconds=18000)
        if resolve_release(release.repository, release.tag) != release:
            raise RuntimeError("The published GitHub asset changed during verification.")
        result = request_json("POST", url, key=key, body={"groupIds": targets})
        if not set(targets).issubset(result.get("groupIds") or []):
            raise RuntimeError("The exact archive is missing a release group.")

    def branded_with_shared():
        branded = feed_release(BRANDED_FEED, release)
        shared = feed_release(SHARED_FEED, release)
        return branded if shared else None

    manifest = wait_for(branded_with_shared, "both feeds to advertise the same ZIP", seconds=0 if validate_only else 900)
    check_archive(manifest.get("url") or "", release, inspect_manifest=False)
    print(f"Verified both listings and the branded ZIP for {release.package}@{release.version} ({release.sha256})", flush=True)


def main() -> None:
    release = resolve_release(os.environ["GITHUB_REPOSITORY"], os.environ["VPM_RELEASE_TAG"])
    if release is None:
        print("Stable releases are published through this action.")
        return
    check_archive(release.url, release, inspect_manifest=True)
    key = os.environ.get("VPMM_API_KEY", "").strip()
    if not key:
        raise RuntimeError("Configure VPMM_API_KEY in this repository's release environment.")
    publish(release, key, validate_only=os.environ.get("VPM_VALIDATE_ONLY") == "true")


if __name__ == "__main__":
    try:
        main()
    except (KeyError, OSError, RuntimeError, ValueError, subprocess.SubprocessError, zipfile.BadZipFile) as error:
        print(f"VPMM publishing failed: {error}", file=sys.stderr)
        sys.exit(1)
