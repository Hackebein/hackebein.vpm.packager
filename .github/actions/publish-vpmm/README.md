# VPM release publishing

The tag workflow publishes the exact GitHub release ZIP to Public and Hackebein Listing. Dependency Finder calls the same action at a reviewed commit. Both use a separately revocable VPMM administrator key named `VPMM_API_KEY` in the `vpm-release` GitHub environment. Limit that environment to the release tags and the default branch used for retry.

From Actions, run Build Release (tag) on main with the existing published tag to retry publication. Select **Check both listings without uploading** to run a read-only check. Confirm the job reports the archive SHA-256 and verifies both listings and the branded download.

Run the offline publisher checks with `python -B -m unittest discover -s .github/actions/publish-vpmm -v`.
