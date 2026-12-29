using System.Collections.Generic;
using System.Linq;
using MoSimLib;
using RobotFramework.GamePieceSystem;
using UnityEngine;

namespace RobotFramework.Controllers.GamePieceSystem
{
    /// <summary>Provides the graph definitions before the path controllers are initialized.</summary>
    /// <summary>Exposes the base graphs to the Scene view. Names match the associated piece controllers.</summary>
    public interface IGamePieceGraphSource
    {
        IEnumerable<(string Name, GamePieceGraph Graph)> GetGamePieceGraphs();
    }

    /// <summary>The robot-local direction a positive curve factor bends toward.</summary>
    public enum GamePieceCurveAxis
    {
        Y = 0,
        X = 1,
        Z = 2
    }

    public readonly struct GamePieceCurve
    {
        public float Factor { get; }
        public GamePieceCurveAxis Axis { get; }

        public GamePieceCurve(float factor, GamePieceCurveAxis axis = GamePieceCurveAxis.Y)
        {
            Factor = float.IsNaN(factor) ? 0f : Mathf.Clamp(factor, -100f, 100f);
            Axis = axis is GamePieceCurveAxis.X or GamePieceCurveAxis.Z ? axis : GamePieceCurveAxis.Y;
        }
    }

    public class GamePieceGraph
    {
        /// Defines the physical waypoint graph a game piece travels through on a robot.
        /// 
        /// USAGE — call these in your robot's Init() to describe how pieces move:
        /// 
        ///     graph.AddNode(intake,       isIntake: true)
        ///          .AddNode(splinePoint)
        ///          .AddNode(shooterStow)
        ///          .AddNode(ampStow)
        ///          .AddEdge(intake,       splinePoint)
        ///          .AddEdge(splinePoint,  shooterStow)
        ///          .AddEdge(splinePoint,  ampStow);
        /// 
        /// All edges are bidirectional — pieces can move forward and backward.
        /// The robot piece controller assigns non-overlapping positions at each destination.
        /// </summary>
        /// 
        private readonly Dictionary<GamePieceState, Node> _nodes = new();

        public GamePieceGraph AddNode(GamePieceState state, bool isPreload = false)
        {
            var version = MoSim.ActiveVersion;
            return AddNodeV1(state, isPreload);
        }

        private GamePieceGraph AddNodeV1(GamePieceState state, bool isPreload = false)
        {
            if (_nodes.ContainsKey(state))
            {
                return this;
            }

            _nodes[state] = new Node { State = state, isPreload = isPreload };
            return this;
        }

        public GamePieceGraph AddNodes(params GamePieceState[] nodes)
        {
            var version = MoSim.ActiveVersion;
            return AddNodesV1(nodes);
        }

        private GamePieceGraph AddNodesV1(params GamePieceState[] nodes)
        {
            foreach (var node in nodes)
            {
                _nodes[node] = new Node { State = node, isPreload = false };
            }

            return this;
        }

        public GamePieceGraph AddNodes(params (GamePieceState, bool isPreload)[] nodes)
        {
            var version = MoSim.ActiveVersion;
            return AddNodesV1(nodes);
        }

        private GamePieceGraph AddNodesV1(params (GamePieceState, bool isPreload)[] nodes)
        {
            foreach (var node in nodes)
            {
                var piece = node.Item1;
                var isPreload = node.Item2;

                _nodes[piece] = new Node { State = piece, isPreload = isPreload };
            }

            return this;
        }

        public GamePieceGraph AddEdge(GamePieceState a, GamePieceState b) => AddEdge(a, b, 0f);

        public GamePieceGraph AddEdge(GamePieceState a, GamePieceState b, float curveFactor) =>
            AddEdge(a, b, curveFactor, GamePieceCurveAxis.Y);

        /// <summary>
        /// Adds a bidirectional connection. A factor of 0 is straight, and ±100 yields a semicircle
        /// with the waypoints as its diameter. The sign controls the bend direction along the local axis.
        /// </summary>
        public GamePieceGraph AddEdge(GamePieceState a, GamePieceState b, float curveFactor, GamePieceCurveAxis curveAxis) =>
            AddEdge(a, b, new GamePieceCurve(curveFactor, curveAxis));

        internal GamePieceGraph AddEdge(GamePieceState a, GamePieceState b, GamePieceCurve curve)
        {
            var version = MoSim.ActiveVersion;
            return AddEdgeV1(a, b, curve);
        }

        private GamePieceGraph AddEdgeV1(GamePieceState a, GamePieceState b, GamePieceCurve curve)
        {
            if (!Validate(a, nameof(a)) || !Validate(b, nameof(b))) return this;

            Node nodeA = _nodes[a];
            Node nodeB = _nodes[b];

            if (!nodeA.Neighbors.Contains(nodeB)) nodeA.Neighbors.Add(nodeB);
            if (!nodeB.Neighbors.Contains(nodeA)) nodeB.Neighbors.Add(nodeA);
            nodeA.Curves[nodeB] = curve;
            nodeB.Curves[nodeA] = curve;

            return this;
        }

        public MoSimResult<GamePieceState[]> GetStates()
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<GamePieceState[]>.Success(GetStatesV1());
        }

        private GamePieceState[] GetStatesV1()
        {
            return _nodes.Keys.ToArray();
        }

        public IEnumerable<(GamePieceState State, bool IsPreload)> EnumerateNodes()
        {
            foreach (var node in _nodes.Values)
                yield return (node.State, node.isPreload);
        }

        public IEnumerable<(GamePieceState First, GamePieceState Second)> EnumerateEdges()
        {
            var visited = new HashSet<Node>();
            foreach (var node in _nodes.Values)
            {
                visited.Add(node);
                foreach (var neighbor in node.Neighbors)
                {
                    if (!visited.Contains(neighbor)) yield return (node.State, neighbor.State);
                }
            }
        }

        public float GetCurveFactor(GamePieceState a, GamePieceState b) => GetCurve(a, b).Factor;

        public GamePieceCurve GetCurve(GamePieceState a, GamePieceState b) =>
            a != null && b != null && _nodes.TryGetValue(a, out var first) &&
            _nodes.TryGetValue(b, out var second) && first.Curves.TryGetValue(second, out var curve)
                ? curve : default;

        /// <summary>A circular connection sampled at a fraction of its arc length.</summary>
        public readonly struct ConnectionArc
        {
            private readonly Vector3 start;
            private readonly Vector3 end;
            private readonly Vector3 bow;
            private readonly float chordLength;
            private readonly float sinHalfAngle;
            private readonly float halfAngle;

            public float Length { get; }

            public ConnectionArc(Vector3 start, Vector3 end, Quaternion robotRotation, float curveFactor)
                : this(start, end, robotRotation, new GamePieceCurve(curveFactor)) { }

            public ConnectionArc(Vector3 start, Vector3 end, Quaternion robotRotation, GamePieceCurve curve)
            {
                this.start = start;
                this.end = end;
                var chord = end - start;
                chordLength = chord.magnitude;
                sinHalfAngle = Mathf.Abs(curve.Factor) / 100f;
                halfAngle = Mathf.Asin(sinHalfAngle);
                bow = Vector3.zero;
                Length = chordLength;
                if (sinHalfAngle <= 0f || chordLength <= 0f) return;

                var chordAxis = chord / chordLength;
                var localAxis = curve.Axis switch
                {
                    GamePieceCurveAxis.X => Vector3.right,
                    GamePieceCurveAxis.Z => Vector3.forward,
                    _ => Vector3.up
                };
                var projectedAxis = Vector3.ProjectOnPlane(robotRotation * localAxis, chordAxis);
                if (projectedAxis.sqrMagnitude < 0.000001f)
                {
                    var fallback = curve.Axis == GamePieceCurveAxis.Z ? Vector3.up : Vector3.forward;
                    projectedAxis = Vector3.ProjectOnPlane(robotRotation * fallback, chordAxis);
                }
                bow = projectedAxis.normalized * Mathf.Sign(curve.Factor);
                Length = chordLength * (halfAngle / sinHalfAngle);
            }

            public Vector3 Evaluate(float fraction)
            {
                if (fraction <= 0f) return start;
                if (fraction >= 1f) return end;
                if (sinHalfAngle <= 0f || chordLength <= 0f) return Vector3.Lerp(start, end, fraction);

                float angle = halfAngle * (2f * fraction - 1f);
                float along = 0.5f + 0.5f * (Mathf.Sin(angle) / sinHalfAngle);
                // The sine product avoids subtracting two nearly equal cosines on shallow arcs.
                float rise = chordLength * (Mathf.Sin(halfAngle * fraction) / sinHalfAngle) *
                             Mathf.Sin(halfAngle * (1f - fraction));
                return Vector3.LerpUnclamped(start, end, along) + bow * rise;
            }
        }

        public MoSimResult<List<GamePieceState>> FindPath(GamePieceState from, GamePieceState to)
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<List<GamePieceState>>.Success(FindPathV1(from, to));
        }

        private List<GamePieceState> FindPathV1(GamePieceState from, GamePieceState to)
        {
            if (!Validate(from, nameof(from)) || !Validate(to, nameof(to))) return null;
            if (from == to) return new List<GamePieceState> { from };

            // Standard BFS
            var visited = new HashSet<Node>();
            var queue = new Queue<Node>();
            var cameFrom = new Dictionary<Node, Node>();

            Node start = _nodes[from];
            Node goal = _nodes[to];

            queue.Enqueue(start);
            visited.Add(start);

            while (queue.Count > 0)
            {
                Node current = queue.Dequeue();

                if (current == goal)
                    return ReconstructPath(cameFrom, start, goal);

                foreach (Node neighbor in current.Neighbors)
                {
                    if (visited.Contains(neighbor)) continue;
                    visited.Add(neighbor);
                    cameFrom[neighbor] = current;
                    queue.Enqueue(neighbor);
                }
            }

            Debug.LogError($"[NotePathGraph] No path found from '{from.name}' to '{to.name}'. " +
                           $"Check that AddEdge() connects these nodes.");
            return null;
        }

        public MoSimResult<GamePieceState> GetPreload()
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<GamePieceState>.Success(GetPreloadV1());
        }

        private GamePieceState GetPreloadV1()
        {
            foreach (var pair in _nodes)
                if (pair.Value.isPreload)
                    return pair.Key;

            Debug.LogError("[NotePathGraph] No intake node registered. " +
                           "Call AddNode(state, isIntake: true) for your intake state.");
            return null;
        }

        private List<GamePieceState> ReconstructPath(Dictionary<Node, Node> cameFrom, Node start, Node goal)
        {
            var path = new List<GamePieceState>();
            Node current = goal;

            while (current != start)
            {
                path.Add(current.State);
                current = cameFrom[current];
            }

            path.Add(start.State);
            path.Reverse();
            return path;
        }

        private bool Validate(GamePieceState state, string paramName)
        {
            if (_nodes.ContainsKey(state)) return true;
            Debug.LogError($"[NotePathGraph] '{paramName}' ('{state?.name}') is not registered. " +
                           $"Call AddNode() before AddEdge().");
            return false;
        }
    }

    public class Node
    {
        public GamePieceState State;
        public bool isPreload;
        public List<Node> Neighbors = new();
        internal readonly Dictionary<Node, GamePieceCurve> Curves = new();
    }
}
