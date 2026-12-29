using System;
using System.Collections.Generic;
using System.Linq;
using RobotFramework.Controllers.GamePieceSystem;
using UnityEngine;

namespace RobotFramework.GamePieceSystem
{
    /// <summary>Optional path authoring data stored alongside a preview source.</summary>
    [AddComponentMenu("")]
    public sealed class GamePiecePathEdits : MonoBehaviour
    {
        [HideInInspector] public MonoBehaviour source;
        [HideInInspector] public List<Path> paths = new();

        [Serializable]
        public sealed class Path
        {
            public string name;
            public List<string> originalNodes = new();
            public List<Point> points = new();
            [HideInInspector] public List<string> removedPointIds = new();
            public List<Connection> connections = new();

            /// <summary>Allowed regions authored in the Scene view for points the robot's script owns.</summary>
            public List<Region> regions = new();

            public bool TryGetRegion(string node, out GamePieceRegion region)
            {
                int index = regions == null ? -1 : regions.FindIndex(entry => entry.node == node);
                region = index < 0 ? GamePieceRegion.None : regions[index].region;
                return index >= 0;
            }

            public void SetRegion(string node, GamePieceRegion region)
            {
                regions ??= new List<Region>();
                regions.RemoveAll(entry => entry.node == node);
                regions.Add(new Region { node = node, region = region });
            }

            public void ClearRegion(string node) => regions?.RemoveAll(entry => entry.node == node);

            public void ApplyConnections(ISet<(string First, string Second)> edges)
            {
                foreach (var connection in connections)
                {
                    var edge = Order(connection.first, connection.second);
                    if (connection.connected) edges.Add(edge);
                    else edges.Remove(edge);
                }
            }

            public void ApplyConnections(IDictionary<(string First, string Second), float> edges) =>
                ApplyConnections(edges, connection => connection.Curve.Factor);

            public void ApplyConnections(IDictionary<(string First, string Second), GamePieceCurve> edges) =>
                ApplyConnections(edges, connection => connection.Curve);

            private void ApplyConnections<T>(IDictionary<(string First, string Second), T> edges,
                Func<Connection, T> readValue)
            {
                foreach (var connection in connections)
                {
                    var edge = Order(connection.first, connection.second);
                    if (connection.connected) edges[edge] = readValue(connection);
                    else edges.Remove(edge);
                }
            }
        }

        internal GamePieceGraph ApplyTo(GamePieceGraph original, string name, IReadOnlyList<GamePieceState> existingStates,
            out Dictionary<string, GamePieceState> addedStates)
        {
            addedStates = null;
            if (source is not IGamePieceGraphSource || !source || !isActiveAndEnabled) return original;
            var path = paths.Find(candidate => string.Equals(candidate.name, name, StringComparison.OrdinalIgnoreCase));
            if (path == null || path.points.Count == 0 && path.connections.Count == 0) return original;

            var nodes = ReadNodes(original).ToDictionary(node => node.Id);
            if (!path.originalNodes.All(nodes.ContainsKey)) return original;
            var ids = nodes.Values.ToDictionary(node => node.State, node => node.Id);
            var edges = new Dictionary<(string First, string Second), GamePieceCurve>();
            foreach (var (a, b) in original.EnumerateEdges()) edges.Add(Order(ids[a], ids[b]), original.GetCurve(a, b));

            var edited = new GamePieceGraph();
            foreach (var node in nodes.Values) edited.AddNode(node.State, node.IsPreload);
            addedStates = new Dictionary<string, GamePieceState>();
            var used = nodes.Values.Select(node => node.State).Concat(existingStates ?? Array.Empty<GamePieceState>());
            var names = new HashSet<string>(used.Where(state => state != null).Select(state => state.name?.Trim()), StringComparer.OrdinalIgnoreCase);
            var numbers = new HashSet<int>(used.Where(state => state != null).Select(state => state.stateNum));
            foreach (var point in path.points)
            {
                var state = point.state;
                if (state == null || !state.stateTarget || string.IsNullOrWhiteSpace(point.id) ||
                    string.IsNullOrWhiteSpace(state.name) || names.Contains(state.name.Trim()) ||
                    numbers.Contains(state.stateNum) || !nodes.TryAdd(point.id, (point.id, state, false))) continue;
                names.Add(state.name.Trim());
                numbers.Add(state.stateNum);
                edited.AddNode(state);
                addedStates.Add(point.id, state);
            }

            path.ApplyConnections(edges);
            foreach (var edge in edges)
            {
                if (nodes.TryGetValue(edge.Key.First, out var first) && nodes.TryGetValue(edge.Key.Second, out var second))
                    edited.AddEdge(first.State, second.State, edge.Value);
            }
            return edited;
        }

        /// <summary>
        /// The Scene-authored regions for a path, keyed the way the controller looks states up. Only
        /// points the robot's own script declares need an override; points added here carry their
        /// region on their own state.
        /// </summary>
        internal Dictionary<string, GamePieceRegion> ReadRegions(GamePieceGraph original, string name)
        {
            if (source is not IGamePieceGraphSource || !source || !isActiveAndEnabled || original == null) return null;
            var path = paths.Find(candidate => string.Equals(candidate.name, name, StringComparison.OrdinalIgnoreCase));
            if (path == null || path.regions == null || path.regions.Count == 0) return null;

            var regions = new Dictionary<string, GamePieceRegion>();
            foreach (var (id, state, _) in ReadNodes(original))
            {
                if (state == null || string.IsNullOrWhiteSpace(state.name)) continue;
                if (path.TryGetRegion(id, out var region)) regions[state.name.Trim().ToLower()] = region;
            }
            return regions.Count == 0 ? null : regions;
        }

        [Serializable]
        public struct Region
        {
            public string node;
            public GamePieceRegion region;
        }

        public static (string First, string Second) Order(string first, string second) =>
            string.CompareOrdinal(first, second) <= 0 ? (first, second) : (second, first);

        [Serializable]
        public sealed class Point
        {
            public string id;
            public GamePieceState state;
        }

        [Serializable]
        public struct Connection
        {
            public string first;
            public string second;
            public bool connected;
            [Range(-100f, 100f)] public float curveFactor;
            public GamePieceCurveAxis curveAxis;

            internal GamePieceCurve Curve => new(curveFactor, curveAxis);

            public Connection(string first, string second, bool connected) : this(first, second, connected, 0f) { }

            public Connection(string first, string second, bool connected, float curveFactor)
                : this(first, second, connected, curveFactor, GamePieceCurveAxis.Y) { }

            public Connection(string first, string second, bool connected, float curveFactor, GamePieceCurveAxis curveAxis)
            {
                this.first = first;
                this.second = second;
                this.connected = connected;
                var curve = new GamePieceCurve(curveFactor, curveAxis);
                this.curveFactor = curve.Factor;
                this.curveAxis = curve.Axis;
            }
        }

        // Match named graph nodes by state identity, with a suffix for duplicate metadata.
        public static IEnumerable<(string Id, GamePieceState State, bool IsPreload)> ReadNodes(GamePieceGraph graph)
        {
            var repeats = new Dictionary<(int, string), int>();
            foreach (var (state, isPreload) in graph.EnumerateNodes())
            {
                var key = (state.stateNum, state.name ?? string.Empty);
                repeats.TryGetValue(key, out int occurrence);
                repeats[key] = occurrence + 1;
                yield return (($"{state.stateNum}:{occurrence}:{key.Item2}"), state, isPreload);
            }
        }
    }
}
