using System;
using System.Collections.Generic;
using MoSimLib;
using RobotFramework.Components;
using RobotFramework.GamePieceSystem;
using RobotFramework.Interfaces;
using UnityEngine;

namespace RobotFramework.Controllers.GamePieceSystem
{
    public class RobotPiecePathController<TPiece, TData>
        where TPiece : GamePiece<TData> where TData : IGamePieceData
    {
        private GamePieceGraph _graph;
        private GamePieceState _initialDestination;
        private readonly RobotGamePieceController<TPiece, TData>.GamePieceControllerNode _inner;
        private StateCommandRobotBase _animationPointOwner;
        private string _animationPointPath;

        /// <summary>The active graph, including Scene-authored points and connections, after SetGraph.</summary>
        public GamePieceGraph Graph => _graph;

        public RobotPiecePathController(
            GamePieceGraph graph, RobotGamePieceController<TPiece, TData>.GamePieceControllerNode inner)
        {
            _inner = inner;
            _graph = ApplyAuthoredPaths(graph);
            ResetPath();
        }
        
        public RobotPiecePathController(
            RobotGamePieceController<TPiece, TData>.GamePieceControllerNode inner)
        {
            _inner = inner;
        }

        public MoSimResult<MoSimLib.Void> SetGraph(GamePieceGraph graph)
        {
            var version = MoSim.ActiveVersion;
            SetGraphV1(graph);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void SetGraphV1(GamePieceGraph graph)
        {
            _graph = ApplyAuthoredPaths(graph);
            ResetPath();
        }
        
        public MoSimResult<MoSimLib.Void> SetGraph(GamePieceGraph graph, GamePieceState node)
        {
            var version = MoSim.ActiveVersion;
            SetGraphV1(graph, node);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void SetGraphV1(GamePieceGraph graph, GamePieceState node)
        {
            SetGraphV1(graph);
            _initialDestination = node;
        }

        private void ResetPath()
        {
            _initialDestination = null;
            _inner.IntakeState = null;
            _inner.ClearQueuedPaths();
        }

        private GamePieceGraph ApplyAuthoredPaths(GamePieceGraph graph)
        {
            if (_animationPointOwner) _animationPointOwner.SetAnimationPoints(_animationPointPath, null);
            _animationPointOwner = null;
            if (_inner == null) return graph;
            var owner = _inner.PathOwner;
            if (!owner && _inner.gamePieceController) owner = _inner.gamePieceController.gameObject;
            var name = _inner.pieceName?.Trim();
            Dictionary<string, GamePieceRegion> regions = null;
            if (graph != null && owner && owner.TryGetComponent<GamePiecePathEdits>(out _))
            {
                var pathEdits = owner.GetComponents<GamePiecePathEdits>();
                // Regions are read first: a path can carry region edits and no graph edits at all.
                foreach (var edits in pathEdits)
                {
                    var found = edits.ReadRegions(graph, name);
                    if (found == null) continue;
                    regions ??= new Dictionary<string, GamePieceRegion>();
                    foreach (var entry in found) regions[entry.Key] = entry.Value;
                }
                _inner.SetAuthoredRegions(regions);

                var originalStates = _inner.GetOriginalPathStates();
                foreach (var edits in pathEdits)
                {
                    var edited = edits.ApplyTo(graph, name, originalStates, out var states);
                    if (ReferenceEquals(edited, graph)) continue;
                    _inner.SetAuthoredPathStates(new List<GamePieceState>(states.Values));
                    if (edits.source is StateCommandRobotBase robot && !string.IsNullOrEmpty(name))
                    {
                        robot.SetAnimationPoints(name, states);
                        _animationPointOwner = robot;
                        _animationPointPath = name;
                    }
                    return edited;
                }
            }
            else _inner.SetAuthoredRegions(null);
            _inner.SetAuthoredPathStates(null);
            return graph;
        }

        /// <summary>Gets a point from the active BFS graph, including points added in Animation Edit Mode.</summary>
        /// <returns>The controller's state object, or null if the graph or named point is unavailable.</returns>
        public GamePieceState GetAnimationPoint(string name)
        {
            if (_graph == null || string.IsNullOrWhiteSpace(name)) return null;

            string requestedName = name.Trim();
            foreach (var (state, _) in _graph.EnumerateNodes())
                if (string.Equals(state.name?.Trim(), requestedName, StringComparison.OrdinalIgnoreCase))
                    return state;
            return null;
        }

        public bool TryGetPathPoint(string name, out GamePieceState point)
        {
            point = GetAnimationPoint(name);
            return point != null;
        }

        /// <summary>
        /// Command the piece to move toward this destination.
        /// Safe to call every frame — only acts on change.
        /// If called mid-hop, the new destination takes effect at the
        /// next node arrival.
        /// </summary>
        public MoSimResult<MoSimLib.Void> SendTo(GamePieceState destination)
        {
            var version = MoSim.ActiveVersion;
            SendToV1(destination);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void SendToV1(GamePieceState destination)
        {
            if (!_inner.HasPiece() || destination == null || _graph == null) return;
            _initialDestination = null;
            _inner.PathDestination = destination;
        }

        /// <summary>
        /// Returns true when the piece is sitting at the given node
        /// and is not in the middle of a hop.
        /// Use this to gate release conditions.
        /// </summary>
        public MoSimResult<bool> IsAt(GamePieceState node)
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<bool>.Success(IsAtV1(node));
        }

        private bool IsAtV1(GamePieceState node) =>
            node != null && _inner.HasPiece() && _inner.atTarget &&
            string.Equals(_inner.wasMovingTo, node.name?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            (_inner.HeldPieces[0].TargetState == null || _inner.HeldPieces[0].TargetState == _inner.wasMovingTo);

        /// <summary>
        /// Returns true when the piece has arrived at the commanded destination.
        /// </summary>
        public MoSimResult<bool> IsAtDestination()
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<bool>.Success(IsAtDestinationV1());
        }

        private bool IsAtDestinationV1() =>
            IsAtV1(_inner.PathDestination ?? _initialDestination);

        /// <summary>
        /// Passthrough — the underlying controller still owns intake logic.
        /// </summary>
        public MoSimResult<bool> HasPiece()
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<bool>.Success(HasPieceV1());
        }

        private bool HasPieceV1() => _inner.HasPiece();

        /// <summary>
        /// Release the piece with force in the holding target's local axes.
        /// Safe to call every frame — the underlying controller guards this.
        /// </summary>
        public MoSimResult<MoSimLib.Void> Release(Vector3 force) => Release(force, false);

        /// <summary>Optionally adds the holding body's velocity at the piece's position.</summary>
        public MoSimResult<MoSimLib.Void> Release(Vector3 force, bool inheritParentVelocity = false)
        {
            var version = MoSim.ActiveVersion;
            ReleaseV1(force, inheritParentVelocity);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void ReleaseV1(Vector3 force, bool inheritParentVelocity)
        {
            _inner.ReleaseGamePieceWithForce(force, inheritParentVelocity: inheritParentVelocity);
        }

        /// <summary>
        /// Request intake from a given intake source
        /// Safe to call every frame.
        /// </summary>
        public MoSimResult<MoSimLib.Void> RequestIntake(GamePieceIntake<TPiece, TData> intake, bool request)
        {
            var version = MoSim.ActiveVersion;
            RequestIntakeV1(intake, request);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void RequestIntakeV1(GamePieceIntake<TPiece, TData> intake, bool request)
        {
            _inner.RequestIntake(intake, request);

        }

        public MoSimResult<MoSimLib.Void> RequestIntakeFromSmoothHandoff(GamePieceIntake<TPiece, TData> intake, GamePieceState intakeTarget,
            bool request)
        {
            var version = MoSim.ActiveVersion;
            RequestIntakeFromSmoothHandoffV1(intake, intakeTarget, request);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void RequestIntakeFromSmoothHandoffV1(GamePieceIntake<TPiece, TData> intake, GamePieceState intakeTarget,
            bool request)
        {
            _inner.RequestIntake(intake, request);

            if (request)
                _inner.IntakeState = intakeTarget?.name?.Trim().ToLower();
        }

        public MoSimResult<MoSimLib.Void> Tick()
        {
            var version = MoSim.ActiveVersion;
            TickV1();
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void TickV1()
        {
            var destination = _inner.PathDestination;
            if (_graph == null || destination == null || !_inner.HasPiece()) return;

            foreach (var held in _inner.HeldPieces)
            {
                // Finish the current hop before rebuilding the route from its arrival state.
                if (!held.AtTarget) continue;

                if (held.RequestedDestination != destination)
                {
                    GamePieceState current = null;
                    foreach (var node in _graph.EnumerateNodes())
                    {
                        if (!string.Equals(node.State.name?.Trim(), held.StateName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        current = node.State;
                        break;
                    }

                    held.RequestedDestination = destination;
                    held.TargetState = held.StateName;
                    held.Path = null;
                    held.Curve = default;
                    held.UseSpeedProfile = false;
                    if (current == null || current == destination) continue;

                    List<GamePieceState> path = _graph.FindPath(current, destination);
                    if (path == null) continue;
                    held.Path = new Queue<(GamePieceState, GamePieceCurve)>();
                    for (int i = 1; i < path.Count; i++)
                    {
                        var target = path[i];
                        held.Path.Enqueue((target, _graph.GetCurve(path[i - 1], target)));
                        held.UseSpeedProfile |= target.maxAcceleration > 0f ||
                                                (i == path.Count - 1 && target.deceleration > 0f);
                    }
                }

                held.TryAdvancePath();
            }
        }
    }
}
