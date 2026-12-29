using System.Collections.Generic;
using System.Linq;
using RobotFramework.Controllers.GamePieceSystem;
using RobotFramework.GamePieceSystem;
using UnityEditor;
using UnityEngine;

internal sealed class AnimationPathGraph
{
    internal sealed class Node
    {
        public string Id;
        public string Label;
        public Transform Target;
        public int StateNumber;
        public bool IsPreload;
        public GamePieceState State;
        public GamePiecePathEdits.Point Authored;

        /// <summary>The region this point honours: a Scene-authored override, else the script's own.</summary>
        public GamePieceRegion Region;

        /// <summary>True when the region came from path edits rather than the robot's own script.</summary>
        public bool RegionOverridden;
    }

    public readonly string Name;
    public readonly List<Node> Points = new();
    public readonly Dictionary<string, Node> ById = new();
    public readonly Dictionary<(string First, string Second), GamePieceCurve> BaseEdges = new();
    public readonly Dictionary<(string First, string Second), GamePieceCurve> Edges = new();
    public Quaternion RobotRotation { get; private set; }

    private AnimationPathGraph(string name) => Name = name;

    internal static GamePiecePathEdits FindEdits(MonoBehaviour source) =>
        source.GetComponents<GamePiecePathEdits>().FirstOrDefault(edits => edits.source == source);

    internal static List<AnimationPathGraph> Read(MonoBehaviour component)
    {
        var graphs = new List<AnimationPathGraph>();
        if (component is IGamePieceGraphSource graphSource)
        {
            foreach (var (name, graph) in graphSource.GetGamePieceGraphs())
            {
                if (graph == null) continue;
                var view = new AnimationPathGraph(name) { RobotRotation = component.transform.rotation };
                var ids = new Dictionary<GamePieceState, string>();
                foreach (var (id, state, isPreload) in GamePiecePathEdits.ReadNodes(graph))
                {
                    ids.Add(state, id);
                    view.Add(id, state, isPreload);
                }
                foreach (var (first, second) in graph.EnumerateEdges())
                    view.BaseEdges.Add(GamePiecePathEdits.Order(ids[first], ids[second]), graph.GetCurve(first, second));
                graphs.Add(view);
            }
        }
        else
        {
            var view = new AnimationPathGraph("Waypoints") { RobotRotation = component.transform.rotation };
            foreach (var (path, waypoint) in GamePiecePathPreview.ReadWaypoints(component))
            {
                view.Add(new Node
                {
                    Id = "field:" + path,
                    Label = waypoint.Label,
                    Target = waypoint.Target,
                    StateNumber = waypoint.StateNumber,
                    Region = waypoint.Region
                });
            }
            if (view.Points.Count > 0) graphs.Add(view);
            // Legacy controllers never apply path edits. Preview only the waypoints they actually use.
            return graphs;
        }

        var storage = FindEdits(component);
        foreach (var graph in graphs)
        {
            foreach (var edge in graph.BaseEdges) graph.Edges.Add(edge.Key, edge.Value);
            if (!storage) continue;
            var path = storage.paths.Find(candidate => candidate.name == graph.Name);
            if (path == null) continue;
            foreach (var point in path.points)
            {
                if (point.state == null || string.IsNullOrWhiteSpace(point.id) || graph.ById.ContainsKey(point.id))
                    continue;
                graph.Add(point.id, point.state, false, point);
            }
            foreach (var point in graph.Points)
            {
                if (point.Authored != null || !path.TryGetRegion(point.Id, out var region)) continue;
                point.Region = region;
                point.RegionOverridden = true;
            }
            path.ApplyConnections(graph.Edges);
            foreach (var edge in graph.Edges.Keys.ToArray())
                if (!graph.ById.ContainsKey(edge.First) || !graph.ById.ContainsKey(edge.Second)) graph.Edges.Remove(edge);
        }
        return graphs;
    }

    private void Add(string id, GamePieceState state, bool isPreload, GamePiecePathEdits.Point authored = null)
    {
        var target = state.stateTarget;
        string label = string.IsNullOrWhiteSpace(state.name) ? target ? target.name : "Animation Point" : state.name;
        Add(new Node
        {
            Id = id,
            Label = label,
            Target = target,
            StateNumber = state.stateNum,
            IsPreload = isPreload,
            State = state,
            Authored = authored,
            Region = state.allowedRegion
        });
    }

    private void Add(Node node)
    {
        ById.Add(node.Id, node);
        Points.Add(node);
    }

    /// <summary>Reads a serialized <see cref="GamePieceRegion"/> without needing the owning object.</summary>
    internal static GamePieceRegion ReadRegion(SerializedProperty region)
    {
        if (region == null) return GamePieceRegion.None;
        using var shape = region.FindPropertyRelative(nameof(GamePieceRegion.shape));
        using var center = region.FindPropertyRelative(nameof(GamePieceRegion.center));
        using var size = region.FindPropertyRelative(nameof(GamePieceRegion.size));
        using var radius = region.FindPropertyRelative(nameof(GamePieceRegion.radius));
        if (shape == null || center == null || size == null || radius == null) return GamePieceRegion.None;
        return new GamePieceRegion
        {
            shape = (GamePieceRegionShape)shape.intValue,
            center = center.vector3Value,
            size = size.vector3Value,
            radius = radius.floatValue
        };
    }
}
