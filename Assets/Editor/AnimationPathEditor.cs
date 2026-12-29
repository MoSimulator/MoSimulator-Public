using System;
using System.Collections.Generic;
using System.Linq;
using RobotFramework.Controllers.GamePieceSystem;
using RobotFramework.GamePieceSystem;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

internal sealed class AnimationPathEditor : EditorWindow
{
    [SerializeField] private MonoBehaviour source;
    [SerializeField] private string graphName;
    [SerializeField] private string pointId;
    private Vector2 scroll;
    private static AnimationPathEditor activeWindow;

    internal static MonoBehaviour ActiveSource => activeWindow ? activeWindow.source : null;
    internal static MonoBehaviour SceneEditingSource => CanEdit(ActiveSource) ? ActiveSource : null;

    internal static void Toggle(MonoBehaviour component)
    {
        if (!CanEdit(component)) return;
        if (ActiveSource == component)
        {
            activeWindow.Close();
            return;
        }
        var window = GetWindow<AnimationPathEditor>("Animation Edit Mode");
        window.SetSource(component);
        window.Focus();
    }

    internal static bool CanEdit(MonoBehaviour component) =>
        component is IGamePieceGraphSource && GamePiecePathPreview.IsInCurrentStage(component) &&
        !EditorApplication.isPlayingOrWillChangePlaymode;

    private void OnEnable()
    {
        activeWindow = this;
        minSize = new Vector2(360, 300);
        SceneView.duringSceneGui += DrawScene;
        Undo.undoRedoPerformed += OnUndoRedo;
        AnimationPointProperties.Schedule(source);
    }

    private void OnDisable()
    {
        if (activeWindow == this) activeWindow = null;
        SceneView.duringSceneGui -= DrawScene;
        Undo.undoRedoPerformed -= OnUndoRedo;
        SceneView.RepaintAll();
    }

    private void OnSelectionChange() => Repaint();

    private void OnUndoRedo()
    {
        AnimationPointProperties.Schedule(source);
        RefreshViews();
    }

    private void SetSource(MonoBehaviour component)
    {
        if (source == component) return;
        source = component;
        AnimationPointProperties.Schedule(source);
        graphName = null;
        pointId = null;
        RefreshViews();
    }

    private void OnGUI()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            var component = (MonoBehaviour)EditorGUILayout.ObjectField("Source", source, typeof(MonoBehaviour), true);
            if (component != source && (!component || GamePiecePathPreview.HasPaths(component))) SetSource(component);
            if (GUILayout.Button("Use Selection", GUILayout.ExpandWidth(false)))
            {
                var selected = GamePiecePathPreview.FindSource(Selection.activeGameObject);
                if (selected) SetSource(selected);
            }
        }

        if (!CanEdit(source))
        {
            string message = source && source is not IGamePieceGraphSource
                ? "Legacy waypoints are read-only. Use Game Piece Path Preview to view them."
                : "Select a robot with a game piece graph in the scene or in Prefab Mode.";
            EditorGUILayout.HelpBox(message, MessageType.Info);
            return;
        }

        var graphs = AnimationPathGraph.Read(source);
        if (graphs.Count == 0)
        {
            EditorGUILayout.HelpBox("This source currently has no game piece paths.", MessageType.Info);
            return;
        }

        int graphIndex = Mathf.Max(0, graphs.FindIndex(graph => graph.Name == graphName));
        int chosen = EditorGUILayout.Popup("Graph", graphIndex, graphs.Select(graph => graph.Name).ToArray());
        var current = graphs[chosen];
        if (current.Name != graphName) Select(current.Name, null);

        using var view = new EditorGUILayout.ScrollViewScope(scroll);
        scroll = view.scrollPosition;
        int pointIndex = Mathf.Max(0, current.Points.FindIndex(point => point.Id == pointId));
        var point = current.Points.Count > 0
            ? current.Points[EditorGUILayout.Popup("Point", pointIndex, current.Points.Select(item => item.Label).ToArray())]
            : null;
        if (point != null && point.Id != pointId) Select(current.Name, point.Id);
        if (point != null) DrawPoint(current, point);
        if (GUILayout.Button("Add Point"))
        {
            AddPoint(current, point);
            GUIUtility.ExitGUI();
        }
        DrawConnections(current, point);
    }

    private void DrawPoint(AnimationPathGraph graph, AnimationPathGraph.Node point)
    {
        var target = point.Target;
        using (new EditorGUI.DisabledScope(true))
            EditorGUILayout.ObjectField("Target", target, typeof(Transform), true);
        if (CanMove(target))
        {
            EditorGUI.BeginChangeCheck();
            Vector3 position = EditorGUILayout.Vector3Field("Local Position", target.localPosition);
            Vector3 rotation = EditorGUILayout.Vector3Field("Local Rotation", target.localEulerAngles);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(target, "Move Animation Point");
                target.localPosition = position;
                if (rotation != target.localEulerAngles) target.localEulerAngles = rotation;
                PrefabUtility.RecordPrefabInstancePropertyModifications(target);
                RefreshViews();
            }
        }

        DrawRegion(graph, point);
        if (point.Authored == null) return;

        GamePieceState state = point.Authored.state;
        EditorGUI.BeginChangeCheck();
        string name = EditorGUILayout.DelayedTextField("Name", state.name);
        float speed = EditorGUILayout.FloatField("Move Speed", state.stateMoveSpeed);
        float acceleration = EditorGUILayout.FloatField(
            new GUIContent("Max Acceleration", "Inches per second squared. Zero uses the move speed immediately."),
            state.maxAcceleration);
        float deceleration = EditorGUILayout.FloatField(
            new GUIContent("Deceleration", "Inches per second squared on the final leg. Zero stops immediately on arrival."),
            state.deceleration);
        float turnSpeed = EditorGUILayout.FloatField("Angular Speed", state.angularSpeed);
        bool smooth = EditorGUILayout.Toggle("Smooth Handoff", state.smoothHandoff);
        if (EditorGUI.EndChangeCheck())
        {
            name = name.Trim();
            if (name != state.name && !PointNameIsAvailable(graph, point, name))
                name = state.name;

            EditPath(graph, "Edit Animation Point", _ =>
            {
                state.name = name;
                state.stateMoveSpeed = speed;
                state.maxAcceleration = Mathf.Max(0f, acceleration);
                state.deceleration = Mathf.Max(0f, deceleration);
                state.angularSpeed = turnSpeed;
                state.smoothHandoff = smooth;
            });
        }
        if (GUILayout.Button("Remove Point from Graph"))
        {
            EditPath(graph, "Remove Animation Point", path =>
            {
                path.points.Remove(point.Authored);
                path.connections.RemoveAll(edge => edge.first == point.Id || edge.second == point.Id);
                path.removedPointIds ??= new List<string>();
                path.removedPointIds.Add(point.Id);
            });
            AnimationPointProperties.Schedule(source);
            GUIUtility.ExitGUI();
        }
    }

    private bool PointNameIsAvailable(AnimationPathGraph graph, AnimationPathGraph.Node point, string name)
    {
        if (!string.IsNullOrWhiteSpace(name) &&
            !graph.Points.Any(other => other != point &&
                string.Equals(other.Label.Trim(), name, StringComparison.OrdinalIgnoreCase)) &&
            !GamePiecePathPreview.ReadWaypoints(source).Values.Any(waypoint =>
                string.Equals(waypoint.Label.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            return true;

        EditorUtility.DisplayDialog("Animation Point Name", "Enter a unique, non-empty point name.", "OK");
        return false;
    }

    private const float DefaultRegionInches = 2f;

    private void DrawRegion(AnimationPathGraph graph, AnimationPathGraph.Node point)
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Allowed Region", EditorStyles.boldLabel);
        bool editable = CanEditRegion(point);
        using (new EditorGUI.DisabledScope(!editable))
        {
            var region = point.Region;
            EditorGUI.BeginChangeCheck();
            region.shape = (GamePieceRegionShape)EditorGUILayout.EnumPopup(
                new GUIContent("Shape", "None keeps the piece on the exact point, as it always was."), region.shape);
            if (region.shape != GamePieceRegionShape.None)
            {
                // A shape picked for the first time gets a volume worth dragging rather than nothing.
                if (point.Region.shape == GamePieceRegionShape.None)
                {
                    if (region.size.sqrMagnitude <= 0f) region.size = Vector3.one * DefaultRegionInches;
                    if (region.radius <= 0f) region.radius = DefaultRegionInches;
                }
                region.center = EditorGUILayout.Vector3Field(
                    new GUIContent("Center (in)", "Offset from the point, in inches, in the point's own axes."),
                    region.center);
                if (region.shape == GamePieceRegionShape.Box)
                {
                    region.size = EditorGUILayout.Vector3Field(
                        new GUIContent("Size (in)", "Full size of the box, in inches."), region.size);
                }
                else
                {
                    region.radius = EditorGUILayout.FloatField(
                        new GUIContent("Radius (in)", "Radius of the sphere, in inches."), region.radius);
                }
            }
            if (EditorGUI.EndChangeCheck() && editable) WriteRegion(graph, point, region);
        }

        if (!editable)
        {
            EditorGUILayout.HelpBox("This point has no state to store a region on.", MessageType.Info);
            return;
        }

        if (point.Region.shape != GamePieceRegionShape.None)
        {
            EditorGUILayout.HelpBox("Drag the box faces or the sphere handles in the Scene view. The piece stops at " +
                "the nearest spot inside this region instead of driving to the exact point.", MessageType.None);
        }

        if (!point.RegionOverridden) return;
        EditorGUILayout.HelpBox("This region was set here and overrides the one the robot's script declares.",
            MessageType.Info);
        if (!GUILayout.Button("Reset Region to Script")) return;
        EditPath(graph, "Reset Allowed Region", path => path.ClearRegion(point.Id));
        GUIUtility.ExitGUI();
    }

    private static bool CanEditRegion(AnimationPathGraph.Node point) => point.State != null;

    private void WriteRegion(AnimationPathGraph graph, AnimationPathGraph.Node point, GamePieceRegion region)
    {
        const string undoName = "Edit Allowed Region";
        if (point.Authored != null)
        {
            EditPath(graph, undoName, _ => point.Authored.state.allowedRegion = region);
        }
        else
        {
            EditPath(graph, undoName, path => path.SetRegion(point.Id, region));
            point.RegionOverridden = true;
        }
        point.Region = region;
    }

    private void DrawConnections(AnimationPathGraph graph, AnimationPathGraph.Node selected)
    {
        EditorGUILayout.LabelField("Connections", EditorStyles.boldLabel);
        foreach (var edge in graph.Edges)
        {
            var (first, second) = edge.Key;
            var from = graph.ById[first];
            var to = graph.ById[second];
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"{from.Label} ↔ {to.Label}");
                using (new EditorGUI.DisabledScope(first == second || !from.Target || !to.Target))
                {
                    if (GUILayout.Button(new GUIContent("Split", "Insert a point halfway along this connection"),
                            EditorStyles.miniButton, GUILayout.Width(42)))
                    {
                        AddPoint(graph, from, to);
                        GUIUtility.ExitGUI();
                    }
                }
                if (GUILayout.Button("Disconnect", GUILayout.ExpandWidth(false)))
                {
                    ChangeConnection(graph, first, second, false);
                    GUIUtility.ExitGUI();
                }
            }
            using (var change = new EditorGUI.ChangeCheckScope())
            {
                float factor = EditorGUILayout.Slider(new GUIContent("Curve Factor",
                    "0 draws a straight line. At ±100 the curve is a semicircle between the points."),
                    edge.Value.Factor, -100f, 100f);
                var axis = (GamePieceCurveAxis)EditorGUILayout.EnumPopup(new GUIContent("Curve Axis",
                    "Robot-local direction that a positive factor bends toward. Negative factors bend away."),
                    edge.Value.Axis);
                if (change.changed)
                    EditPath(graph, "Change Animation Curve", path =>
                        SetConnection(graph, path, first, second, true, new GamePieceCurve(factor, axis)));
            }
        }

        if (selected == null) return;
        var candidates = graph.Points.Where(point => point != selected &&
            !graph.Edges.ContainsKey(GamePiecePathEdits.Order(selected.Id, point.Id))).ToArray();
        using var disabled = new EditorGUI.DisabledScope(candidates.Length == 0);
        if (!GUILayout.Button("Connect Selected Point To…")) return;
        var menu = new GenericMenu();
        var menuSource = source;
        foreach (var point in candidates)
        {
            string label = point.Label.Replace('/', '∕');
            if (candidates.Count(candidate => candidate.Label == point.Label) > 1)
                label += $" ({Array.IndexOf(candidates, point) + 1})";
            menu.AddItem(new GUIContent(label), false, () =>
            {
                if (source == menuSource && CanEdit(source)) ChangeConnection(graph, selected.Id, point.Id, true);
            });
        }
        menu.ShowAsContext();
    }

    private void ChangeConnection(AnimationPathGraph graph, string first, string second, bool connected)
    {
        EditPath(graph, connected ? "Connect Animation Points" : "Disconnect Animation Points",
            path => SetConnection(graph, path, first, second, connected));
    }

    private static void SetConnection(AnimationPathGraph graph, GamePiecePathEdits.Path path,
        string first, string second, bool connected, GamePieceCurve curve = default)
    {
        var key = GamePiecePathEdits.Order(first, second);
        bool hasBaseEdge = graph.BaseEdges.TryGetValue(key, out var baseCurve);
        bool needsOverride = hasBaseEdge != connected ||
            connected && (baseCurve.Factor != curve.Factor || baseCurve.Axis != curve.Axis);
        if (!needsOverride)
        {
            path.connections.RemoveAll(edge => GamePiecePathEdits.Order(edge.first, edge.second) == key);
            return;
        }

        var connection = new GamePiecePathEdits.Connection(key.First, key.Second, connected, curve.Factor, curve.Axis);
        int index = path.connections.FindIndex(edge => GamePiecePathEdits.Order(edge.first, edge.second) == key);
        if (index < 0)
        {
            path.connections.Add(connection);
            return;
        }

        // Keep the active slider attached to the same row throughout a drag.
        path.connections[index] = connection;
        for (int i = path.connections.Count - 1; i > index; i--)
        {
            var edge = path.connections[i];
            if (GamePiecePathEdits.Order(edge.first, edge.second) == key) path.connections.RemoveAt(i);
        }
    }

    private void AddPoint(AnimationPathGraph graph, AnimationPathGraph.Node from, AnimationPathGraph.Node to = null)
    {
        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        string undoName = to == null ? "Add Animation Point" : "Split Animation Connection";
        Undo.SetCurrentGroupName(undoName);
        try
        {
            var point = CreatePoint(graph, from, to, undoName);
            EditPath(graph, undoName, path =>
            {
                path.points.Add(point);
                if (to == null) return;
                SetConnection(graph, path, from.Id, to.Id, false);
                SetConnection(graph, path, from.Id, point.id, true);
                SetConnection(graph, path, point.id, to.Id, true);
            });
            Undo.CollapseUndoOperations(group);
            Select(graph.Name, point.id);
            AnimationPointProperties.Schedule(source);
        }
        catch
        {
            Undo.RevertAllDownToGroup(group);
            throw;
        }
    }

    private GamePiecePathEdits.Point CreatePoint(AnimationPathGraph graph, AnimationPathGraph.Node from,
        AnimationPathGraph.Node to, string undoName)
    {
        Transform anchor = from?.Target;
        Transform parent = CanMove(anchor) ? anchor.parent : source.transform;
        Transform end = to?.Target;
        if (end)
        {
            // Keep the midpoint on the mechanism shared by both ends where possible.
            while (parent != source.transform && !end.IsChildOf(parent)) parent = parent.parent;
        }
        string name = GameObjectUtility.GetUniqueNameForSibling(parent, end ? "Animation Midpoint" : "Animation Point");
        var target = new GameObject(name);
        if (target.scene != parent.gameObject.scene) SceneManager.MoveGameObjectToScene(target, parent.gameObject.scene);
        Undo.RegisterCreatedObjectUndo(target, undoName);
        Undo.SetTransformParent(target.transform, parent, "Parent Animation Point");
        Undo.RecordObject(target.transform, "Place Animation Point");
        if (end)
        {
            var curve = graph.Edges[GamePiecePathEdits.Order(from.Id, to.Id)];
            var arc = new GamePieceGraph.ConnectionArc(anchor.position, end.position, graph.RobotRotation, curve);
            target.transform.SetPositionAndRotation(arc.Evaluate(0.5f),
                Quaternion.Slerp(anchor.rotation, end.rotation, 0.5f));
        }
        else
        {
            target.transform.localPosition = (anchor && anchor.parent == parent ? anchor.localPosition : Vector3.zero) + Vector3.right * 0.1f;
            target.transform.localRotation = anchor && anchor.parent == parent ? anchor.localRotation : Quaternion.identity;
        }
        PrefabUtility.RecordPrefabInstancePropertyModifications(target.transform);

        var waypoints = GamePiecePathPreview.ReadWaypoints(source).Values;
        int number = 1;
        var used = new HashSet<int>(graph.Points.Select(point => point.StateNumber));
        used.UnionWith(waypoints.Select(point => point.StateNumber));
        while (used.Contains(number)) number++;
        var names = new HashSet<string>(graph.Points.Select(point => point.Label.Trim()), StringComparer.OrdinalIgnoreCase);
        names.UnionWith(waypoints.Select(waypoint => waypoint.Label.Trim()));
        string stateName = name;
        for (int suffix = 2; names.Contains(stateName); suffix++) stateName = $"{name} {suffix}";
        return new GamePiecePathEdits.Point
        {
            id = "point:" + Guid.NewGuid().ToString("N"),
            state = new GamePieceState
            {
                name = stateName,
                stateNum = number,
                stateTarget = target.transform,
                stateMoveSpeed = from?.State?.stateMoveSpeed > 0 ? from.State.stateMoveSpeed : 24f,
                maxAcceleration = from?.State?.maxAcceleration ?? 0f,
                deceleration = from?.State?.deceleration ?? 0f,
                angularSpeed = from?.State?.angularSpeed > 0 ? from.State.angularSpeed : 360f
            }
        };
    }

    private void EditPath(AnimationPathGraph graph, string undoName, Action<GamePiecePathEdits.Path> edit)
    {
        var storage = AnimationPathGraph.FindEdits(source);
        if (!storage) storage = Undo.AddComponent<GamePiecePathEdits>(source.gameObject);
        if (!storage) throw new InvalidOperationException("Unity could not add path data to this robot.");
        Undo.RecordObject(storage, undoName);
        storage.source = source;
        var path = storage.paths.Find(candidate => candidate.name == graph.Name);
        if (path == null)
        {
            path = new GamePiecePathEdits.Path
            {
                name = graph.Name,
                originalNodes = graph.Points.Where(point => point.Authored == null).Select(point => point.Id).ToList()
            };
            storage.paths.Add(path);
        }
        edit(path);
        PrefabUtility.RecordPrefabInstancePropertyModifications(storage);
        RefreshViews();
    }

    private void DrawScene(SceneView view)
    {
        if (!CanEdit(source)) return;
        var sceneEvent = Event.current;
        CaptureBackgroundClicks(sceneEvent);
        if (sceneEvent.alt) return;
        // Scene view rotation can drift during orbiting, but handle drawing requires a unit quaternion.
        Quaternion handleRotation = view.rotation.normalized;
        Transform selectedTarget = null;
        AnimationPathGraph selectedGraph = null;
        AnimationPathGraph.Node selectedPoint = null;
        int graphIndex = 0;
        foreach (var graph in AnimationPathGraph.Read(source))
        {
            if (Event.current.type == EventType.Repaint) GamePiecePathPreview.DrawAuthoringGraph(graph, graphIndex++);
            foreach (var point in graph.Points)
            {
                if (!point.Target) continue;
                bool selected = graph.Name == graphName && point.Id == pointId;
                if (selected)
                {
                    selectedTarget = point.Target;
                    selectedGraph = graph;
                    selectedPoint = point;
                }
                Color color = selected ? new Color(1f, 0.78f, 0.28f) : new Color(0.55f, 0.92f, 1f);
                using var drawing = new Handles.DrawingScope(color, Matrix4x4.identity);
                Vector3 position = point.Target.position;
                float radius = HandleUtility.GetHandleSize(position) * 0.075f;
                if (Handles.Button(position, handleRotation, radius, radius, Handles.CircleHandleCap))
                    Select(graph.Name, point.Id);
                if (!selected) AnimationRegionHandles.Draw(point.Target, point.Region);
            }
        }

        DragRegion(selectedGraph, selectedPoint);
        if (!CanMove(selectedTarget)) return;
        EditorGUI.BeginChangeCheck();
        var rotation = Tools.pivotRotation == PivotRotation.Local ? selectedTarget.rotation : Quaternion.identity;
        Vector3 moved = Handles.PositionHandle(selectedTarget.position, rotation);
        if (!EditorGUI.EndChangeCheck()) return;
        Undo.RecordObject(selectedTarget, "Move Animation Point");
        selectedTarget.position = moved;
        PrefabUtility.RecordPrefabInstancePropertyModifications(selectedTarget);
        RefreshViews();
    }

    private void DragRegion(AnimationPathGraph graph, AnimationPathGraph.Node point)
    {
        if (graph == null || point == null || !point.Target) return;
        var region = point.Region;
        using var drawing = new Handles.DrawingScope(new Color(1f, 0.78f, 0.28f), Matrix4x4.identity);
        if (!CanEditRegion(point))
        {
            AnimationRegionHandles.Draw(point.Target, region);
            return;
        }
        if (AnimationRegionHandles.Edit(point.Target, ref region)) WriteRegion(graph, point, region);
    }

    private static void CaptureBackgroundClicks(Event sceneEvent)
    {
        int control = GUIUtility.GetControlID(FocusType.Passive);
        switch (sceneEvent.GetTypeForControl(control))
        {
            case EventType.Layout:
                if (!sceneEvent.alt) HandleUtility.AddDefaultControl(control);
                break;
            case EventType.MouseDown:
                if (!sceneEvent.alt && sceneEvent.button == 0 && GUIUtility.hotControl == 0 &&
                    HandleUtility.nearestControl == control)
                {
                    GUIUtility.hotControl = control;
                    sceneEvent.Use();
                }
                break;
            case EventType.MouseDrag:
                if (GUIUtility.hotControl == control) sceneEvent.Use();
                break;
            case EventType.MouseUp:
                if (sceneEvent.button == 0 && GUIUtility.hotControl == control)
                {
                    GUIUtility.hotControl = 0;
                    sceneEvent.Use();
                }
                break;
        }
    }

    private bool CanMove(Transform target) => target && target != source.transform &&
        target.IsChildOf(source.transform) && (target.hideFlags & HideFlags.NotEditable) == 0;

    private void Select(string path, string point)
    {
        graphName = path;
        pointId = point;
        RefreshViews();
    }

    private void RefreshViews()
    {
        Repaint();
        SceneView.RepaintAll();
    }
}
