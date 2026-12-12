import hashlib
import io
import json
import unittest
import zipfile
from unittest.mock import patch

import publish

REPO = "Hackebein/hackebein.vpm.packager"
PACKAGE = "hackebein.vpm.packager"
TAG = "v1.2.3"
URL = f"https://github.com/{REPO}/releases/download/{TAG}/{PACKAGE}-1.2.3.zip"


def zip_bytes(name=PACKAGE, version="1.2.3"):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as archive:
        archive.writestr("package.json", json.dumps({"name": name, "version": version}))
    return buffer.getvalue()


class PublisherTests(unittest.TestCase):
    def setUp(self):
        self.payload = zip_bytes()
        self.sha = hashlib.sha256(self.payload).hexdigest()
        self.release = publish.Release(REPO, TAG, PACKAGE, "1.2.3", 42, URL, self.sha)
        self.groups_url = publish.VPMM + self.release.groups_path

    def github_doc(self, tag=TAG, **update):
        return {
            "tag_name": tag,
            "draft": False,
            "prerelease": False,
            "published_at": "2026-12-01T00:00:00Z",
            "assets": [{
                "id": 42, "name": f"{PACKAGE}-1.2.3.zip", "state": "uploaded",
                "digest": "sha256:" + self.sha, "browser_download_url": URL,
            }],
            **update,
        }

    def test_release_selection(self):
        with patch.object(publish, "github_release", return_value=self.github_doc()):
            self.assertEqual(publish.resolve_release(REPO, TAG), self.release)
        with patch.object(publish, "github_release", return_value=self.github_doc("v1.2.3-beta.1")):
            self.assertIsNone(publish.resolve_release(REPO, "v1.2.3-beta.1"))
        with patch.object(publish, "github_release", return_value=self.github_doc(prerelease=True)):
            self.assertIsNone(publish.resolve_release(REPO, TAG))

    def test_rejects_drafts_and_missing_assets(self):
        for label, attributes, message in (
            ("draft", {"draft": True}, "no published GitHub release"),
            ("missing ZIP", {"assets": []}, "Expected one published ZIP"),
        ):
            with self.subTest(label=label), patch.object(publish, "github_release", return_value=self.github_doc(**attributes)):
                with self.assertRaisesRegex(RuntimeError, message):
                    publish.resolve_release(REPO, TAG)

    def test_verifies_archive_digest_and_identity(self):
        with patch.object(publish.urllib.request, "urlopen", return_value=io.BytesIO(self.payload)):
            publish.check_archive(URL, self.release, inspect_manifest=True)
        changed = zip_bytes(version="2.0.0")
        with patch.object(publish.urllib.request, "urlopen", return_value=io.BytesIO(changed)):
            with self.assertRaisesRegex(RuntimeError, "SHA-256 differs"):
                publish.check_archive(URL, self.release, inspect_manifest=True)
        wrong = publish.Release(REPO, TAG, PACKAGE, "1.2.3", 42, URL, hashlib.sha256(changed).hexdigest())
        with patch.object(publish.urllib.request, "urlopen", return_value=io.BytesIO(changed)):
            with self.assertRaisesRegex(RuntimeError, "ZIP manifest"):
                publish.check_archive(URL, wrong, inspect_manifest=True)

    def test_feed_conflict(self):
        feed = {"packages": {PACKAGE: {"versions": {"1.2.3": {"sha256": "0" * 64}}}}}
        with patch.object(publish, "request_json", return_value=feed):
            with self.assertRaisesRegex(RuntimeError, "Conflicting release"):
                publish.feed_release(publish.BRANDED_FEED, self.release)

    def test_missing_group(self):
        with patch.object(publish, "request_json", return_value=[{"name": "Public", "id": "p"}]):
            with self.assertRaisesRegex(RuntimeError, "Hackebein Listing"):
                publish.group_ids("fixture-key")

    def test_new_archive_retry_and_read_only(self):
        for label, known, validate in (
            ("first publication", False, False),
            ("already linked", True, False),
            ("read-only", True, True),
        ):
            with self.subTest(label=label):
                writes = []
                document = {
                    "name": PACKAGE, "version": "1.2.3", "sha256": self.sha, "indexEligible": True,
                    "compat": {"verify": {"matrix": [{"compileStatus": "pass"}]}}, "urls": [URL],
                }
                listed = {**document, "url": URL}

                def request(method, url, *, key="", body=None, allow_missing=False):
                    if method == "POST":
                        writes.append((url, body))
                        return {"id": "job"} if url.endswith("/upload") else {"groupIds": ["p", "h", "existing"]}
                    if url.endswith("/api/groups"):
                        return [{"name": "Public", "id": "p"}, {"name": "Hackebein Listing", "id": "h"}]
                    if url == self.groups_url:
                        return {"groupIds": ["p", "h"]} if known else None
                    if "/api/search/packages?" in url:
                        return {"results": [document]}
                    if url.endswith("/api/queue/job"):
                        return {"Completed": 2}
                    if url in (publish.BRANDED_FEED, publish.SHARED_FEED):
                        self.assertEqual(key, "")
                        return {"packages": {PACKAGE: {"versions": {"1.2.3": listed}}}}
                    self.fail(f"unexpected {method} {url}")

                with patch.object(publish, "request_json", side_effect=request), \
                     patch.object(publish, "resolve_release", return_value=self.release), \
                     patch.object(publish, "check_archive") as download:
                    publish.publish(self.release, "fixture-key", validate_only=validate)
                download.assert_called_once_with(URL, self.release, inspect_manifest=False)
                if validate:
                    self.assertEqual(writes, [])
                else:
                    self.assertEqual(writes[-1], (self.groups_url, {"groupIds": ["p", "h"]}))
                    if not known:
                        self.assertEqual(writes[0], (publish.VPMM + "/upload", {
                            "url": f"https://github.com/{REPO}",
                            "packages": [{"name": PACKAGE, "releases": [URL]}],
                        }))
                    self.assertEqual(len(writes), 1 if known else 2)


if __name__ == "__main__":
    unittest.main()
