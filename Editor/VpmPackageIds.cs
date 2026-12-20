using System;
using System.Collections.Generic;
using System.Linq;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace hackebein.vpm.packager.editor
{
    internal static class VpmPackageIds
    {
        internal static IEnumerable<string> Collect(string folder, VpmmIndexCache.CacheData cache)
        {
            var local = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in PackageInfo.GetAllRegisteredPackages()) local.Add(package.name);
            local.RemoveWhere(string.IsNullOrWhiteSpace);
            local.Remove(folder);
            var registered = local.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            if (!string.IsNullOrEmpty(folder)) local.Add(folder);
            return Merge(folder, registered, local, cache?.ids ?? Array.Empty<string>());
        }

        // The worker sorted the index once. Walk only as far as the current suggestions require.
        private static IEnumerable<string> Merge(string folder, string[] registered, HashSet<string> local, string[] remote)
        {
            if (!string.IsNullOrEmpty(folder)) yield return folder;
            var i = 0;
            foreach (var id in remote)
            {
                if (local.Contains(id)) continue;
                while (i < registered.Length && string.CompareOrdinal(registered[i], id) < 0)
                    yield return registered[i++];
                yield return id;
            }
            while (i < registered.Length) yield return registered[i++];
        }
    }
}
