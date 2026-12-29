using System.Collections.Generic;
using RobotFramework.Controllers.GamePieceSystem;
using RobotFramework.GamePieceSystem;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public sealed class GamePiecePathPreview : EditorWindow
{
    private static readonly Color PathColor = new(0.25f, 0.9f, 1f);
    private static readonly HashSet<MonoBehaviour> VisibleGraphs = new();
    private const string PreviewMenu = "Animations/Game Piece Path Preview";
    private const string EditModeMenu = "Animations/Animation Edit Mode";

    [SerializeField] private MonoBehaviour source;
    [SerializeField] private List<string> route = new();
    private Vector2 scroll;

    [MenuItem("Tools/" + PreviewMenu)]
    private static void Open()
    {
        var window = GetWindow<GamePiecePathPreview>("Game Piece Path Preview");
        if (!window.source) window.UseSelection();
    }

    [InitializeOnLoadMethod]
    private static void RegisterGraphPreview()
    {
        SceneView.duringSceneGui += DrawGraphs;
        Editor.SceneContextMenu.Add(PreviewMenu, () => ToggleGraph(SceneMenuSource()),
            enabled: () => SceneMenuSource(),
            isChecked: () => VisibleGraphs.Contains(SceneMenuSource()));
        Editor.SceneContextMenu.Add(EditModeMenu, () => AnimationPathEditor.Toggle(SceneMenuSource()),
            enabled: () => AnimationPathEditor.CanEdit(SceneMenuSource()),
            isChecked: () => IsEditing(SceneMenuSource()));
    }

    [MenuItem("GameObject/" + PreviewMenu, false, 49)]
    private static void ToggleGraphPreview(MenuCommand command) => ToggleGraph(MenuSource(command));

    [MenuItem("GameObject/" + PreviewMenu, true)]
    private static bool ValidateGraphPreview(MenuCommand command)
    {
        var component = MenuSource(command);
        Menu.SetChecked("GameObject/" + PreviewMenu, VisibleGraphs.Contains(component));
        return component;
    }

    [MenuItem("GameObject/" + EditModeMenu, false, 50)]
    private static void ToggleEditMode(MenuCommand command) => AnimationPathEditor.Toggle(MenuSource(command));

    [MenuItem("GameObject/" + EditModeMenu, true)]
    private static bool ValidateEditMode(MenuCommand command)
    {
        var source = MenuSource(command);
        Menu.SetChecked("GameObject/" + EditModeMenu, IsEditing(source));
        return AnimationPathEditor.CanEdit(source);
    }

    private static MonoBehaviour MenuSource(MenuCommand command) =>
        FindSource(command?.context as GameObject ?? Selection.activeGameObject);

    private static MonoBehaviour SceneMenuSource() =>
        AnimationPathEditor.SceneEditingSource ?? FindSource(Selection.activeGameObject);

    private static bool IsEditing(MonoBehaviour source) =>
        source && AnimationPathEditor.ActiveSource == source && AnimationPathEditor.CanEdit(source);

    internal static bool HasPaths(MonoBehaviour component) =>
        component && component is not GamePiecePathEdits &&
        (component is IGamePieceGraphSource || ReadWaypoints(component).Count > 0);

    internal static MonoBehaviour FindSource(GameObject target)
    {
        if (!target || EditorUtility.IsPersistent(target) ||
            StageUtility.GetStageHandle(target) != StageUtility.GetCurrentStageHandle()) return null;
        if (target.GetComponentInParent<IGamePieceGraphSource>(true) is MonoBehaviour graphSource) return graphSource;
        for (var ancestor = target.transform; ancestor; ancestor = ancestor.parent)
        {
            foreach (var component in ancestor.GetComponents<MonoBehaviour>())
                if (HasPaths(component)) return component;
        }
        return null;
    }

    private static void ToggleGraph(MonoBehaviour component)
    {
        if (!component) return;
        if (!VisibleGraphs.Remove(component)) VisibleGraphs.Add(component);
        SceneView.RepaintAll();
    }

    private void OnEnable()
    {
        minSize = new Vector2(360f, 240f);
        SceneView.duringSceneGui += DrawScene;
        SceneView.RepaintAll();
    }

    private void OnDisable()
    {
        SceneView.duringSceneGui -= DrawScene;
        SceneView.RepaintAll();
    }

    private void OnSelectionChange() => Repaint();

    private void UseSelection()
    {
        var component = FindSource(Selection.activeGameObject);
        if (component) SetSource(component);
    }

    private void SetSource(MonoBehaviour component)
    {
        if (source == component) return;
        source = component;
        route.Clear();
        SceneView.RepaintAll();
    }

    private void OnGUI()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            SetSource((MonoBehaviour)EditorGUILayout.ObjectField("Source", source, typeof(MonoBehaviour), true));
            using (new EditorGUI.DisabledScope(!Selection.activeGameObject || EditorUtility.IsPersistent(Selection.activeGameObject)))
            {
                if (GUILayout.Button("Use Selection", GUILayout.ExpandWidth(false))) UseSelection();
            }
        }

        if (!IsInCurrentStage(source))
        {
            EditorGUILayout.HelpBox("Select a GameObject with game piece states in the scene or Prefab Mode, then click Use Selection. You can also drag its component into Source.", MessageType.Info);
            return;
        }

        if (source is IGamePieceGraphSource)
        {
            EditorGUILayout.HelpBox("The graph preview shows every node and bidirectional connection. Enable Gizmos to see the overlay.", MessageType.Info);
            if (GUILayout.Button(VisibleGraphs.Contains(source) ? "Hide Graph Preview" : "Show Graph Preview"))
                ToggleGraph(source);
            return;
        }

        var waypoints = ReadWaypoints(source);
        if (waypoints.Count == 0)
        {
            EditorGUILayout.HelpBox("The source has no serialized GamePieceState fields.", MessageType.Info);
            return;
        }

        EditorGUILayout.HelpBox("Add waypoints in the order you want to preview. The Scene view connects their current target positions. Enable Gizmos to see the overlay.", MessageType.Info);
        using (var scrollView = new EditorGUILayout.ScrollViewScope(scroll))
        {
            scroll = scrollView.scrollPosition;
            DrawRoute(waypoints);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Available Waypoints", EditorStyles.boldLabel);
            foreach (var entry in waypoints)
            {
                var waypoint = entry.Value;
                using (new EditorGUILayout.HorizontalScope())
                {
                    string name = waypoint.Target ? waypoint.Label : $"{waypoint.Label} (missing target)";
                    EditorGUILayout.LabelField(new GUIContent(name, entry.Key));
                    using (new EditorGUI.DisabledScope(!waypoint.Target))
                    {
                        if (GUILayout.Button("Add", GUILayout.Width(54)))
                        {
                            route.Add(entry.Key);
                            SceneView.RepaintAll();
                        }
                    }
                }
            }
        }
    }

    private void DrawRoute(Dictionary<string, Waypoint> waypoints)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField("Preview Route", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(route.Count == 0))
            {
                if (GUILayout.Button("Clear", GUILayout.ExpandWidth(false)))
                {
                    route.Clear();
                    SceneView.RepaintAll();
                }
            }
        }

        for (int index = 0; index < route.Count; index++)
        {
            string path = route[index];
            string label = waypoints.TryGetValue(path, out var waypoint) && waypoint.Target
                ? waypoint.Label
                : $"{path} (missing target)";
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(new GUIContent($"{index + 1}. {label}", path));
                using (new EditorGUI.DisabledScope(index == 0))
                {
                    if (GUILayout.Button(new GUIContent("↑", "Move up"), GUILayout.Width(28)))
                    {
                        MoveWaypoint(index, index - 1);
                    }
                }
                using (new EditorGUI.DisabledScope(index == route.Count - 1))
                {
                    if (GUILayout.Button(new GUIContent("↓", "Move down"), GUILayout.Width(28)))
                    {
                        MoveWaypoint(index, index + 1);
                    }
                }
                if (GUILayout.Button(new GUIContent("×", "Remove waypoint"), GUILayout.Width(28)))
                {
                    route.RemoveAt(index);
                    SceneView.RepaintAll();
                    break;
                }
            }
        }
    }

    private void MoveWaypoint(int index, int destination)
    {
        (route[index], route[destination]) = (route[destination], route[index]);
        SceneView.RepaintAll();
    }

    internal static bool IsInCurrentStage(MonoBehaviour component) => component && !EditorUtility.IsPersistent(component) &&
        StageUtility.GetStageHandle(component.gameObject) == StageUtility.GetCurrentStageHandle();

    internal static Dictionary<string, Waypoint> ReadWaypoints(MonoBehaviour component)
    {
        using var serialized = new SerializedObject(component);
        using var property = serialized.GetIterator();
        var waypoints = new Dictionary<string, Waypoint>();
        bool enterChildren = true;
        while (property.Next(enterChildren))
        {
            enterChildren = property.propertyType is SerializedPropertyType.Generic or SerializedPropertyType.ManagedReference;
            bool isState = property.propertyType == SerializedPropertyType.Generic && !property.isArray && property.type == nameof(GamePieceState)
                || property.propertyType == SerializedPropertyType.ManagedReference && property.managedReferenceValue is GamePieceState;
            if (!isState) continue;

            using var nameProperty = property.FindPropertyRelative(nameof(GamePieceState.name));
            using var targetProperty = property.FindPropertyRelative(nameof(GamePieceState.stateTarget));
            using var numberProperty = property.FindPropertyRelative(nameof(GamePieceState.stateNum));
            if (nameProperty == null || targetProperty == null || numberProperty == null) continue;

            string name = nameProperty.stringValue;
            var target = targetProperty.objectReferenceValue as Transform;
            using var regionProperty = property.FindPropertyRelative(nameof(GamePieceState.allowedRegion));
            waypoints.Add(property.propertyPath, new Waypoint(
                string.IsNullOrWhiteSpace(name) ? property.displayName : name, target, numberProperty.intValue,
                AnimationPathGraph.ReadRegion(regionProperty)));
            enterChildren = false;
        }

        return waypoints;
    }

    private void DrawScene(SceneView sceneView)
    {
        if (Event.current.type != EventType.Repaint || !sceneView.drawGizmos || !IsInCurrentStage(source) || IsEditing(source) ||
            source is IGamePieceGraphSource) return;

        var waypoints = ReadWaypoints(source);
        using var scope = new Handles.DrawingScope(PathColor, Matrix4x4.identity);
        if (route.Count == 0)
        {
            foreach (var waypoint in waypoints.Values)
            {
                if (!waypoint.Target) continue;
                DrawWaypoint(waypoint.Target, waypoint.Label);
                AnimationRegionHandles.Draw(waypoint.Target, waypoint.Region);
            }
            return;
        }

        Transform previous = null;
        for (int index = 0; index < route.Count; index++)
        {
            if (!waypoints.TryGetValue(route[index], out var waypoint) || !waypoint.Target)
            {
                previous = null;
                continue;
            }

            if (previous) DrawSegment(previous.position, waypoint.Target.position);
            DrawWaypoint(waypoint.Target, $"{index + 1}. {waypoint.Label}");
            AnimationRegionHandles.Draw(waypoint.Target, waypoint.Region);
            previous = waypoint.Target;
        }
    }

    private static void DrawGraphs(SceneView sceneView)
    {
        if (Event.current.type != EventType.Repaint || !sceneView.drawGizmos) return;
        VisibleGraphs.RemoveWhere(component => !component);
        foreach (var component in VisibleGraphs)
        {
            if (!IsInCurrentStage(component) || IsEditing(component)) continue;
            int graphIndex = 0;
            foreach (var graph in AnimationPathGraph.Read(component))
                DrawAuthoringGraph(graph, graphIndex++);
        }
    }

    internal static void DrawAuthoringGraph(AnimationPathGraph graph, int graphIndex)
    {
        var color = Color.HSVToRGB(Mathf.Repeat(0.52f + graphIndex * 0.618f, 1f), 0.65f, 1f);
        using var scope = new Handles.DrawingScope(color, Matrix4x4.identity);
        foreach (var edge in graph.Edges)
        {
            var (first, second) = edge.Key;
            var a = graph.ById[first].Target;
            var b = graph.ById[second].Target;
            if (!a || !b) continue;
            if (edge.Value.Factor == 0f)
            {
                Handles.DrawLine(a.position, b.position, 3f);
                continue;
            }

            var arc = new GamePieceGraph.ConnectionArc(a.position, b.position, graph.RobotRotation, edge.Value);
            const int segments = 24;
            var samples = new Vector3[segments + 1];
            for (int i = 0; i <= segments; i++) samples[i] = arc.Evaluate((float)i / segments);
            Handles.DrawAAPolyLine(3f, samples);
        }

        foreach (var point in graph.Points)
        {
            if (!point.Target) continue;
            string label = string.IsNullOrWhiteSpace(graph.Name) ? point.Label : $"{graph.Name}: {point.Label}";
            if (point.IsPreload) label += " (preload)";
            DrawWaypoint(point.Target, label);
            AnimationRegionHandles.Draw(point.Target, point.Region);
        }
    }

    private static void DrawWaypoint(Transform target, string label)
    {
        Vector3 position = target.position;
        float size = HandleUtility.GetHandleSize(position);
        Handles.SphereHandleCap(0, position, Quaternion.identity, size * 0.055f, EventType.Repaint);
        Handles.DrawLine(position, position + target.forward * (size * 0.15f));
        Handles.Label(position + Vector3.up * (size * 0.06f), label);
    }

    private static void DrawSegment(Vector3 start, Vector3 end)
    {
        Vector3 direction = end - start;
        float distance = direction.magnitude;
        if (distance < 0.0001f) return;

        Handles.DrawLine(start, end, 3f);
        Vector3 middle = (start + end) * 0.5f;
        float size = Mathf.Min(HandleUtility.GetHandleSize(middle) * 0.12f, distance * 0.35f);
        Handles.ConeHandleCap(0, middle, Quaternion.LookRotation(direction), size, EventType.Repaint);
    }

    internal readonly struct Waypoint
    {
        public readonly string Label;
        public readonly Transform Target;
        public readonly int StateNumber;
        public readonly GamePieceRegion Region;

        public Waypoint(string label, Transform target, int stateNumber, GamePieceRegion region = default)
        {
            Label = label;
            Target = target;
            StateNumber = stateNumber;
            Region = region;
        }
    }
}
