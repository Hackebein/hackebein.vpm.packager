using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEditorInternal;
using UnityEngine;

namespace hackebein.vpm.packager.editor
{
    [CustomEditor(typeof(PackageManifestImporter))]
    internal sealed class VpmPackageManifestImporterEditor : AssetImporterEditor
    {
        private readonly VpmPackageJsonInspector _inspector = new VpmPackageJsonInspector();

        // The manifest is the complete editable asset. Unity's second object inspector is empty.
        public override bool showImportedObject => false;

        protected override void OnHeaderGUI()
        {
            if (_inspector.ShowImportSettings) base.OnHeaderGUI();
        }

        public override void OnEnable()
        {
            base.OnEnable();
            _inspector.OnEnable(ResolveAssetPath(), Repaint);
        }

        public override void OnDisable()
        {
            _inspector.OnDisable();
            base.OnDisable();
        }

        public override void OnInspectorGUI()
        {
            _inspector.OnInspectorGUI(ResolveAssetPath());
        }

        private string ResolveAssetPath()
        {
            var path = AssetDatabase.GetAssetPath(target);
            if (string.IsNullOrEmpty(path) && target is AssetImporter importer)
                path = importer.assetPath;
            return path;
        }
    }

    [CustomEditor(typeof(TextAsset))]
    internal sealed class VpmPackageJsonTextAssetEditor : Editor
    {
        private readonly VpmPackageJsonInspector _inspector = new VpmPackageJsonInspector();

        protected override void OnHeaderGUI()
        {
            if (!VpmPackageJsonInspector.IsManifest(AssetDatabase.GetAssetPath(target)))
                base.OnHeaderGUI();
        }

        private void OnEnable()
        {
            _inspector.OnEnable(AssetDatabase.GetAssetPath(target), Repaint);
        }

        private void OnDisable()
        {
            _inspector.OnDisable();
        }

        public override void OnInspectorGUI()
        {
            var path = AssetDatabase.GetAssetPath(target);
            if (!VpmPackageJsonInspector.IsManifest(path))
            {
                DrawDefaultInspector();
                return;
            }

            _inspector.OnInspectorGUI(path);
        }
    }

    /// <summary>Shared VPM package.json inspector UI (file-backed, not SerializedObject).</summary>
    internal sealed class VpmPackageJsonInspector
    {
        [Serializable]
        private sealed class StringPair
        {
            public string key = "";
            public string value = "";
        }

        private string _assetPath;
        private string _loadError;
        private string _saveError;
        private VpmPackageManifestModel _model;
        private List<StringPair> _vpmDeps = new List<StringPair>();
        private List<StringPair> _legacyFolders = new List<StringPair>();
        private List<StringPair> _legacyFiles = new List<StringPair>();
        private List<string> _legacyPackages = new List<string>();
        private string _rawJson;
        private string _savedVersion;
        private bool _dirty, _review, _reviewRelease, _showSettings, _showDeps, _showAdvanced, _showRawJson;
        private bool _showManifest = true, _showAuthor = true, _showExport = true;
        internal bool ShowImportSettings { get; private set; }
        private bool _showFolders, _showFiles, _showPackages;
        private readonly VpmAutocomplete _ids = new VpmAutocomplete("Suggest package IDs");
        private readonly VpmAutocomplete _licenses = new VpmAutocomplete("Suggest licenses", VpmLicenseIds.Values, "Optional");
        private VpmExportPanel _export;
        private VpmExportJob _job;
        private Action _repaint;
        private VpmPackagerProjectSettings.Data _settings;
        private VpmmIndexCache.CacheData _indexCache;
        private bool _depWarningsDirty = true;
        private readonly List<string> _depWarningsCache = new List<string>();
        private string _editingDependency;
        private string _lastPackage;
        private string _lastRelease;

        public void OnEnable(string assetPath, Action repaint)
        {
            _assetPath = assetPath;
            _repaint = repaint;
            if (!IsManifest(assetPath)) return;
            _job = new VpmExportJob(() => _repaint?.Invoke());
            _settings = VpmPackagerProjectSettings.Load();
            Reload();
            VpmmIndexDownloader.Subscribe(_settings, IndexChanged);
            EditorApplication.projectChanged += ProjectChanged;
        }

        public void OnDisable()
        {
            EditorApplication.projectChanged -= ProjectChanged;
            VpmmIndexDownloader.Unsubscribe(IndexChanged);
            _export?.SaveSelectionOverrides();
            _export = null;
            _repaint = null;
        }

        internal static bool IsManifest(string path) =>
            string.Equals(Path.GetFileName(path), "package.json", StringComparison.OrdinalIgnoreCase);

        private void ProjectChanged()
        {
            _ids.SetValues(VpmPackageIds.Collect(VpmJsonIO.GetEmbeddedPackageFolderName(_assetPath), _indexCache));
            _export?.RebuildEntries();
            _repaint?.Invoke();
        }

        private void IndexChanged(VpmmIndexCache.CacheData cache)
        {
            _indexCache = cache;
            _ids.SetValues(VpmPackageIds.Collect(VpmJsonIO.GetEmbeddedPackageFolderName(_assetPath), cache));
            _depWarningsDirty = true;
            _lastPackage = _lastRelease = null;
            _reviewRelease = false;
            _repaint?.Invoke();
        }

        public void OnInspectorGUI(string assetPath)
        {
            if (!IsManifest(assetPath)) return;
            if (_assetPath != assetPath)
            {
                var repaint = _repaint;
                OnDisable();
                OnEnable(assetPath, repaint);
            }

            var enabled = GUI.enabled;
            var labelWidth = EditorGUIUtility.labelWidth;
            try
            {
                GUI.enabled = true;
                EditorGUIUtility.labelWidth = VpmInspectorGui.Narrow ? 88 : 104;
                if (Event.current.type == EventType.Layout && VpmPackageJsonAssetMenu.TakeRequest(_assetPath, out var seeds))
                {
                    _export?.SaveSelectionOverrides();
                    _export = new VpmExportPanel(_assetPath, seeds);
                    _showExport = true;
                }
                DrawInspector();
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
                GUI.enabled = enabled;
            }
        }

        private void ShowPackageMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Open manifest"), false,
                () => AssetDatabase.OpenAsset(AssetDatabase.LoadMainAssetAtPath(_assetPath)));
            menu.AddItem(new GUIContent("Reload manifest"), false, Reload);
            menu.AddItem(new GUIContent("Show file location"), false,
                () => EditorUtility.RevealInFinder(VpmJsonIO.ToFullPath(_assetPath)));
            menu.AddItem(new GUIContent("View raw JSON"), _showRawJson, () =>
            {
                _showRawJson = _showAdvanced = true;
                _repaint?.Invoke();
            });
            if (AssetImporter.GetAtPath(_assetPath) is PackageManifestImporter)
            {
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("Show import settings"), ShowImportSettings, ToggleImportSettings);
            }
            menu.ShowAsContext();
        }

        internal void ToggleImportSettings()
        {
            ShowImportSettings = !ShowImportSettings;
            _repaint?.Invoke();
        }

        private void DrawInspector()
        {
            VpmInspectorGui.Header(string.IsNullOrEmpty(_model?.displayName) ? "Untitled package" : _model.displayName,
                ref _showSettings, ShowPackageMenu);
            if (_showSettings) DrawVpmmSettings();
            if (_model == null)
            {
                EditorGUILayout.HelpBox(_loadError, MessageType.Error);
                DrawRawJson();
                if (GUILayout.Button("Reload")) Reload();
                return;
            }

            if (_export == null) _export = new VpmExportPanel(_assetPath);
            DrawManifest();
            var author = string.IsNullOrWhiteSpace(_model.author.name) ? "No author" : _model.author.name;
            if (VpmInspectorGui.Section("Author & links", ref _showAuthor, _showAuthor ? "" : author))
            {
                Text("Name", ref _model.author.name, "Author name");
                Text("Email", ref _model.author.email, "Optional");
                Text("Website", ref _model.author.url, "https://");
                Text("Changelog", ref _model.changelogUrl, "https://");
            }

            if (VpmInspectorGui.Section("Dependencies", ref _showDeps, _vpmDeps.Count.ToString(), "+", () =>
            {
                _showDeps = true;
                _vpmDeps.Add(new StringPair());
                Changed();
            }))
            {
                DrawPairs(_vpmDeps, true);
                DrawVpmDependencyIndexWarnings();
            }

            if (VpmInspectorGui.Section("Advanced", ref _showAdvanced, "Legacy & raw JSON"))
            {
                EditorGUILayout.SelectableLabel(_assetPath, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                _showFolders = EditorGUILayout.Foldout(_showFolders, $"Legacy folders ({_legacyFolders.Count})", true);
                if (_showFolders) DrawPairs(_legacyFolders, false);
                _showFiles = EditorGUILayout.Foldout(_showFiles, $"Legacy files ({_legacyFiles.Count})", true);
                if (_showFiles) DrawPairs(_legacyFiles, false);
                _showPackages = EditorGUILayout.Foldout(_showPackages, $"Legacy packages ({_legacyPackages.Count})", true);
                if (_showPackages) DrawLegacyPackages();
                DrawRawJson();
            }

            var canWrite = CanWriteToAssetPath(_assetPath, out var reason);
            if (!canWrite) EditorGUILayout.HelpBox(reason, MessageType.Info);
            var valid = Validate();
            if (!string.IsNullOrEmpty(_saveError)) EditorGUILayout.HelpBox(_saveError, MessageType.Error);

            var destination = _settings.Destination;
            if (VpmInspectorGui.Section("Export", ref _showExport, _export.Summary(destination, _showExport)))
            {
                _export.Draw(_settings, _model);
                if (destination != _settings.Destination) _review = false;
            }
            var unavailable = _export.Unavailable(_settings);
            if (unavailable != null) EditorGUILayout.HelpBox(unavailable, MessageType.Warning);
            DrawActions(canWrite && valid, unavailable == null && !VpmExportJob.Busy);
        }

        private void Changed()
        {
            _dirty = _depWarningsDirty = true;
            _review = _reviewRelease = false;
            _saveError = null;
        }

        private void Text(string label, ref string value, string placeholder = null)
        {
            var field = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent(label));
            var next = VpmInspectorGui.TextInput(field, "vpm." + label, value, placeholder);
            if (next == value) return;
            value = next;
            Changed();
        }

        private void DrawManifest()
        {
            if (_lastPackage != _model.name)
            {
                _lastPackage = _model.name;
                _lastRelease = VpmmIndexCache.TryGetPackageVersions(_indexCache, _lastPackage, out var versions)
                    ? PickLatestVersion(versions) : null;
            }

            var exists = VpmmIndexCache.TryGetManifest(_indexCache, _model.name, _model.version, out _);
            var release = exists ? _model.version : _lastRelease;
            var action = !_showManifest || string.IsNullOrEmpty(release) ? null :
                (release == _lastRelease ? "Last release " : "Load ") + release;
            var version = string.IsNullOrWhiteSpace(_model.version) ? "No version" : "v" + _model.version;
            if (VpmInspectorGui.Section("Manifest", ref _showManifest, _showManifest ? "" : version,
                action, () => _reviewRelease = !_reviewRelease, historyIcon: true))
            {
                if (_reviewRelease && action != null)
                {
                    EditorGUILayout.HelpBox($"Replace the current fields with version {release}?", MessageType.Info);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("Load version") &&
                            VpmmIndexCache.TryGetManifest(_indexCache, _model.name, release, out var manifest))
                        {
                            GUI.FocusControl(null);
                            ApplyManifestToEditor(manifest);
                            Changed();
                        }
                        if (GUILayout.Button("Cancel")) _reviewRelease = false;
                    }
                }
                Text("Display name", ref _model.displayName);
                var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("Package ID"));
                var name = _ids.Field(rect, "vpm.id", _model.name, Array.Empty<string>());
                name = _ids.Suggestions("vpm.id", name);
                if (name != _model.name) { _model.name = name; Changed(); }
                DrawVersion();
                string license;
                if (VpmInspectorGui.Narrow)
                {
                    Text("Unity version", ref _model.unity);
                    var field = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("License"));
                    license = _licenses.Field(field, "vpm.license", _model.license, Array.Empty<string>());
                }
                else
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        Text("Unity version", ref _model.unity);
                        GUILayout.Label("License", GUILayout.Width(48));
                        var field = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight,
                            GUILayout.Width(Mathf.Min(156, EditorGUIUtility.currentViewWidth - 240)));
                        license = _licenses.Field(field, "vpm.license", _model.license, Array.Empty<string>());
                    }
                }
                license = _licenses.Suggestions("vpm.license", license);
                if (license != _model.license) { _model.license = license; Changed(); }
                var area = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(false, 56), new GUIContent("Description"));
                var description = EditorGUI.TextArea(area, _model.description, EditorStyles.textArea);
                if (description != _model.description) { _model.description = description; Changed(); }
            }
            if (exists) EditorGUILayout.HelpBox("This version already exists in the VPMM index.", MessageType.Warning);
        }

        // All three shortcuts are relative to the same baseline, even if clicked in succession.
        internal static string NextVersion(string baseline, int part)
        {
            var core = (baseline ?? "").Split('-', '+')[0].Split('.');
            if (core.Length != 3 || part < 0 || part > 2) return null;
            var numbers = new int[3];
            for (var i = 0; i < 3; i++)
                if (!int.TryParse(core[i], out numbers[i]) || numbers[i] < 0) return null;
            if (numbers[part] == int.MaxValue) return null;
            numbers[part]++;
            for (var i = part + 1; i < 3; i++) numbers[i] = 0;
            return string.Join(".", numbers);
        }

        private void DrawVersion()
        {
            var baseline = _lastRelease ?? _savedVersion;
            var rect = EditorGUILayout.GetControlRect(false, VpmInspectorGui.Narrow ? 42 : 20);
            var buttons = rect;
            if (VpmInspectorGui.Narrow)
            {
                buttons.yMin += 22;
                rect.height = 19;
            }
            else
            {
                buttons.xMin = buttons.xMax - 154;
                rect.xMax = buttons.x - 4;
            }

            var version = EditorGUI.TextField(rect, "Version", _model.version);
            for (var i = 0; i < 3; i++)
            {
                var next = NextVersion(baseline, 2 - i);
                var button = new Rect(buttons.x + i * buttons.width / 3, buttons.y, buttons.width / 3, buttons.height);
                var style = i == 0 ? EditorStyles.miniButtonLeft : i == 1 ? EditorStyles.miniButtonMid : EditorStyles.miniButtonRight;
                var text = i == 0 ? "Patch" : i == 1 ? "Minor" : "Major";
                using (new EditorGUI.DisabledScope(next == null))
                {
                    if (GUI.Toggle(button, next == version, new GUIContent(text, next ?? "Enter a version first"), style) && version != next)
                    {
                        GUI.FocusControl(null);
                        version = next;
                    }
                }
            }
            if (version != _model.version) { _model.version = version; Changed(); }
        }

        private static string PickLatestVersion(IEnumerable<string> versions)
        {
            var list = (versions ?? Array.Empty<string>()).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
            if (list.Count == 0) return null;
            list.Sort((a, b) => hackebein.vpm.packager.editor.semver.SemverComparable.Compare(b, a));
            return list[0];
        }

        private void ApplyManifestToEditor(Dictionary<string, object> manifest)
        {
            if (manifest == null) return;
            var loaded = VpmPackageManifestModel.FromRawRoot(manifest);

            _model.name = loaded.name;
            _model.displayName = loaded.displayName;
            _model.version = loaded.version;
            _model.description = loaded.description;
            _model.unity = loaded.unity;
            _model.license = loaded.license;
            _model.changelogUrl = loaded.changelogUrl;
            _model.author.name = loaded.author.name;
            _model.author.email = loaded.author.email;
            _model.author.url = loaded.author.url;

            _model.vpmDependencies = loaded.vpmDependencies;
            _model.legacyFolders = loaded.legacyFolders;
            _model.legacyFiles = loaded.legacyFiles;
            _model.legacyPackages = loaded.legacyPackages;

            _vpmDeps = ToList(_model.vpmDependencies);
            _legacyFolders = ToList(_model.legacyFolders);
            _legacyFiles = ToList(_model.legacyFiles);
            _legacyPackages = _model.legacyPackages != null ? _model.legacyPackages.ToList() : new List<string>();
        }

        private void DrawVpmDependencyIndexWarnings()
        {
            if (_indexCache == null) return;
            if (_indexCache.packages == null || _indexCache.packages.Count == 0) return;

            if (_depWarningsDirty || _editingDependency != _ids.EditingControl)
            {
                _editingDependency = _ids.EditingControl;
                _depWarningsCache.Clear();

                for (var i = 0; i < _vpmDeps.Count; i++)
                {
                    // A partial ID may have no matches until the background refresh finishes.
                    if (_editingDependency == "vpm.dep." + i) continue;
                    var row = _vpmDeps[i];
                    if (row == null) continue;
                    var depName = (row.key ?? "").Trim();
                    var depRange = (row.value ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(depName)) continue;

                    if (!_indexCache.packages.TryGetValue(depName, out var versionsDict) || versionsDict == null || versionsDict.Count == 0)
                    {
                        _depWarningsCache.Add($"Dependency package not found in index: {depName}");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(depRange) || depRange == "*" || depRange.Equals("x", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var versions = versionsDict.Keys;
                    if (!hackebein.vpm.packager.editor.semver.SemverRange.AnySatisfies(depRange, versions))
                        _depWarningsCache.Add($"No versions match range for {depName}: \"{depRange}\"");
                }

                _depWarningsDirty = false;
            }

            foreach (var w in _depWarningsCache)
                EditorGUILayout.HelpBox(w, MessageType.Warning);
        }

        private void DrawPairs(List<StringPair> entries, bool dependencies)
        {
            var narrow = EditorGUIUtility.currentViewWidth < 430;
            if (!narrow)
            {
                var heading = EditorGUILayout.GetControlRect(false, 16);
                var valueWidth = (heading.width - 30) * .39f;
                EditorGUI.LabelField(heading, dependencies ? "Package ID" : "Legacy path", EditorStyles.miniLabel);
                heading.xMin = heading.xMax - valueWidth - 24;
                EditorGUI.LabelField(heading, dependencies ? "Version range" : "GUID (optional)", EditorStyles.miniLabel);
            }
            else EditorGUILayout.LabelField(dependencies ? "Package ID and version range" : "Legacy path and optional GUID", EditorStyles.miniLabel);

            for (var i = 0; i < entries.Count; i++)
            {
                var row = entries[i];
                var rect = EditorGUILayout.GetControlRect(false, narrow ? 42 : 20);
                var remove = new Rect(rect.xMax - 21, rect.y, 21, 20);
                rect.xMax -= 24;
                var range = rect;
                if (narrow)
                {
                    rect.height = 19;
                    range.yMin += 22;
                }
                else
                {
                    range.xMin += rect.width * .61f;
                    rect.xMax = range.x - 4;
                }

                var control = "vpm.dep." + i;
                var key = dependencies
                    ? _ids.Field(rect, control, row.key, entries.Where(r => r != row).Select(r => r.key).Append(_model.name))
                    : EditorGUI.TextField(rect, row.key);
                var value = EditorGUI.TextField(range, row.value);
                if (GUI.Button(remove, new GUIContent("×", "Remove entry"), EditorStyles.miniButton))
                {
                    _ids.Close();
                    entries.RemoveAt(i);
                    Changed();
                    break;
                }
                if (dependencies) key = _ids.Suggestions(control, key);
                if (key == row.key && value == row.value) continue;
                row.key = key;
                row.value = value;
                Changed();
            }
            if (GUILayout.Button(dependencies ? "+ Add dependency" : "+ Add entry", EditorStyles.miniButton))
            {
                entries.Add(new StringPair());
                Changed();
            }
        }

        private void DrawLegacyPackages()
        {
            for (var i = 0; i < _legacyPackages.Count; i++)
            {
                var rect = EditorGUILayout.GetControlRect();
                var remove = new Rect(rect.xMax - 21, rect.y, 21, rect.height);
                rect.xMax -= 24;
                var control = "vpm.legacy." + i;
                var key = _ids.Field(rect, control, _legacyPackages[i], Array.Empty<string>());
                if (GUI.Button(remove, "×", EditorStyles.miniButton))
                {
                    _legacyPackages.RemoveAt(i);
                    _ids.Close();
                    Changed();
                    break;
                }
                key = _ids.Suggestions(control, key);
                if (key == _legacyPackages[i]) continue;
                _legacyPackages[i] = key;
                Changed();
            }
            if (GUILayout.Button("+ Add package", EditorStyles.miniButton))
            {
                _legacyPackages.Add("");
                Changed();
            }
        }

        private string InvalidEntry()
        {
            var folder = VpmJsonIO.GetEmbeddedPackageFolderName(_assetPath);
            if (folder.Length > 0 && _model.name != folder) return $"Package ID must match the folder {folder}.";
            if (_vpmDeps.Any(d => string.IsNullOrWhiteSpace(d.key) || string.IsNullOrWhiteSpace(d.value)))
                return "Each dependency needs a package ID and a version range.";
            if (_vpmDeps.Any(d => string.Equals(d.key.Trim(), _model.name.Trim(), StringComparison.OrdinalIgnoreCase)))
                return "A package cannot depend on itself.";
            if (_vpmDeps.Select(d => d.key.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _vpmDeps.Count)
                return "A dependency ID is listed twice.";
            return null;
        }

        private bool Validate()
        {
            var invalid = InvalidEntry();
            if (invalid != null)
            {
                EditorGUILayout.HelpBox(invalid, MessageType.Error);
                var folder = VpmJsonIO.GetEmbeddedPackageFolderName(_assetPath);
                if (!string.IsNullOrEmpty(folder) && folder != _model.name && GUILayout.Button("Use folder ID"))
                {
                    GUI.FocusControl(null);
                    _model.name = folder;
                    Changed();
                }
            }
            _model.vpmDependencies = FromList(_vpmDeps);
            var valid = invalid == null;
            foreach (var issue in _model.ValidateForVpm())
            {
                var error = issue.severity == VpmPackageManifestModel.ValidationIssue.Severity.Error;
                valid &= !error;
                EditorGUILayout.HelpBox(issue.message, error ? MessageType.Error :
                    issue.severity == VpmPackageManifestModel.ValidationIssue.Severity.Warning ? MessageType.Warning : MessageType.Info);
            }
            return valid;
        }

        private void DrawActions(bool canApply, bool canExport)
        {
            EditorGUILayout.Space(4);
            if (!string.IsNullOrWhiteSpace(_job.Message))
            {
                EditorGUILayout.HelpBox(_job.Message, _job.Failed ? MessageType.Error : MessageType.Info);
                if (_job.SavedPath != null && GUILayout.Button("Show ZIP", EditorStyles.miniButton))
                    EditorUtility.RevealInFinder(_job.SavedPath);
            }
            if (_review && _dirty)
            {
                EditorGUILayout.HelpBox("Include your unapplied edits in the export?", MessageType.Info);
                using (new EditorGUI.DisabledScope(!canExport))
                {
                    using (new EditorGUI.DisabledScope(!canApply))
                        if (GUILayout.Button("Apply and continue") && Apply()) Export();
                    if (GUILayout.Button("Use saved manifest")) Export();
                }
                if (GUILayout.Button("Cancel")) _review = false;
                return;
            }

            // A 320-point dock can leave only 307 points with the vertical scrollbar.
            var stackStatus = EditorGUIUtility.currentViewWidth < 285;
            if (_dirty && stackStatus) VpmInspectorGui.Edited(18);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (_dirty && !stackStatus) VpmInspectorGui.Edited(26);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!_dirty))
                {
                    if (GUILayout.Button("Revert", GUILayout.Height(26))) Reload();
                    using (new EditorGUI.DisabledScope(!canApply))
                        if (GUILayout.Button("Apply", GUILayout.Height(26))) Apply();
                }
                using (new EditorGUI.DisabledScope(!canExport))
                {
                    if (VpmInspectorGui.Primary(VpmExportJob.Busy ? "Working…" : VpmExportPanel.ActionLabel(_settings.Destination),
                        _settings.Destination))
                    {
                        if (_dirty) _review = true;
                        else Export();
                    }
                }
            }
        }

        private void Export()
        {
            _review = false;
            _saveError = null;
            try
            {
                if (!VpmJsonIO.TryReadJsonObjectAtAssetPath(_assetPath, out var root, out var error))
                {
                    _saveError = error;
                    return;
                }
                var saved = VpmPackageManifestModel.FromRawRoot(root);
                var issue = saved.ValidateForVpm().FirstOrDefault(i =>
                    i.severity == VpmPackageManifestModel.ValidationIssue.Severity.Error);
                if (issue.message != null)
                {
                    _saveError = "Saved manifest: " + issue.message;
                    return;
                }
                var localPath = _settings.Destination == ExportDestination.Vpmm ? null : _export.OutputPath(saved.name, saved.version);
                _export.SaveSelectionOverrides();
                _job.Run(_assetPath, _export.Selected.ToArray(), localPath, _settings);
                _settings = VpmPackagerProjectSettings.Load();
            }
            catch (Exception ex) { _saveError = ex.Message; }
        }

        private void DrawRawJson()
        {
            _showRawJson = EditorGUILayout.Foldout(_showRawJson, "Raw JSON", true);
            if (!_showRawJson) return;

            using (new EditorGUI.DisabledScope(true))
            {
                if (_rawJson == null)
                    _rawJson = SafeReadText(_assetPath);

                EditorGUILayout.TextArea(_rawJson, GUILayout.MinHeight(160));
            }
        }

        private void Reload()
        {
            _ids.Close();
            _licenses.Close();
            _dirty = _review = _reviewRelease = false;
            _depWarningsDirty = true;
            _saveError = null;
            _loadError = null;
            _model = null;
            _rawJson = null;

            if (string.IsNullOrWhiteSpace(_assetPath))
            {
                _loadError = "Could not resolve asset path.";
                return;
            }

            if (!VpmJsonIO.TryReadJsonObjectAtAssetPath(_assetPath, out var root, out var error))
            {
                _loadError = error;
                _showRawJson = true;
                return;
            }

            _model = VpmPackageManifestModel.FromRawRoot(root);
            _savedVersion = _model.version;
            _vpmDeps = ToList(_model.vpmDependencies);
            _legacyFolders = ToList(_model.legacyFolders);
            _legacyFiles = ToList(_model.legacyFiles);
            _legacyPackages = _model.legacyPackages != null ? _model.legacyPackages.ToList() : new List<string>();
        }

        private bool Apply()
        {
            _saveError = InvalidEntry();
            if (_saveError != null || !CanWriteToAssetPath(_assetPath, out _saveError)) return false;
            _model.vpmDependencies = FromList(_vpmDeps);
            _model.legacyFolders = FromList(_legacyFolders);
            _model.legacyFiles = FromList(_legacyFiles);
            _model.legacyPackages = _legacyPackages.ToList();
            _saveError = _model.ValidateForVpm().FirstOrDefault(i =>
                i.severity == VpmPackageManifestModel.ValidationIssue.Severity.Error).message;
            if (_saveError != null) return false;
            var root = _model.ToRawRootPreservingUnknown();
            if (!VpmJsonIO.TryWriteJsonObjectToAssetPath(_assetPath, root, out _saveError)) return false;
            Reload();
            return _model != null;
        }

        private static List<StringPair> ToList(Dictionary<string, string> dict)
        {
            if (dict == null) return new List<StringPair>();
            return dict
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new StringPair { key = kv.Key ?? "", value = kv.Value ?? "" })
                .ToList();
        }

        private static Dictionary<string, string> FromList(List<StringPair> list)
        {
            var dict = new Dictionary<string, string>();
            if (list == null) return dict;

            foreach (var row in list)
            {
                if (row == null) continue;
                var k = (row.key ?? "").Trim();
                if (string.IsNullOrWhiteSpace(k)) continue;
                dict[k] = (row.value ?? "").Trim();
            }

            return dict;
        }

        private static string SafeReadText(string assetPath)
        {
            try
            {
                return File.ReadAllText(VpmJsonIO.ToFullPath(assetPath));
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private void DrawVpmmSettings()
        {
            EditorGUILayout.LabelField("VPMM settings", EditorStyles.boldLabel);

            var settings = _settings;

            EditorGUI.BeginChangeCheck();

            var keys = (settings.vpmmKeyHistory ?? new List<string>())
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct()
                .ToList();

            var currentKey = (settings.vpmmApiKey ?? "").Trim();

            var options = new List<string> { "<Custom / Unsaved>" };
            options.AddRange(keys.Select(VpmPackagerProjectSettings.GetMaskedKeyLabel));

            var selectedIndex = 0;
            if (!string.IsNullOrWhiteSpace(currentKey))
            {
                var match = keys.FindIndex(k => string.Equals(k, currentKey, StringComparison.Ordinal));
                if (match >= 0) selectedIndex = match + 1;
            }

            // Saved keys dropdown with remove button ("-") after it.
            var newIndex = selectedIndex;
            using (new EditorGUILayout.HorizontalScope())
            {
                newIndex = EditorGUILayout.Popup("Saved keys", selectedIndex, options.ToArray());
                using (new EditorGUI.DisabledScope(newIndex == 0))
                {
                    if (GUILayout.Button("-", GUILayout.Width(24)))
                    {
                        if (newIndex > 0 && newIndex - 1 < keys.Count)
                        {
                            var toRemove = keys[newIndex - 1];
                            settings.vpmmKeyHistory.Remove(toRemove);
                            if (string.Equals(settings.vpmmApiKey, toRemove, StringComparison.Ordinal))
                                settings.vpmmApiKey = "";
                            EditorGUI.EndChangeCheck();
                            SaveSettings();
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }

            if (newIndex != selectedIndex && newIndex > 0 && newIndex - 1 < keys.Count)
            {
                settings.vpmmApiKey = keys[newIndex - 1];
                currentKey = settings.vpmmApiKey;
            }

            // API key input with save button ("+") after it.
            using (new EditorGUILayout.HorizontalScope())
            {
                settings.vpmmApiKey = EditorGUILayout.PasswordField("API key", settings.vpmmApiKey ?? "");
                if (GUILayout.Button("+", GUILayout.Width(24)))
                {
                    VpmPackagerProjectSettings.AddKeyToHistory(settings, settings.vpmmApiKey);
                    EditorGUI.EndChangeCheck(); // avoid double-save logic below; we'll save explicitly
                    SaveSettings();
                    GUIUtility.ExitGUI();
                }
            }

            if (EditorGUI.EndChangeCheck()) SaveSettings();
        }

        private void SaveSettings()
        {
            // Export selection changes may have been saved since the settings panel opened.
            var project = VpmPackagerProjectSettings.Load();
            project.vpmmApiKey = _settings.vpmmApiKey;
            project.vpmmKeyHistory = _settings.vpmmKeyHistory;
            VpmPackagerProjectSettings.Save(project, refreshAssets: false);
            _settings = project;
            VpmmIndexDownloader.SettingsChanged(project);
        }

        private static bool CanWriteToAssetPath(string assetPath, out string reason)
        {
            reason = null;
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                reason = "Could not determine file path.";
                return false;
            }

            try
            {
                var fullPath = VpmJsonIO.ToFullPath(assetPath);
                if (!File.Exists(fullPath))
                {
                    reason = "File does not exist on disk.";
                    return false;
                }

                var attrs = File.GetAttributes(fullPath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    reason = "File is read-only on disk. Remove the read-only attribute (or check it out from version control) to Apply changes.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
        }
    }
}

