using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace hackebein.vpm.packager.editor
{
    // One active job per editor. The upload may outlive the Inspector that started it.
    internal sealed class VpmExportJob
    {
        internal static bool Busy { get; private set; }
        internal string Message { get; private set; }
        internal bool Failed { get; private set; }
        internal string SavedPath { get; private set; }
        private readonly Action _repaint;

        internal VpmExportJob(Action repaint) => _repaint = repaint;

        internal static string ArchiveName(string name, string version)
        {
            var file = $"{name?.Trim()}-{version?.Trim()}.zip";
            foreach (var ch in Path.GetInvalidFileNameChars())
                file = file.Replace(ch, '_');
            return file;
        }

        internal static string Unavailable(VpmPackagerProjectSettings.Data settings, string folder)
        {
            if (settings.Destination != ExportDestination.Zip && string.IsNullOrWhiteSpace(settings.vpmmApiKey))
                return "Add a VPMM API key in settings or choose ZIP only.";
            if (settings.Destination != ExportDestination.Vpmm && string.IsNullOrWhiteSpace(folder))
                return "Choose a ZIP folder.";
            return null;
        }

        internal void Run(string manifest, IEnumerable<string> selected, string localPath,
            VpmPackagerProjectSettings.Data settings)
        {
            if (Busy) return;
            var temporary = settings.Destination == ExportDestination.Vpmm;
            var upload = settings.Destination != ExportDestination.Zip;
            var path = temporary
                ? Path.GetFullPath($"Temp/VpmPackager-{Guid.NewGuid():N}.zip")
                : localPath;
            Busy = true;
            SavedPath = null;
            Failed = false;
            Message = null;

            void Finish(string message, bool failed)
            {
                if (temporary)
                {
                    try { File.Delete(path); }
                    catch (Exception ex)
                    {
                        failed = true;
                        message += $"\nCould not remove temporary ZIP {path}: {ex.Message}";
                    }
                }
                Busy = false;
                Message = message;
                Failed = failed;
                if (upload) Debug.Log("VPM Packager: " + message);
                _repaint?.Invoke();
            }

            try
            {
                var reason = Unavailable(settings, temporary ? null : Path.GetDirectoryName(path));
                if (reason != null) throw new InvalidOperationException(reason);
                if (!temporary && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Choose a .zip file.");

                var result = VpmZipBuilder.BuildZip(manifest, Path.GetDirectoryName(manifest), selected, path);
                if (!temporary) SavedPath = path;
                var details = $"{result.fileCount} files, {result.skipped.Count} skipped";
                var saved = temporary ? "" : $"Saved {path} ({details}).";
                if (!upload)
                {
                    Finish(saved, false);
                    return;
                }

                var project = VpmPackagerProjectSettings.Load();
                VpmPackagerProjectSettings.AddKeyToHistory(project, settings.vpmmApiKey);
                VpmPackagerProjectSettings.Save(project, refreshAssets: false);

                Message = "Uploading to VPMM…";
                VpmmClient.UploadZipAsync(settings.vpmmBaseUrl, settings.vpmmApiKey, path, settings.vpmmUploadChunkSizeMb,
                    id => Finish($"VPMM accepted {details}. Job ID: {id}\n{saved}".TrimEnd(), false),
                    error => Finish($"{error}\n{saved}".TrimEnd(), true));
            }
            catch (Exception ex)
            {
                EditorUtility.ClearProgressBar();
                Finish(ex.Message, true);
            }
        }
    }
}
