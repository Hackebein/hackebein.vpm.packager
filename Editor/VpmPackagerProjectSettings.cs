using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace hackebein.vpm.packager.editor
{
    internal enum ExportDestination { Zip, Vpmm, Both }

    internal static class VpmPackagerProjectSettings
    {
        internal const int DefaultVpmmUploadChunkSizeMb = 16;
        internal const int MinVpmmUploadChunkSizeMb = 1;
        internal const int MaxVpmmUploadChunkSizeMb = 1024;

        [Serializable]
        internal sealed class ExportSelection
        {
            public string packageJsonAssetPath = "";
            public List<string> deselectedAssetPaths = new List<string>();
            public List<string> selectedAssetPaths = new List<string>();
        }

        [Serializable]
        internal sealed class Data
        {
            // The previous upload toggle always retained the ZIP. Preserve that choice on upgrade.
            public bool vpmmUploadEnabled;
            public bool vpmmUploadOnly;

            public ExportDestination Destination
            {
                get => !vpmmUploadEnabled ? ExportDestination.Zip :
                    vpmmUploadOnly ? ExportDestination.Vpmm : ExportDestination.Both;
                set
                {
                    vpmmUploadEnabled = value != ExportDestination.Zip;
                    vpmmUploadOnly = value == ExportDestination.Vpmm;
                }
            }

            public string vpmmBaseUrl = "https://vpmm.dev";

            // Currently active key (may or may not be present in keyHistory).
            public string vpmmApiKey = "";

            // Previous keys (stored in project, so be mindful of source control!).
            public List<string> vpmmKeyHistory = new List<string>();

            // Chunk payload size in MB for upload requests.
            public int vpmmUploadChunkSizeMb = DefaultVpmmUploadChunkSizeMb;

            // Per-package zip export selection overrides (deviations from default only).
            public List<ExportSelection> exportSelections = new List<ExportSelection>();
        }

        private const string SettingsRelativePath = "ProjectSettings/VpmPackagerSettings.json";
        private static Data _cache;
        private static DateTime _cacheWriteTimeUtc;

        internal static Data Load()
        {
            try
            {
                var fullPath = GetFullPath();
                if (!File.Exists(fullPath))
                    return CreateDefault();

                var writeTime = File.GetLastWriteTimeUtc(fullPath);
                if (_cache != null && writeTime == _cacheWriteTimeUtc)
                    return Clone(_cache);

                var json = File.ReadAllText(fullPath);
                var data = JsonUtility.FromJson<Data>(json) ?? CreateDefault();
                Normalize(data);

                _cache = Clone(data);
                _cacheWriteTimeUtc = writeTime;

                return data;
            }
            catch
            {
                return CreateDefault();
            }
        }

        internal static void Save(Data data)
        {
            Save(data, refreshAssets: true);
        }

        internal static void Save(Data data, bool refreshAssets)
        {
            if (data == null) data = CreateDefault();
            Normalize(data);

            var fullPath = GetFullPath();
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? ".");

            var json = JsonUtility.ToJson(data, prettyPrint: true);
            if (!json.EndsWith("\n")) json += "\n";
            File.WriteAllText(fullPath, json);

            _cache = Clone(data);
            _cacheWriteTimeUtc = File.GetLastWriteTimeUtc(fullPath);

            if (refreshAssets)
                AssetDatabase.Refresh();
        }

        internal static ExportSelection GetExportSelection(Data data, string packageJsonAssetPath)
        {
            if (data == null || string.IsNullOrWhiteSpace(packageJsonAssetPath))
                return null;

            packageJsonAssetPath = VpmDependencyCollector.NormalizeAssetPath(packageJsonAssetPath);
            if (data.exportSelections == null)
                return null;

            foreach (var record in data.exportSelections)
            {
                if (record == null) continue;
                var key = VpmDependencyCollector.NormalizeAssetPath(record.packageJsonAssetPath);
                if (string.Equals(key, packageJsonAssetPath, StringComparison.Ordinal))
                    return record;
            }

            return null;
        }

        internal static void SetExportSelection(Data data, ExportSelection record)
        {
            if (data == null || record == null) return;

            record.packageJsonAssetPath = VpmDependencyCollector.NormalizeAssetPath(record.packageJsonAssetPath);
            if (string.IsNullOrWhiteSpace(record.packageJsonAssetPath)) return;

            if (data.exportSelections == null)
                data.exportSelections = new List<ExportSelection>();

            for (var i = 0; i < data.exportSelections.Count; i++)
            {
                var existing = data.exportSelections[i];
                if (existing == null) continue;
                var key = VpmDependencyCollector.NormalizeAssetPath(existing.packageJsonAssetPath);
                if (string.Equals(key, record.packageJsonAssetPath, StringComparison.Ordinal))
                {
                    data.exportSelections[i] = record;
                    return;
                }
            }

            data.exportSelections.Add(record);
        }

        internal static void AddKeyToHistory(Data data, string apiKey)
        {
            if (data == null) return;
            apiKey = (apiKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(apiKey)) return;

            if (data.vpmmKeyHistory == null)
                data.vpmmKeyHistory = new List<string>();

            if (!data.vpmmKeyHistory.Contains(apiKey))
                data.vpmmKeyHistory.Add(apiKey);
        }

        internal static string GetMaskedKeyLabel(string apiKey)
        {
            apiKey = (apiKey ?? "").Trim();
            if (apiKey.Length == 0) return "(empty)";
            if (apiKey.Length <= 6) return new string('*', apiKey.Length);

            var last = apiKey.Substring(apiKey.Length - 4, 4);
            return "****" + last;
        }

        private static string GetFullPath()
        {
            return Path.GetFullPath(SettingsRelativePath);
        }

        private static Data CreateDefault()
        {
            var data = new Data();
            Normalize(data);
            return data;
        }

        private static void Normalize(Data data)
        {
            if (data == null) return;

            data.vpmmBaseUrl = (data.vpmmBaseUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(data.vpmmBaseUrl))
                data.vpmmBaseUrl = "https://vpmm.dev";

            data.vpmmApiKey = (data.vpmmApiKey ?? "").Trim();

            if (data.vpmmUploadChunkSizeMb <= 0)
                data.vpmmUploadChunkSizeMb = DefaultVpmmUploadChunkSizeMb;
            data.vpmmUploadChunkSizeMb = Math.Max(MinVpmmUploadChunkSizeMb, Math.Min(MaxVpmmUploadChunkSizeMb, data.vpmmUploadChunkSizeMb));

            if (data.vpmmKeyHistory == null)
                data.vpmmKeyHistory = new List<string>();

            data.vpmmKeyHistory = data.vpmmKeyHistory
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim())
                .Distinct()
                .ToList();

            if (data.exportSelections == null)
                data.exportSelections = new List<ExportSelection>();

            foreach (var record in data.exportSelections)
            {
                if (record == null) continue;

                record.packageJsonAssetPath = VpmDependencyCollector.NormalizeAssetPath(record.packageJsonAssetPath);

                if (record.deselectedAssetPaths == null)
                    record.deselectedAssetPaths = new List<string>();
                record.deselectedAssetPaths = record.deselectedAssetPaths
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => VpmDependencyCollector.NormalizeAssetPath(p))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (record.selectedAssetPaths == null)
                    record.selectedAssetPaths = new List<string>();
                record.selectedAssetPaths = record.selectedAssetPaths
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => VpmDependencyCollector.NormalizeAssetPath(p))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
            }

            data.exportSelections = data.exportSelections
                .Where(r => r != null && !string.IsNullOrWhiteSpace(r.packageJsonAssetPath))
                .ToList();
        }

        private static Data Clone(Data data)
        {
            // JsonUtility clone is simple and avoids missing fields when we add more later.
            return JsonUtility.FromJson<Data>(JsonUtility.ToJson(data)) ?? CreateDefault();
        }
    }
}

