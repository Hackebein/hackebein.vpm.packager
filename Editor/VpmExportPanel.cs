using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace hackebein.vpm.packager.editor
{
    internal sealed class VpmExportPanel
    {
        private enum FileTypeFilter
        {
            [InspectorName("All types")] All = 0,
            Animations = 1,
            Controllers = 2,
            Prefabs = 3,
            Materials = 4,
            Textures = 5,
            Audio = 6,
            Other = 7,
            Scripts,
            Assemblies,
            External,
        }

        private sealed class Entry
        {
            public string assetPath;
            public bool isExternal;
        }

        private readonly string _packageJsonAssetPath;
        private readonly string _packageRootAssetPath;
        private readonly List<string> _seedAssetPaths;
        private readonly Dictionary<string, bool> _selected = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _dependencyClosureCache =
            new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private List<Entry> _entries = new List<Entry>();
        private VpmExportTreeView _treeView;
        private FileTypeFilter _filter;
        private bool _includeDependencies = true;
        private bool _changed, _clearExternalOverrides, _countsDirty;
        private string _folder = "Exports";
        private string _customFileName;
        private int _ownedCount, _ownedSelected, _externalSelected;
        private static readonly string[] Destinations = { "ZIP only", "VPMM", "ZIP + VPMM" };
        private static readonly string[] Actions = { "Build ZIP", "Upload", "Build & upload" };

        internal VpmExportPanel(string assetPath, IEnumerable<string> seeds = null)
        {
            _packageJsonAssetPath = VpmDependencyCollector.NormalizeAssetPath(assetPath);
            _packageRootAssetPath = GetParentFolderAssetPath(_packageJsonAssetPath);
            _seedAssetPaths = VpmDependencyCollector.NormalizeAssetPaths(seeds).Distinct().ToList();
            if (_seedAssetPaths.Count == 0) _seedAssetPaths.Add(_packageRootAssetPath);
            RebuildEntries();
        }

        internal string Summary(ExportDestination destination, bool expanded)
        {
            if (_countsDirty) CountEntries();
            var count = expanded ? $"{_ownedSelected} of {_ownedCount} files" :
                $"{Destinations[(int)destination]} · {_ownedSelected} files";
            return _externalSelected == 0 ? count : $"{count} + {_externalSelected} external";
        }

        internal static string ActionLabel(ExportDestination destination) => Actions[(int)destination];
        internal string Unavailable(VpmPackagerProjectSettings.Data settings) => VpmExportJob.Unavailable(settings, _folder);
        internal IEnumerable<string> Selected => _selected.Where(pair => pair.Value).Select(pair => pair.Key);
        internal string OutputPath(string name, string version) =>
            Path.GetFullPath(Path.Combine(_folder, _customFileName ?? VpmExportJob.ArchiveName(name, version)));

        internal void Draw(VpmPackagerProjectSettings.Data settings, VpmPackageManifestModel model)
        {
            var narrow = VpmInspectorGui.Narrow;
            EditorGUILayout.Space(2);
            var rect = EditorGUILayout.GetControlRect(false, narrow ? 44 : 24);
            if (narrow)
            {
                EditorGUI.LabelField(new Rect(rect.x, rect.y, rect.width, 18), "Destination");
                rect.yMin += 20;
            }
            else rect = EditorGUI.PrefixLabel(rect, new GUIContent("Destination"));

            var destination = VpmInspectorGui.DestinationBar(rect, settings.Destination, Destinations);
            if (destination != settings.Destination)
            {
                settings.Destination = destination;
                var project = VpmPackagerProjectSettings.Load();
                project.Destination = destination;
                VpmPackagerProjectSettings.Save(project, refreshAssets: false);
            }
            if (destination != ExportDestination.Vpmm)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    _folder = EditorGUILayout.TextField("ZIP folder", _folder);
                    if (GUILayout.Button(new GUIContent("…", "Choose ZIP folder and name"), GUILayout.Width(26)))
                    {
                        var chosen = EditorUtility.SaveFilePanel("Save VPM ZIP", _folder,
                            _customFileName ?? VpmExportJob.ArchiveName(model.name, model.version), "zip");
                        if (!string.IsNullOrEmpty(chosen))
                        {
                            _folder = Path.GetDirectoryName(chosen);
                            _customFileName = Path.GetFileName(chosen);
                        }
                    }
                }
            }

            EditorGUILayout.Space(3);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Contents", EditorStyles.boldLabel, GUILayout.ExpandWidth(true));
                if (GUILayout.Button(new GUIContent("All", "All package files, excluding external content"),
                    EditorStyles.miniButtonLeft, GUILayout.Width(38))) SetAllSelected(true);
                if (GUILayout.Button("None", EditorStyles.miniButtonRight, GUILayout.Width(42))) SetAllSelected(false);
                var filter = (FileTypeFilter)EditorGUILayout.EnumPopup(_filter, GUILayout.Width(narrow ? 82 : 102));
                if (filter != _filter)
                {
                    _filter = filter;
                    _treeView?.SetFilter(filter);
                }
                if (GUILayout.Button(new GUIContent("↻", "Refresh contents"), EditorStyles.miniButton, GUILayout.Width(24)))
                    RebuildEntries();
            }
            if (_treeView == null)
            {
                _treeView = new VpmExportTreeView(new TreeViewState(), _selected, SetSelected);
                _treeView.SetData(_entries, _packageJsonAssetPath, _packageRootAssetPath);
                _treeView.SetFilter(_filter);
                _treeView.ApplyInitialExpandCollapse();
            }
            var height = Mathf.Clamp(_treeView.totalHeight + 4, 76, 300);
            _treeView.OnGUI(EditorGUILayout.GetControlRect(false, height));
            if (_externalSelected > 0)
                EditorGUILayout.HelpBox($"{_externalSelected} external files will be bundled under _External.", MessageType.Warning);

            using (new EditorGUILayout.HorizontalScope())
            {
                var include = EditorGUILayout.ToggleLeft(new GUIContent("Show dependencies", "Show referenced dependencies for manual selection"),
                    _includeDependencies, GUILayout.Width(146));
                if (include != _includeDependencies)
                {
                    SaveSelectionOverrides();
                    _includeDependencies = include;
                    RebuildEntries();
                }
                GUILayout.FlexibleSpace();
                GUILayout.Label(".meta files included", EditorStyles.miniLabel);
            }
            if (destination != ExportDestination.Vpmm)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var file = _customFileName ?? VpmExportJob.ArchiveName(model.name, model.version);
                    GUILayout.Label(new GUIContent(file, file), EditorStyles.miniLabel);
                    if (_customFileName != null && GUILayout.Button("Use default", EditorStyles.miniButton, GUILayout.Width(80)))
                        _customFileName = null;
                }
            }
        }

        internal void RebuildEntries()
        {
            _dependencyClosureCache.Clear();
            var collected = VpmDependencyCollector.CollectAssets(_seedAssetPaths, _includeDependencies);
            collected.Add(_packageJsonAssetPath);
            _entries = collected.Select(path => new Entry
            {
                assetPath = path,
                isExternal = !IsUnderRoot(_packageRootAssetPath, path)
            }).OrderBy(e => e.isExternal).ThenBy(e => e.assetPath, StringComparer.Ordinal).ToList();

            var saved = VpmPackagerProjectSettings.GetExportSelection(VpmPackagerProjectSettings.Load(), _packageJsonAssetPath);
            var excluded = new HashSet<string>(saved?.deselectedAssetPaths ?? new List<string>(), StringComparer.Ordinal);
            var included = new HashSet<string>(saved?.selectedAssetPaths ?? new List<string>(), StringComparer.Ordinal);
            foreach (var removed in _selected.Keys.Where(path => !collected.Contains(path)).ToArray())
                _selected.Remove(removed);
            foreach (var e in _entries)
                if (!_selected.ContainsKey(e.assetPath))
                    _selected[e.assetPath] = e.isExternal ? included.Contains(e.assetPath) : !excluded.Contains(e.assetPath);
            _selected[_packageJsonAssetPath] = true;
            CountEntries();
            _treeView?.SetData(_entries, _packageJsonAssetPath, _packageRootAssetPath);
        }

        private void CountEntries()
        {
            _countsDirty = false;
            _ownedCount = _ownedSelected = _externalSelected = 0;
            foreach (var entry in _entries)
            {
                if (!entry.isExternal) _ownedCount++;
                if (!_selected[entry.assetPath]) continue;
                if (entry.isExternal) _externalSelected++;
                else _ownedSelected++;
            }
        }

        internal void SaveSelectionOverrides()
        {
            if (!_changed) return;
            var settings = VpmPackagerProjectSettings.Load();
            var record = VpmPackagerProjectSettings.GetExportSelection(settings, _packageJsonAssetPath) ??
                         new VpmPackagerProjectSettings.ExportSelection { packageJsonAssetPath = _packageJsonAssetPath };
            // Context selections and dependency visibility can limit the tree. Keep unrelated overrides.
            record.deselectedAssetPaths.RemoveAll(_selected.ContainsKey);
            if (_clearExternalOverrides) record.selectedAssetPaths.Clear();
            else record.selectedAssetPaths.RemoveAll(_selected.ContainsKey);
            foreach (var entry in _entries)
            {
                if (entry.isExternal && _selected[entry.assetPath]) record.selectedAssetPaths.Add(entry.assetPath);
                if (!entry.isExternal && !_selected[entry.assetPath]) record.deselectedAssetPaths.Add(entry.assetPath);
            }
            VpmPackagerProjectSettings.SetExportSelection(settings, record);
            VpmPackagerProjectSettings.Save(settings, refreshAssets: false);
            _changed = _clearExternalOverrides = false;
        }

        internal void SetAllSelected(bool selected)
        {
            // A context menu or a drop can start with just a subset of the package.
            if (selected && !_seedAssetPaths.Contains(_packageRootAssetPath))
            {
                _seedAssetPaths.Add(_packageRootAssetPath);
                RebuildEntries();
            }
            // Filters and hidden dependencies must never bring back an old external selection.
            _clearExternalOverrides = true;
            foreach (var entry in _entries)
                _selected[entry.assetPath] = entry.assetPath == _packageJsonAssetPath || (selected && !entry.isExternal);
            _changed = true;
            CountEntries();
            _treeView?.SelectionChanged();
        }

        internal void SetSelected(string assetPath, bool selected)
        {
            if (assetPath == _packageJsonAssetPath || !_selected.ContainsKey(assetPath)) return;
            _selected[assetPath] = selected;
            if (selected) CascadeSelectDependencies(assetPath);
            else CascadeDeselectDependencies(assetPath);
            _changed = _countsDirty = true;
            _treeView?.SelectionChanged();
        }

        private void CascadeSelectDependencies(string rootAssetPath)
        {
            rootAssetPath = VpmDependencyCollector.NormalizeAssetPath(rootAssetPath);
            if (string.IsNullOrWhiteSpace(rootAssetPath)) return;

            // Only leaf assets have meaningful dependencies; folders are expanded into leaf assets earlier.
            if (AssetDatabase.IsValidFolder(rootAssetPath)) return;

            var deps = GetDependencyClosure(rootAssetPath);
            if (deps == null || deps.Count == 0) return;

            foreach (var dep in deps)
            {
                if (string.IsNullOrWhiteSpace(dep)) continue;
                if (string.Equals(dep, _packageJsonAssetPath, StringComparison.Ordinal)) continue;

                // Only select items that are part of the current export list/tree.
                // (If "Include dependencies" is off, dependencies are not present in `_selected`.)
                if (_selected.ContainsKey(dep) && IsUnderRoot(_packageRootAssetPath, dep))
                    _selected[dep] = true;
            }
        }

        private void CascadeDeselectDependencies(string rootAssetPath)
        {
            rootAssetPath = VpmDependencyCollector.NormalizeAssetPath(rootAssetPath);
            if (string.IsNullOrWhiteSpace(rootAssetPath)) return;

            // Only leaf assets have meaningful dependencies; folders are expanded into leaf assets earlier.
            if (AssetDatabase.IsValidFolder(rootAssetPath)) return;

            var deps = GetDependencyClosure(rootAssetPath);
            if (deps == null || deps.Count == 0) return;

            // Two-phase deselect:
            // - Determine candidate dependencies to potentially deselect (transitive closure minus root/package.json).
            // - Only keep dependencies that are required by some *other* selected asset outside this candidate set.
            //
            // This avoids a one-pass ordering issue where a dependency can temporarily "protect" its own dependencies.
            var candidate = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dep in deps)
            {
                if (string.IsNullOrWhiteSpace(dep)) continue;
                if (string.Equals(dep, rootAssetPath, StringComparison.Ordinal)) continue;
                if (string.Equals(dep, _packageJsonAssetPath, StringComparison.Ordinal)) continue;
                if (IsUnderRoot(_packageRootAssetPath, dep)) candidate.Add(dep);
            }

            if (candidate.Count == 0) return;

            foreach (var dep in candidate)
            {
                if (!_selected.TryGetValue(dep, out var isSel) || !isSel) continue;

                // Only deselect dependencies that no other currently-selected asset still needs.
                // Note: assets inside `candidate` are expected to be deselected as part of this cascade,
                // so they must not count as "other selected assets".
                if (!IsDependencyRequiredByOtherSelectedAssets(dep, excludingAssetPath: rootAssetPath, excludingCandidates: candidate))
                    _selected[dep] = false;
            }
        }

        private bool IsDependencyRequiredByOtherSelectedAssets(string dependencyAssetPath, string excludingAssetPath, HashSet<string> excludingCandidates)
        {
            dependencyAssetPath = VpmDependencyCollector.NormalizeAssetPath(dependencyAssetPath);
            excludingAssetPath = VpmDependencyCollector.NormalizeAssetPath(excludingAssetPath);

            foreach (var kv in _selected)
            {
                if (!kv.Value) continue;
                var ap = kv.Key;
                if (string.IsNullOrWhiteSpace(ap)) continue;
                if (string.Equals(ap, excludingAssetPath, StringComparison.Ordinal)) continue;
                // Do not let the dependency "protect itself" (AssetDatabase.GetDependencies includes the asset itself).
                // If this dependency is only selected because it was pulled in by other assets, we still want to be able to
                // cascade-deselect it when its roots are deselected.
                if (string.Equals(ap, dependencyAssetPath, StringComparison.Ordinal)) continue;
                if (excludingCandidates != null && excludingCandidates.Contains(ap)) continue;
                if (string.Equals(ap, _packageJsonAssetPath, StringComparison.Ordinal)) continue;
                if (AssetDatabase.IsValidFolder(ap)) continue;

                var closure = GetDependencyClosure(ap);
                if (closure != null && closure.Contains(dependencyAssetPath))
                    return true;
            }

            return false;
        }

        private HashSet<string> GetDependencyClosure(string assetPath)
        {
            assetPath = VpmDependencyCollector.NormalizeAssetPath(assetPath);
            if (string.IsNullOrWhiteSpace(assetPath)) return null;

            if (_dependencyClosureCache.TryGetValue(assetPath, out var cached))
                return cached;

            HashSet<string> set;
            try
            {
                var deps = AssetDatabase.GetDependencies(assetPath, recursive: true) ?? Array.Empty<string>();
                set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var d in deps)
                {
                    if (string.IsNullOrWhiteSpace(d)) continue;
                    var n = VpmDependencyCollector.NormalizeAssetPath(d);
                    if (n.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                    set.Add(n);
                }
            }
            catch
            {
                set = new HashSet<string>(StringComparer.Ordinal);
            }

            _dependencyClosureCache[assetPath] = set;
            return set;
        }

        private static string GetParentFolderAssetPath(string assetPath)
        {
            assetPath = VpmDependencyCollector.NormalizeAssetPath(assetPath).TrimEnd('/');
            var i = assetPath.LastIndexOf('/');
            if (i <= 0) return "";
            return assetPath.Substring(0, i);
        }

        private static bool IsUnderRoot(string rootAssetPath, string assetPath)
        {
            rootAssetPath = VpmDependencyCollector.NormalizeAssetPath(rootAssetPath).TrimEnd('/');
            assetPath = VpmDependencyCollector.NormalizeAssetPath(assetPath);

            if (assetPath.Equals(rootAssetPath, StringComparison.Ordinal)) return true;
            return assetPath.StartsWith(rootAssetPath + "/", StringComparison.Ordinal);
        }

        private sealed class VpmExportTreeView : TreeView
        {
            private sealed class Item : TreeViewItem
            {
                public string assetPath;
                public bool isFolder;
                public int selected, total;
            }

            private readonly Dictionary<string, bool> _selected;
            private readonly Action<string, bool> _setSelected;
            private List<Entry> _entries = new List<Entry>();
            private string _packageJsonPath;
            private string _root;
            private bool _totalsDirty;
            private FileTypeFilter _filter;

            public VpmExportTreeView(TreeViewState state, Dictionary<string, bool> selected, Action<string, bool> setSelected)
                : base(state)
            {
                _selected = selected;
                _setSelected = setSelected;
                showBorder = true;
                showAlternatingRowBackgrounds = true;
                rowHeight = 22;
            }

            public void SetFilter(FileTypeFilter filter)
            {
                if (_filter == filter) return;
                _filter = filter;
                Reload();
            }

            public void SetData(List<Entry> entries, string packageJsonPath, string root)
            {
                _entries = entries;
                _packageJsonPath = packageJsonPath;
                _root = root;
                Reload();
            }

            public void ApplyInitialExpandCollapse()
            {
                if (rootItem == null) return;

                ExpandMixedBranches(rootItem as Item);
            }

            private void ExpandMixedBranches(Item item)
            {
                if (item == null || !item.isFolder) return;

                if (item.selected == 0 || item.selected == item.total)
                    return;

                if (item.id != 0)
                    SetExpanded(item.id, true);

                if (item.children == null) return;
                foreach (var c in item.children)
                    ExpandMixedBranches(c as Item);
            }

            protected override TreeViewItem BuildRoot()
            {
                // TreeView requires rootItem.children to be non-null, even if empty.
                var root = new Item { id = 0, depth = -1, displayName = "Root", isFolder = true };
                root.children = new List<TreeViewItem>();

                var nodeByKey = new Dictionary<string, Item>(StringComparer.Ordinal);
                nodeByKey[""] = root;

                foreach (var entry in _entries)
                {
                    var path = entry.assetPath;
                    if (_filter == FileTypeFilter.External ? !entry.isExternal : !ShouldIncludeForFilter(path))
                        continue;
                    // Independent keys prevent a real folder called "External packages" colliding with the group.
                    var relative = entry.isExternal ? "External packages/" + path : path.Substring(_root.Length + 1);
                    var segments = relative.Split('/');
                    var parentKey = "";
                    for (var i = 0; i < segments.Length; i++)
                    {
                        var seg = segments[i];
                        var isLeaf = i == segments.Length - 1;
                        var key = parentKey.Length == 0 ? (entry.isExternal ? "external:" : "owned:") + seg : parentKey + "/" + seg;

                        if (!nodeByKey.TryGetValue(key, out var node))
                        {
                            node = new Item
                            {
                                id = MakeStableId(key),
                                depth = i,
                                displayName = seg,
                                isFolder = !isLeaf,
                                assetPath = isLeaf ? path : null,
                            };
                            nodeByKey[key] = node;

                            var parent = nodeByKey[parentKey];
                            if (parent.children == null) parent.children = new List<TreeViewItem>();
                            parent.children.Add(node);
                        }

                        // If a previously-created folder becomes a leaf (shouldn't happen) keep folder.
                        if (isLeaf)
                        {
                            node.assetPath = path;
                            node.isFolder = false;
                        }

                        parentKey = key;
                    }
                }

                SetupDepthsFromParentsAndChildren(root);
                UpdateTotals(root);
                return root;
            }

            protected override void RowGUI(RowGUIArgs args)
            {
                var item = (Item)args.item;
                var rowRect = args.rowRect;

                var indent = GetContentIndent(item);
                var toggleRect = rowRect;
                toggleRect.x += indent;
                toggleRect.width = 18;

                var labelRect = rowRect;
                labelRect.x += indent + 18;
                labelRect.width -= indent + 18;

                if (_totalsDirty) UpdateTotals((Item)rootItem);
                var all = item.selected == item.total;
                var mixed = !all && item.selected > 0;
                // For mixed folders, `all` is false (some items not selected).
                // We intentionally use `all` as the toggle value so clicking a mixed item turns it ON,
                // matching the UX expectation that clicking the checkbox selects everything.
                var current = all;

                var prevMixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = mixed;

                var isPackageJson = !item.isFolder && string.Equals(item.assetPath, _packageJsonPath, StringComparison.Ordinal);
                bool newVal;
                using (new EditorGUI.DisabledScope(isPackageJson))
                {
                    EditorGUI.BeginChangeCheck();
                    newVal = EditorGUI.Toggle(toggleRect, current);
                    if (EditorGUI.EndChangeCheck())
                        ApplySelection(item, newVal);
                }
                EditorGUI.showMixedValue = prevMixed;

                DrawIconAndLabel(item, labelRect);
            }

            protected override void DoubleClickedItem(int id)
            {
                var item = FindItem(id, rootItem) as Item;
                if (item == null) return;
                if (item.isFolder) return;
                if (string.IsNullOrWhiteSpace(item.assetPath)) return;

                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(item.assetPath);
                if (obj != null) EditorGUIUtility.PingObject(obj);
            }

            public void SelectionChanged() => _totalsDirty = true;

            private void UpdateTotals(Item item)
            {
                if (!item.isFolder)
                {
                    item.total = 1;
                    item.selected = _selected[item.assetPath] ? 1 : 0;
                    return;
                }
                item.total = item.selected = 0;
                foreach (Item child in item.children)
                {
                    UpdateTotals(child);
                    item.selected += child.selected;
                    item.total += child.total;
                }
                _totalsDirty = false;
            }

            private void ApplySelection(Item item, bool selected)
            {
                if (!item.isFolder)
                {
                    _setSelected.Invoke(item.assetPath, selected);
                    return;
                }

                if (item.children == null) return;
                foreach (var c in item.children.OfType<Item>())
                {
                    ApplySelection(c, selected);
                }
            }

            private bool ShouldIncludeForFilter(string assetPath)
            {
                assetPath = VpmDependencyCollector.NormalizeAssetPath(assetPath);
                if (_filter == FileTypeFilter.All)
                    return true;

                if (AssetDatabase.IsValidFolder(assetPath))
                    return false;

                var ext = Path.GetExtension(assetPath)?.ToLowerInvariant() ?? "";
                switch (_filter)
                {
                    case FileTypeFilter.Animations:
                        return ext == ".anim";
                    case FileTypeFilter.Controllers:
                        return ext == ".controller";
                    case FileTypeFilter.Prefabs:
                        return ext == ".prefab";
                    case FileTypeFilter.Materials:
                        return ext == ".mat";
                    case FileTypeFilter.Textures:
                        return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".psd" || ext == ".gif" || ext == ".webp";
                    case FileTypeFilter.Audio:
                        return ext == ".wav" || ext == ".mp3" || ext == ".ogg";
                    case FileTypeFilter.Scripts:
                        return ext == ".cs";
                    case FileTypeFilter.Assemblies:
                        return ext == ".asmdef" || ext == ".asmref" || ext == ".dll";
                    case FileTypeFilter.Other:
                        if (ext == ".cs" || ext == ".asmdef" || ext == ".asmref" || ext == ".dll") return false;
                        return ext != ".anim" &&
                               ext != ".controller" &&
                               ext != ".prefab" &&
                               ext != ".mat" &&
                               ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".tga" && ext != ".psd" && ext != ".gif" && ext != ".webp" &&
                               ext != ".wav" && ext != ".mp3" && ext != ".ogg";
                    default:
                        return true;
                }
            }

            private void DrawIconAndLabel(Item item, Rect labelRect)
            {
                const float iconSize = 16f;
                var iconRect = labelRect;
                iconRect.width = iconSize;
                iconRect.height = iconSize;
                iconRect.y += (labelRect.height - iconSize) * 0.5f;

                var textRect = labelRect;
                textRect.x += iconSize + 4f;
                textRect.width -= iconSize + 4f;

                Texture icon = null;
                if (item.isFolder)
                {
                    var content = EditorGUIUtility.IconContent("Folder Icon");
                    icon = content != null ? content.image as Texture : null;
                }
                else if (!string.IsNullOrWhiteSpace(item.assetPath))
                {
                    icon = AssetDatabase.GetCachedIcon(item.assetPath);
                }

                if (icon != null)
                    GUI.DrawTexture(iconRect, icon, ScaleMode.ScaleToFit, alphaBlend: true);

                var hint = item.assetPath == _packageJsonPath ? "Required" : "";
                if (item.isFolder && item.children != null)
                    hint = $"{item.selected} / {item.total}";
                if (hint.Length > 0 && textRect.width > 135)
                {
                    var countRect = new Rect(textRect.xMax - 72, textRect.y, 67, textRect.height);
                    EditorGUI.LabelField(countRect, hint, VpmInspectorGui.Summary);
                    textRect.width -= 74;
                }
                EditorGUI.LabelField(textRect, new GUIContent(item.displayName, item.assetPath ?? item.displayName));
            }

            private static int MakeStableId(string fullPathKey)
            {
                // Stable across reloads so expand/collapse state persists.
                // Animator.StringToHash is deterministic across sessions.
                var id = Animator.StringToHash(fullPathKey ?? "");
                if (id == 0) id = 1;
                return id;
            }
        }
    }
}
