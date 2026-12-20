using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace hackebein.vpm.packager.editor
{
    internal static class VpmmIndexCache
    {
        // Published snapshots are read-only. Keep each feed and its validator together on disk.
        internal sealed class CacheData
        {
            public string etag;
            public string[] ids = Array.Empty<string>();
            public readonly Dictionary<string, Dictionary<string, Dictionary<string, object>>> packages =
                new Dictionary<string, Dictionary<string, Dictionary<string, object>>>(StringComparer.Ordinal);
        }

        private static string CachePath(string key) => Path.GetFullPath(string.IsNullOrEmpty(key)
            ? "Library/VpmPackagerVpmmIndexCache.json" : "Library/VpmPackagerVpmmPrivateIndexCache.json");

        private static string Source(string url, string key)
        {
            using (var hash = SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(url + "\n" + key)));
        }

        internal static CacheData Load(string url, string key)
        {
            // The old merged file has no source, so its private entries cannot be attributed safely.
            if (!VpmJsonIO.TryReadJsonObjectAtPath(CachePath(key), out var root, out _) ||
                !root.TryGetValue("source", out var source) || source as string != Source(url, key))
                return null;

            root.TryGetValue("etag", out var etag);
            return Parse(root, etag as string, !string.IsNullOrEmpty(key), fromDisk: true);
        }

        internal static void Save(string url, string key, CacheData cache, CancellationToken token)
        {
            var path = CachePath(key);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var root = new Dictionary<string, object>
                {
                    ["source"] = Source(url, key), ["etag"] = cache.etag, ["packages"] = cache.packages
                };
                File.WriteAllText(temp, VpmJsonIO.Serialize(root, pretty: false));
                token.ThrowIfCancellationRequested();
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        // The wire format wraps versions under "versions". The disk cache only stores the manifests.
        internal static CacheData Parse(Dictionary<string, object> root, string etag, bool allowEmpty, bool fromDisk = false)
        {
            if (!TryGetDict(root, "packages", out var packages)) return null;
            var cache = new CacheData { etag = etag };
            foreach (var pkg in packages)
            {
                if (!(pkg.Value is Dictionary<string, object> info)) return null;
                var versions = info;
                if (!fromDisk && !TryGetDict(info, "versions", out versions)) return null;
                var byVersion = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                foreach (var entry in versions)
                {
                    if (!(entry.Value is Dictionary<string, object> manifest)) return null;
                    if (!string.IsNullOrWhiteSpace(entry.Key)) byVersion[entry.Key.Trim()] = manifest;
                }
                if (byVersion.Count > 0 && !string.IsNullOrWhiteSpace(pkg.Key))
                    cache.packages[pkg.Key.Trim()] = byVersion;
            }
            if (cache.packages.Count == 0 && (!allowEmpty || packages.Count != 0)) return null;
            cache.ids = SortedIds(cache);
            return cache;
        }

        private static string[] SortedIds(CacheData cache) => cache.packages.Keys
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.Ordinal).ToArray();

        internal static CacheData Combine(CacheData shared, CacheData account)
        {
            if (shared == null) return account;
            if (account == null || account.packages.Count == 0) return shared;

            var merged = new CacheData();
            foreach (var package in shared.packages) merged.packages.Add(package.Key, package.Value);
            foreach (var package in account.packages)
            {
                if (merged.packages.TryGetValue(package.Key, out var versions))
                {
                    var all = new Dictionary<string, Dictionary<string, object>>(versions, StringComparer.Ordinal);
                    foreach (var version in package.Value) all[version.Key] = version.Value;
                    merged.packages[package.Key] = all;
                }
                else merged.packages.Add(package.Key, package.Value);
            }
            merged.ids = SortedIds(merged);
            return merged;
        }

        internal static bool TryGetPackageVersions(CacheData cache, string packageName, out List<string> versions)
        {
            versions = null;
            if (cache == null) return false;
            packageName = (packageName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(packageName)) return false;

            if (!cache.packages.TryGetValue(packageName, out var byVersion))
                return false;

            versions = byVersion.Keys.ToList();
            return versions.Count > 0;
        }

        internal static bool TryGetManifest(CacheData cache, string packageName, string version, out Dictionary<string, object> manifest)
        {
            manifest = null;
            if (cache == null) return false;
            packageName = (packageName ?? "").Trim();
            version = (version ?? "").Trim();
            if (packageName.Length == 0 || version.Length == 0) return false;

            if (!cache.packages.TryGetValue(packageName, out var byVersion))
                return false;

            if (!byVersion.TryGetValue(version, out var m))
                return false;

            manifest = m;
            return manifest != null;
        }

        private static bool TryGetDict(Dictionary<string, object> root, string key, out Dictionary<string, object> dict)
        {
            dict = null;
            if (root == null) return false;
            if (!root.TryGetValue(key, out var obj)) return false;
            dict = obj as Dictionary<string, object>;
            return dict != null;
        }
    }
}

