using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditorInternal;

namespace hackebein.vpm.packager.editor
{
    /// <summary>
    /// Packages/*/package.json must use PackageManifestImporter. An importerOverride
    /// (often forcing TextScriptImporter) makes Unity's import worker loop with
    /// Import Error Code (4) and hands the Inspector to TextAsset editors such as
    /// Markdown Viewer instead of the VPM form.
    /// </summary>
    internal static class VpmPackageJsonImporterGuard
    {
        [InitializeOnLoadMethod]
        private static void Init()
        {
            EditorApplication.delayCall += HealAllEmbeddedPackageJsons;
            Selection.selectionChanged -= OnSelectionChanged;
            Selection.selectionChanged += OnSelectionChanged;
        }

        private static void OnSelectionChanged()
        {
            foreach (var obj in Selection.objects)
            {
                if (obj == null) continue;
                var path = AssetDatabase.GetAssetPath(obj);
                if (string.IsNullOrEmpty(path))
                {
                    if (obj is AssetImporter importer)
                        path = importer.assetPath;
                }

                TryHeal(path);
            }
        }

        private static void HealAllEmbeddedPackageJsons()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            var packagesRoot = VpmJsonIO.ToFullPath("Packages");
            if (!Directory.Exists(packagesRoot)) return;

            foreach (var dir in Directory.GetDirectories(packagesRoot))
            {
                var packageJson = Path.Combine(dir, "package.json");
                if (!File.Exists(packageJson)) continue;

                var assetPath = ("Packages/" + Path.GetFileName(dir) + "/package.json").Replace('\\', '/');
                TryHeal(assetPath);
            }
        }

        internal static bool TryHeal(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath)) return false;
            assetPath = assetPath.Replace('\\', '/');
            if (!assetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) return false;
            if (!assetPath.EndsWith("/package.json", StringComparison.OrdinalIgnoreCase)) return false;

            var metaPath = VpmJsonIO.ToFullPath(assetPath) + ".meta";
            if (!File.Exists(metaPath)) return false;

            var stripped = TryStripImporterOverride(metaPath);
            var importer = AssetImporter.GetAtPath(assetPath);
            var wrongImporter = importer != null && !(importer is PackageManifestImporter);

            if (!stripped && !wrongImporter) return false;

            // Never ForceUpdate package manifests here — that races UPM and restarts
            // Import Error Code (4) loops. A single delayed refresh is enough.
            if (stripped || wrongImporter)
            {
                EditorApplication.delayCall += () => AssetDatabase.Refresh();
            }

            return true;
        }

        private static bool TryStripImporterOverride(string metaPath)
        {
            var text = File.ReadAllText(metaPath);
            if (text.IndexOf("importerOverride:", StringComparison.Ordinal) < 0)
                return false;

            var lines = text.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder(text.Length);
            var skipping = false;
            var changed = false;

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (!skipping && line.StartsWith("importerOverride:", StringComparison.Ordinal))
                {
                    skipping = true;
                    changed = true;
                    continue;
                }

                if (skipping)
                {
                    if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
                        continue;
                    skipping = false;
                }

                sb.Append(line);
                sb.Append('\n');
            }

            if (!changed) return false;

            File.WriteAllText(metaPath, sb.ToString());
            return true;
        }
    }
}
