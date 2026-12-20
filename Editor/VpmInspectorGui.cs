using UnityEditor;
using UnityEngine;

namespace hackebein.vpm.packager.editor
{
    internal static class VpmInspectorGui
    {
        private static GUIStyle _summary;
        private static GUIStyle _activeAction;
        private static GUIStyle _history;
        private static GUIStyle[] _destinations;
        internal static GUIStyle Summary => _summary ??= new GUIStyle(EditorStyles.miniLabel)
            { alignment = TextAnchor.MiddleRight, clipping = TextClipping.Clip };

        internal static bool Narrow => EditorGUIUtility.currentViewWidth < 370;

        internal static void Header(string title, ref bool settings, System.Action showMenu)
        {
            var r = EditorGUILayout.GetControlRect(false, 54);
            DrawPackage(new Rect(r.x + 2, r.y + 4, 44, 44));
            var name = new Rect(r.x + 53, r.y + 6, Mathf.Max(30, r.width - 110), 22);
            var style = new GUIStyle(EditorStyles.boldLabel) { fontSize = Narrow ? 13 : 15 };
            EditorGUI.LabelField(name, new GUIContent(title, title), style);
            name.y += 19;
            EditorGUI.LabelField(name, "VPM Packager", EditorStyles.miniLabel);
            var settingsRect = new Rect(r.xMax - 53, r.y + 13, 26, 24);
            if (GUI.Button(settingsRect, EditorGUIUtility.TrIconContent("SettingsIcon", "VPMM settings and saved keys"), EditorStyles.iconButton))
                settings = !settings;
            if (GUI.Button(new Rect(r.xMax - 23, r.y + 13, 23, 24), new GUIContent("⋮", "Package actions"), EditorStyles.miniButton))
                showMenu();
        }

        // Draw at GUI scale, without introducing a texture import or an external icon dependency.
        private static void DrawPackage(Rect rect)
        {
            if (Event.current.type != EventType.Repaint) return;
            Vector3 P(float x, float y) => new Vector3(rect.x + x, rect.y + y, 0);
            void Face(Color color, params Vector3[] points)
            {
                Handles.color = color;
                Handles.DrawAAConvexPolygon(points);
            }
            using (new Handles.DrawingScope(Color.white))
            {
                var dark = new Color(.16f, .34f, .61f);
                var mid = new Color(.28f, .55f, .84f);
                var light = new Color(.53f, .77f, .99f);
                Face(mid, P(6, 18), P(22, 26), P(22, 43), P(6, 35));
                Face(dark, P(22, 26), P(38, 18), P(38, 35), P(22, 43));
                for (var y = 16; y >= 8; y -= 4)
                {
                    Face(dark, P(9, y + 2), P(22, y - 5), P(35, y + 2), P(22, y + 9));
                    Face(y == 8 ? new Color(.72f, .87f, 1) : light,
                        P(9, y), P(22, y - 7), P(35, y), P(22, y + 7));
                }
                Face(mid, P(16, 8), P(22, 5), P(28, 8), P(22, 11));
                Face(light, P(6, 18), P(22, 26), P(17, 31), P(1, 23));
                Face(mid, P(22, 26), P(38, 18), P(43, 23), P(27, 31));
            }
        }

        internal static bool Section(string title, ref bool expanded, string summary = "",
            string action = null, System.Action clicked = null, bool historyIcon = false)
        {
            EditorGUILayout.Space(2);
            var row = EditorGUILayout.GetControlRect(false, 26);
            var background = new Rect(row.x - 3, row.y, row.width + 6, row.height);
            var dark = EditorGUIUtility.isProSkin;
            EditorGUI.DrawRect(background, dark ? new Color(.26f, .26f, .26f) : new Color(.84f, .84f, .84f));
            background.height = 1;
            EditorGUI.DrawRect(background, dark ? new Color(.13f, .13f, .13f) : new Color(.58f, .58f, .58f));

            var body = row;
            if (action != null)
            {
                var style = EditorStyles.miniButton;
                if (historyIcon)
                    style = _history ??= new GUIStyle(style) { padding = { left = style.padding.left + 17 } };
                var content = new GUIContent(action, action);
                var size = style.CalcSize(content);
                var width = Mathf.Min(row.width * .53f, size.x + 8);
                // The native button has a fixed height. Center its painted bounds in the header.
                var button = new Rect(row.xMax - width, Mathf.Round(row.center.y - size.y / 2), width, size.y);
                if (GUI.Button(button, content, style)) clicked?.Invoke();
                if (historyIcon) DrawHistory(button);
                body.xMax = button.x - 3;
            }
            if (GUI.Button(body, GUIContent.none, GUIStyle.none))
            {
                GUI.FocusControl(null);
                expanded = !expanded;
            }
            var arrow = new Rect(body.x + 2, body.y + 5, 14, 16);
            if (Event.current.type == EventType.Repaint)
                EditorStyles.foldout.Draw(arrow, GUIContent.none, false, false, expanded, false);
            body.xMin += 18;
            EditorGUI.LabelField(body, title, EditorStyles.boldLabel);
            var offset = EditorStyles.boldLabel.CalcSize(new GUIContent(title)).x + 6;
            if (body.width > offset && !string.IsNullOrEmpty(summary))
            {
                body.xMin += offset;
                EditorGUI.LabelField(body, new GUIContent(summary, summary), Summary);
            }
            if (expanded) EditorGUILayout.Space(2);
            return expanded;
        }

        private static void DrawHistory(Rect button)
        {
            if (Event.current.type != EventType.Repaint) return;
            var center = new Vector3(button.x + 13.5f, Mathf.Floor(button.center.y) + .5f);
            Vector3 P(float x, float y) => center + new Vector3(x, y);
            using (new Handles.DrawingScope(EditorStyles.label.normal.textColor))
            {
                Handles.DrawWireArc(center, Vector3.forward, new Vector3(-5, -1).normalized, 305, 5.5f);
                Handles.DrawAAPolyLine(2f, P(-5.5f, -5), P(-5.5f, -1), P(-1.5f, -1));
                Handles.DrawAAPolyLine(2f, P(0, -3), center, P(2.5f, 1.5f));
            }
        }

        internal static string TextInput(Rect rect, string control, string value, string placeholder)
        {
            GUI.SetNextControlName(control);
            var next = EditorGUI.TextField(rect, value);
            // Paint the hint separately so it never enters the editable buffer or the manifest.
            if (Event.current.type == EventType.Repaint && string.IsNullOrEmpty(next) &&
                !string.IsNullOrEmpty(placeholder) && GUI.GetNameOfFocusedControl() != control)
            {
                rect.xMin += 2;
                var previous = GUI.contentColor;
                GUI.contentColor = EditorGUIUtility.isProSkin
                    ? new Color(.78f, .78f, .78f) : new Color(1f, 1f, 1f, .60f);
                GUI.Label(rect, placeholder, EditorStyles.label);
                GUI.contentColor = previous;
            }
            return next;
        }

        internal static void Edited(float height)
        {
            var rect = EditorGUILayout.GetControlRect(false, height, GUILayout.Width(54));
            if (Event.current.type != EventType.Repaint) return;
            using (new Handles.DrawingScope(EditorGUIUtility.isProSkin
                ? new Color(1f, .74f, .36f) : new Color(.62f, .34f, .05f)))
            {
                Handles.DrawSolidDisc(new Vector3(rect.x + 7, rect.center.y), Vector3.forward, 3.5f);
            }
            rect.xMin += 16;
            GUI.Label(rect, "Edited", EditorStyles.miniLabel);
        }

        internal static ExportDestination DestinationBar(Rect row, ExportDestination current, string[] labels)
        {
            // These native styles otherwise paint an 18-point background inside the taller row.
            _destinations ??= new[]
            {
                new GUIStyle(EditorStyles.miniButtonLeft) { fixedHeight = 0 },
                new GUIStyle(EditorStyles.miniButtonMid) { fixedHeight = 0 },
                new GUIStyle(EditorStyles.miniButtonRight) { fixedHeight = 0 }
            };
            var choice = current;
            var button = row;
            for (var i = 0; i < labels.Length; i++)
            {
                // Reserve more room for ZIP + VPMM than for the two shorter labels.
                button.xMax = i == 2 ? row.xMax : Mathf.Round(row.x + row.width * (i == 0 ? .32f : .61f));
                var selected = i == (int)current;
                if (GUI.Toggle(button, selected, GUIContent.none, _destinations[i]) && !selected)
                    choice = (ExportDestination)i;
                DrawActionLabel(button, labels[i], (ExportDestination)i, selected);
                button.xMin = button.xMax;
            }
            return choice;
        }

        // Draw at GUI scale, without editor-version-specific icon names or extra texture assets.
        private static void DrawActionLabel(Rect rect, string text, ExportDestination destination, bool selected)
        {
            if (Event.current.type != EventType.Repaint) return;
            var content = new GUIContent(text);
            var label = EditorStyles.label;
            if (selected && EditorGUIUtility.isProSkin)
                label = _activeAction ??= new GUIStyle(EditorStyles.label) { normal = { textColor = Color.white } };
            var width = label.CalcSize(content).x;
            var x = Mathf.Round(rect.center.x - (width + 17) / 2);
            var y = Mathf.Round(rect.center.y) - 7;
            Vector3 P(float dx, float dy) => new Vector3(x + dx + .5f, y + dy - .5f);
            var tint = label.normal.textColor;
            if (!GUI.enabled) tint.a = .5f;
            using (new Handles.DrawingScope(tint))
            {
                if (destination == ExportDestination.Zip)
                {
                    Handles.DrawAAPolyLine(2f, P(1,2), P(13,2), P(13,10), P(1,10), P(1,2));
                    Handles.DrawAAPolyLine(2f, P(7,10), P(7,13));
                    Handles.DrawAAPolyLine(2f, P(4,13), P(10,13));
                }
                else if (destination == ExportDestination.Vpmm)
                {
                    Handles.DrawAAPolyLine(2f, P(4,11), P(2,11), P(1,10), P(1,8), P(2,6), P(4,5),
                        P(5,3), P(7,2), P(9,2), P(11,4), P(11,6), P(13,7), P(14,9), P(13,11), P(11,11));
                    Handles.DrawAAPolyLine(2f, P(4,9), P(7,6), P(10,9));
                    Handles.DrawAAPolyLine(2f, P(7,6), P(7,14));
                }
                else
                {
                    Handles.DrawAAPolyLine(2f, P(1,2), P(13,2), P(13,5), P(1,5), P(1,2));
                    Handles.DrawAAPolyLine(2f, P(2,5), P(2,13), P(12,13), P(12,5));
                    Handles.DrawAAPolyLine(2f, P(5,8), P(9,8));
                }
            }
            GUI.Label(Rect.MinMaxRect(x + 17, rect.y, rect.xMax - 1, rect.yMax), content, label);
        }

        internal static bool Primary(string text, ExportDestination destination)
        {
            var width = Mathf.Max(82, EditorStyles.label.CalcSize(new GUIContent(text)).x + 31);
            var rect = GUILayoutUtility.GetRect(width, 26, GUI.skin.button, GUILayout.Width(width), GUILayout.Height(26));
            var color = GUI.backgroundColor;
            GUI.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.52f, .92f, 1.65f) : new Color(.55f, .77f, 1f);
            bool clicked;
            try { clicked = GUI.Button(rect, GUIContent.none); }
            finally { GUI.backgroundColor = color; }
            DrawActionLabel(rect, text, destination, true);
            return clicked;
        }
    }
}
