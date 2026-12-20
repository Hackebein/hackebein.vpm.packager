# Hackebein's VPM Packager

Create a VRChat package, edit its manifest and export it from Unity’s Inspector.

## Get started

1. Add the [Hackebein listing](https://vpm.hackebein.dev/index.json) or [VPMM listing](https://vpmm.dev/hackebein.vpm.packager.json) to VCC or ALCOM. Install `hackebein.vpm.packager` in a Unity 2022.3 or newer project.
2. In Unity, choose **Tools → VPM Packager → Create VPM Package…** or select an existing `package.json` in the Project window.
3. Put your files beside `package.json` or in its subfolders. In the Inspector, set the package ID and version under **Manifest**. Add any required packages under **Dependencies**, then click **Apply**.
4. Under **Export**, review the selected files. Choose **ZIP only** and click **Build ZIP**. The default output folder is `Exports` in your project.

## Upload to VPMM

Open the Inspector’s gear menu and enter your [VPMM API key](https://vpmm.dev/). Choose **VPMM** to upload or **ZIP + VPMM** to keep a local copy too.

Keep `ProjectSettings/VpmPackagerSettings.json` out of source control. It contains your saved keys.
