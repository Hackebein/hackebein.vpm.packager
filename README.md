# Hackebein's VPM Packager

Create a VRChat package, edit its manifest and export it from the Inspector in Unity 2022.3 or later.

## Get started

1. In VCC or ALCOM, add the [Hackebein listing](https://vpm.hackebein.dev/index.json) or [VPMM listing](https://vpmm.dev/hackebein.vpm.packager.json). Open your project’s package list, search for **Hackebein's VPM Packager** and install it.
2. In Unity, choose **Tools → VPM Packager → Create VPM Package…** or select an existing `package.json` in the Project window.
3. Put your files beside `package.json` or in its subfolders. In the Inspector, set the package ID and version under **Manifest**. Add any required packages under **Dependencies**, then click **Apply**.
4. Under **Export**, review the selected files. Choose **ZIP only** and click **Build ZIP**. The default output folder is `Exports` in your project.

## Upload to VPMM

Open the Inspector’s gear menu and enter your [VPMM API key](https://vpmm.dev/). Choose **VPMM** to upload or **ZIP + VPMM** to keep a local copy too.

Keep `ProjectSettings/VpmPackagerSettings.json` out of source control. It contains your saved keys.
