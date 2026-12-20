using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace hackebein.vpm.packager.editor
{
    internal sealed class VpmAutocomplete
    {
        private readonly GUIContent _dropdown;
        private readonly string _placeholder;
        private IEnumerable<string> _values;
        private string _active, _queryControl, _query;
        private string[] _excluded;
        private string[] _choices = Array.Empty<string>();
        private int _index;
        private int _keyboardControl;
        internal string EditingControl => _queryControl;

        internal VpmAutocomplete(string tooltip, IEnumerable<string> values = null, string placeholder = null)
        {
            _dropdown = new GUIContent("▾", tooltip);
            _placeholder = placeholder;
            _values = values ?? Array.Empty<string>();
        }

        internal void SetValues(IEnumerable<string> values)
        {
            _values = values;
            if (_queryControl == null) return;
            var selected = _active == null ? null : _choices[_index];
            UpdateChoices();
            _index = Math.Max(0, Array.IndexOf(_choices, selected));
        }

        internal string[] Matches(string query, IEnumerable<string> excluded)
        {
            var omit = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
            query = (query ?? "").Trim();
            var starts = new List<string>(6);
            var contains = new List<string>(6);
            foreach (var id in _values)
            {
                if (omit.Contains(id)) continue;
                var pos = id.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (pos == 0) starts.Add(id);
                else if (pos > 0 && contains.Count < 6) contains.Add(id);
                if (starts.Count == 6) break;
            }
            return starts.Concat(contains).Take(6).ToArray();
        }

        internal void Close() => _active = _queryControl = null;

        private void UpdateChoices()
        {
            _choices = Matches(_query, _excluded);
            _active = _choices.Length > 0 ? _queryControl : null;
        }

        private void Open(string control, string query, IEnumerable<string> excluded)
        {
            _queryControl = control;
            _query = query;
            _excluded = excluded.ToArray();
            UpdateChoices();
            _keyboardControl = GUIUtility.keyboardControl;
            _index = 0;
        }

        internal string Field(Rect rect, string control, string value, IEnumerable<string> excluded)
        {
            var drop = new Rect(rect.xMax - 21, rect.y, 21, rect.height);
            rect.xMax = drop.x - 1;
            var evt = Event.current;
            if (evt.type == EventType.KeyDown && (_active == control
                ? GUIUtility.keyboardControl == _keyboardControl : GUI.GetNameOfFocusedControl() == control))
            {
                var open = _active == control;
                switch (evt.keyCode)
                {
                    case KeyCode.UpArrow:
                    case KeyCode.DownArrow:
                        if (!open) Open(control, value, excluded);
                        else _index = (_index + _choices.Length + (evt.keyCode == KeyCode.DownArrow ? 1 : -1)) % _choices.Length;
                        evt.Use();
                        break;
                    case KeyCode.Return:
                    case KeyCode.KeypadEnter:
                        if (open)
                        {
                            value = _choices[_index];
                            GUI.FocusControl(null);
                            Close();
                            evt.Use();
                        }
                        break;
                    case KeyCode.Escape:
                    case KeyCode.Tab:
                        if (open && evt.keyCode == KeyCode.Escape) evt.Use();
                        Close();
                        break;
                }
            }

            var typed = VpmInspectorGui.TextInput(rect, control, value, _placeholder);
            if (typed != value) Open(control, typed, excluded);
            if (GUI.Button(drop, _dropdown, EditorStyles.miniButton))
            {
                if (_active == control) Close();
                else
                {
                    EditorGUI.FocusTextInControl(control);
                    Open(control, "", excluded);
                }
            }
            return typed;
        }

        // Draw below the whole row so suggestions never cover a neighboring field.
        internal string Suggestions(string control, string value)
        {
            if (_queryControl != control) return value;
            // IMGUI can report an empty control name during Layout while a dependency is being edited.
            if (Event.current.type == EventType.Layout && GUIUtility.keyboardControl != _keyboardControl)
            {
                Close();
                return value;
            }
            if (_active == null) return value;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                for (var i = 0; i < _choices.Length; i++)
                {
                    var r = EditorGUILayout.GetControlRect(false, 20);
                    if (i == _index || r.Contains(Event.current.mousePosition))
                        EditorGUI.DrawRect(r, EditorGUIUtility.isProSkin
                            ? new Color(0.18f, 0.34f, 0.5f) : new Color(0.64f, 0.8f, 0.95f));
                    if (!GUI.Button(r, new GUIContent(_choices[i], _choices[i]), EditorStyles.label)) continue;
                    value = _choices[i];
                    GUI.FocusControl(null);
                    Close();
                }
            }
            return value;
        }
    }
}
