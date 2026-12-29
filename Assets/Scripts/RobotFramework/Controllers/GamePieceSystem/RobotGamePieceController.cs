using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MoSimLib;
using RobotFramework.Components;
using RobotFramework.GamePieceSystem;
using RobotFramework.Interfaces;
using UnityEngine;

namespace RobotFramework.Controllers.GamePieceSystem
{
    public class RobotGamePieceController<TPiece, TData> : RobotGamePieceControllerBase
        where TPiece : GamePiece<TData> where TData : IGamePieceData
    {
        [Header("Game Piece Nodes")] [SerializeField]
        protected List<GamePieceControllerNode> gamePieceNodes;
        
        private GamePieceState _preloadState;

        private RobotBase _robotBase;
        
        private Dictionary<string, GamePieceControllerNode> _nodeQuickLookup;

        // Add a new implementation before raising this boundary. Public entry points
        // deliberately remain stable and select the implementation for the caller

        private static void LogUnsupportedVersion(string apiName, MoSimVersion version)
        {
            Debug.LogError($"{apiName} does not support MoSim API version {version}.");
        }

        protected void OnEnable()
        {
            _nodeQuickLookup = new Dictionary<string, GamePieceControllerNode>();
        }

        public MoSimResult<MoSimLib.Void> SetPreload(GamePieceState state)
        {
            var version = MoSim.ActiveVersion;
            SetPreloadV1(state);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void SetPreloadV1(GamePieceState state)
        {
            _preloadState = state;
        }

        private void Start()
        {
            InitializeNodes();

            if (_preloadState != null)
            {
                InitializePreload();
            }
        }

        private void InitializeNodes()
        {
            foreach (var node in gamePieceNodes)
            {
                node.StateLookup.Clear();

                if (node.gamePieceStates != null)
                {
                    foreach (var state in node.gamePieceStates)
                    {
                        if (state == null || string.IsNullOrWhiteSpace(state.name)) continue;
                        var key = state.name.Trim().ToLower();
                        if (!node.StateLookup.ContainsKey(key))
                        {
                            node.StateLookup[key] = new GamePieceData(state);
                        }
                    }
                }

                node.currentStateNum = 0;
                node.atTarget = false;
                node.movingTo = string.Empty;
                node.wasMovingTo = string.Empty;
                node.requestIntake.Clear();
                node.gamePieceController = this;
                foreach (var intake in node.intakes)
                {
                    if (!intake) continue;
                    intake.ResolveIntakePosition = (piece, target) =>
                        ResolveIntakePosition(GetPieceByName(piece.PieceName), intake, piece, target);
                }
            }
        }

        private void InitializePreload()
        {
            if (!TryGetComponent(out _robotBase)) return;
            if (_robotBase.PreloadGamePiece == null) return;

            var prefab = _robotBase.PreloadGamePiece.GetComponent<GamePieceController<TPiece, TData>>();
            if (!prefab) return;

            var node = GetPieceByName(prefab.PieceName);
            if (node == null || !node.HasRoom) return;

            var target = _preloadState.stateTarget;
            if (!target) return;
            var preload = Instantiate(_robotBase.PreloadGamePiece,
                node.ResolveAllowedRegion(_preloadState.name, _preloadState.allowedRegion).ResolveCenter(target),
                target.rotation, target);
            var piece = preload.GetComponent<GamePieceController<TPiece, TData>>();
            piece.SetPreloadOffset(preload.transform.localPosition);
            var stateName = _preloadState.name?.Trim().ToLower();
            node.AddPiece(piece, stateName, _preloadState.stateNum, true, target);
        }

        private void FixedUpdate()
        {
            foreach (var node in gamePieceNodes)
                node.RemoveMissingPieces();

            foreach (var node in gamePieceNodes)
                ProcessNode(node);
        }

        private Transform AnimationFrame => gamePieceNodes.Any(node => node.Capacity != 1) ? transform : null;

        private (Vector3? Position, Transform Frame) ResolveIntakePosition(
            GamePieceControllerNode node, GamePieceIntake<TPiece, TData> intake,
            GamePieceController<TPiece, TData> piece, Transform target)
        {
            if (!target || node == null || !node.HasRoom) return default;
            if (gamePieceNodes.Any(other => other.HeldPieces.Any(held => held.Controller == piece))) return default;

            int pending = 0;
            foreach (var otherNode in gamePieceNodes)
            {
                foreach (var other in otherNode.intakes)
                {
                    if (!other || other == intake || !other.HasCurrentPiece) continue;
                    if (other.GamePieceController == piece) return default;
                    if (otherNode == node && other.securedGamePiece) pending++;
                }
            }
            if (node.Capacity != 0 && node.PieceCount + pending >= node.Capacity) return default;

            if (!TryReservePosition(node, piece, target, GamePieceRegion.None, out var goal))
                return default;

            return (goal, AnimationFrame);
        }

        private void ProcessNode(GamePieceControllerNode node)
        {
            foreach (var (requested, intake) in node.requestIntake)
            {
                if (!intake) continue;
                intake.pieceName = node.pieceName;
                intake.requestIntake = requested && node.HasRoom;
            }
            node.requestIntake.Clear();

            foreach (var intake in node.intakes)
            {
                if (!intake || intake.pieceName != node.pieceName) continue;
                if (!node.HasRoom)
                {
                    intake.requestIntake = false;
                    continue;
                }

                if (!intake.HasSecuredPiece) continue;
                var piece = intake.GamePieceController;
                // Two overlapping intake volumes can report the same physical piece.
                if (gamePieceNodes.Any(other => other.HeldPieces.Any(held => held.Controller == piece)))
                {
                    intake.RemovePiece();
                    continue;
                }

                var entry = node.IntakeState ?? node.movingTo;
                if (string.IsNullOrWhiteSpace(entry))
                    entry = node.gamePieceStates?.FirstOrDefault()?.name?.Trim().ToLower();

                var state = GetNodeState(node, entry);
                bool atTarget = !intake.smoothHandoff && piece.GamePiece.owner &&
                                piece.GamePiece.owner.transform == state.stateTarget;
                if (atTarget)
                {
                    var region = node.ResolveAllowedRegion(entry, state.allowedRegion);
                    if (region.IsSet) atTarget = region.Contains(state.stateTarget, piece.AnimationPosition);
                }
                node.AddPiece(piece, entry, state.stateNum, atTarget,
                    atTarget ? state.stateTarget : null);
                intake.RemovePiece();
            }

            var frame = AnimationFrame;
            foreach (var held in node.HeldPieces)
            {
                held.Controller.HoldInAnimationFrame(frame);
                UpdatePieceMovement(node, held, frame);
            }
            node.UpdatePrimary();
        }

        private void UpdatePieceMovement(GamePieceControllerNode node, GamePieceControllerNode.HeldPiece held,
            Transform frame)
        {
            float time = Time.fixedDeltaTime;
            do
            {
                MovePieceTowardsTarget(node, held, frame, ref time);
            } while (time > 0f && held.AtTarget && held.UseSpeedProfile &&
                     held.RequestedDestination == node.PathDestination && held.TryAdvancePath());
        }

        private void MovePieceTowardsTarget(GamePieceControllerNode node, GamePieceControllerNode.HeldPiece held,
            Transform frame, ref float time)
        {
            var commanded = node.PathDestination == null ? node.movingTo : held.TargetState;
            var next = held.AtTarget ? commanded : held.StateName;
            if (held.AtTarget && (string.IsNullOrEmpty(next) || held.StateName == next))
            {
                FollowHeldTarget(node, held, frame);
                return;
            }
            if (string.IsNullOrEmpty(next)) return;

            var state = GetNodeState(node, next);
            if (!state.stateTarget)
            {
                FollowHeldTarget(node, held, frame);
                return;
            }

            var piece = held.Controller;
            // A changed region can invalidate the endpoint partway through a curve. Restart at the piece.
            bool startingCurve = (held.AtTarget || !held.ReservedTarget) &&
                                 node.PathDestination != null && held.Curve.Factor != 0f;
            var startFrame = held.ReservedTarget ? held.ReservedTarget : transform;
            if (held.ReservedTarget != state.stateTarget || held.ReservedState != next)
            {
                var region = node.ResolveAllowedRegion(next, state.allowedRegion);
                if (!TryReservePosition(node, piece, state.stateTarget, region, out var goal, startingCurve))
                {
                    FollowHeldTarget(node, held, frame);
                    return;
                }

                held.ReservedState = next;
                held.ReservedTarget = state.stateTarget;
                held.ReservedOffset = state.stateTarget.InverseTransformPoint(goal);
            }

            if (startingCurve)
            {
                held.CurveStartFrame = startFrame;
                held.CurveStartOffset = startFrame.InverseTransformPoint(piece.AnimationPosition);
                held.CurveProgress = 0f;
            }

            GamePieceGraph.ConnectionArc? arc = null;
            if (held.CurveStartFrame)
            {
                var start = held.CurveStartFrame.TransformPoint(held.CurveStartOffset);
                var end = state.stateTarget.TransformPoint(held.ReservedOffset);
                var robot = node.PathOwner ? node.PathOwner.transform : transform;
                arc = new GamePieceGraph.ConnectionArc(start, end, robot.rotation, held.Curve);
            }

            held.StateName = next;
            held.StateNum = state.stateNum;
            held.TargetState = next;
            bool finalTarget = node.PathDestination == null ||
                               (held.RequestedDestination == node.PathDestination && held.Path is { Count: 0 });
            bool carryTime = !finalTarget && held.UseSpeedProfile && held.RequestedDestination == node.PathDestination;
            held.AtTarget = piece.MoveToReservedPosition(state.stateTarget, held.ReservedOffset,
                state.stateMoveSpeed, state.maxAcceleration, finalTarget ? state.deceleration : 0f,
                state.stateAngularSpeed, state.smoothHandoff, position => CanMovePiece(node, piece, position),
                arc, carryTime, ref held.CurveProgress, ref held.MoveSpeed, ref time);
            held.PositionReached = held.AtTarget;
            if (held.AtTarget)
            {
                held.CurveStartFrame = null;
                held.Curve = default;
                if (finalTarget) held.MoveSpeed = 0f;
            }
        }

        private void FollowHeldTarget(GamePieceControllerNode node, GamePieceControllerNode.HeldPiece held,
            Transform frame)
        {
            if (!held.AtTarget || !held.ReservedTarget) return;
            held.MoveSpeed = 0f;
            if (!frame)
            {
                held.PositionReached = true;
                return;
            }
            var piece = held.Controller;
            float time = Time.fixedDeltaTime;
            held.PositionReached = piece.MoveToReservedPosition(held.ReservedTarget, held.ReservedOffset, 0f, 0f, 0f,
                0f, false, position => CanMovePiece(node, piece, position), null, false,
                ref held.CurveProgress, ref held.MoveSpeed, ref time);
        }

        // Pieces only make room for others in their own node. Each node follows its own authored path,
        // so a coral can pass close to a held algae.
        private bool TryReservePosition(GamePieceControllerNode node, GamePieceController<TPiece, TData> piece,
            Transform target, GamePieceRegion region, out Vector3 goal, bool curved = false)
        {
            var center = region.ResolveCenter(target);
            goal = region.Clamp(target, piece.AnimationPosition);
            if (CanPlaceAt(goal)) return true;
            if (node.Capacity == 1 && !region.IsSet) return false;

            var spacing = 2f * piece.ClearanceRadius + PieceClearance;
            var placements = node.HeldPieces.Count + node.intakes.Count;
            // Start at the target and expand through its local axes and diagonals.
            for (int ring = 0; ring <= placements + 1; ring++)
            {
                foreach (var direction in PlacementDirections)
                {
                    if (ring == 0 && direction != Vector3.right) continue;

                    goal = center + target.rotation * direction * (ring * spacing);
                    if (region.IsSet) goal = region.Clamp(target, goal);
                    if (CanPlaceAt(goal)) return true;
                }
            }

            return false;

            bool CanPlaceAt(Vector3 position) =>
                CanReserve(node, piece, position) &&
                CanMovePiece(node, piece, position, requireClearEndpoint: true, checkSweep: !curved);
        }

        private const float PieceClearance = 0.001f;
        private static readonly Vector3[] PlacementDirections =
        {
            Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back,
            new(1, 1, 0), new(1, -1, 0), new(-1, 1, 0), new(-1, -1, 0),
            new(1, 0, 1), new(1, 0, -1), new(-1, 0, 1), new(-1, 0, -1),
            new(0, 1, 1), new(0, 1, -1), new(0, -1, 1), new(0, -1, -1)
        };

        private static bool CanReserve(GamePieceControllerNode node, GamePieceController<TPiece, TData> piece,
            Vector3 position)
        {
            foreach (var other in node.HeldPieces)
            {
                if (!other.Controller || other.Controller == piece || !other.ReservedTarget) continue;
                if (OverlapsReservation(other.Controller, other.ReservedTarget, other.ReservedOffset)) return false;
            }
            foreach (var intake in node.intakes)
            {
                if (!intake || !intake.HasCurrentPiece ||
                    intake.GamePieceController == piece || !intake.ReservedTarget) continue;
                if (OverlapsReservation(intake.GamePieceController, intake.ReservedTarget, intake.ReservedOffset))
                    return false;
            }

            bool OverlapsReservation(GamePieceController<TPiece, TData> other, Transform target, Vector3 offset)
            {
                var clearance = piece.ClearanceRadius + other.ClearanceRadius + PieceClearance;
                return (position - target.TransformPoint(offset)).sqrMagnitude < clearance * clearance;
            }

            return true;
        }

        private static bool CanMovePiece(GamePieceControllerNode node, GamePieceController<TPiece, TData> piece,
            Vector3 position, bool requireClearEndpoint = false, bool checkSweep = true)
        {
            var start = piece.AnimationPosition;
            var movement = position - start;
            var lengthSquared = movement.sqrMagnitude;
            foreach (var other in node.HeldPieces)
            {
                if (!other.Controller || other.Controller == piece) continue;
                if (Intersects(other.Controller)) return false;
            }
            foreach (var intake in node.intakes)
            {
                if (!intake || !intake.HasCurrentPiece || intake.GamePieceController == piece) continue;
                if (Intersects(intake.GamePieceController)) return false;
            }

            bool Intersects(GamePieceController<TPiece, TData> other)
            {
                var offset = other.AnimationPosition - start;
                var clearance = piece.ClearanceRadius + other.ClearanceRadius + PieceClearance;
                if (requireClearEndpoint && (offset - movement).sqrMagnitude < clearance * clearance) return true;
                if (!checkSweep) return false;
                var approach = Vector3.Dot(offset, movement);
                // Existing physical contact can separate. Block steps that move any closer.
                if (offset.sqrMagnitude < clearance * clearance && lengthSquared > 0 && approach <= 0) return false;

                var fraction = lengthSquared > 0 ? Mathf.Clamp01(approach / lengthSquared) : 0f;
                return (offset - movement * fraction).sqrMagnitude < clearance * clearance;
            }

            return true;
        }

        private GamePieceData GetNodeState(GamePieceControllerNode controllerNode, string targetStateName)
        {
            if (string.IsNullOrWhiteSpace(targetStateName))
            {
                return new GamePieceData(0, null, 0, 0, false);
            }

            targetStateName = targetStateName.Trim().ToLower();
            if (!controllerNode.StateLookup.TryGetValue(targetStateName, out var gamePieceData))
            {
                Debug.LogError($"State '{targetStateName}' not found in node '{controllerNode.pieceName}'.");
                return new GamePieceData(0, null, 0, 0, false);
            }

            return gamePieceData;
        }

        public override MoSimResult<MoSimLib.Void> RunCoroutine(IEnumerator coroutine)
        {
            var version = MoSim.ActiveVersion;

            RunCoroutineV1(coroutine);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        public MoSimResult<MoSimLib.Void> RunCoroutine(MoSimResult<IEnumerator> coroutine)
        {
            var version = MoSim.ActiveVersion;

            RunCoroutineV1(coroutine.Value);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void RunCoroutineV1(IEnumerator coroutine)
        {
            StartCoroutine(coroutine);
        }
        
        /// <summary>
        /// Returns the Node to interact with a specific Piece
        /// </summary>
        /// <param name="nodeName"></param>
        /// <returns></returns>
        public GamePieceControllerNode GetPieceByName(string nodeName)
        {
            var version = MoSim.ActiveVersion;

            return GetPieceByNameV1(nodeName);
        }

        private GamePieceControllerNode GetPieceByNameV1(string nodeName)
        {
            if (string.IsNullOrWhiteSpace(nodeName))
            {
                return null;
            }
            
            var found = _nodeQuickLookup.TryGetValue(nodeName, out var node);
            
            if (found) return node;
            
            node = gamePieceNodes.FirstOrDefault(checkNode => string.Equals(checkNode.pieceName?.Trim().ToLower(), nodeName.Trim().ToLower(), StringComparison.OrdinalIgnoreCase));
            if (node == null) return null;
            node.PathOwner = gameObject;
            _nodeQuickLookup.Add(nodeName, node);

            return node;
        }

        [Serializable]
        public class GamePieceControllerNode
        {
            [Tooltip("Name of the game piece node (e.g. Coral, Algae, etc.)")]
            public string pieceName;

            [Tooltip("List of intakes associated with this node")]
            public List<GamePieceIntake<TPiece, TData>> intakes = new();

            [Tooltip("Ordered list of states for this game piece node")]
            public GamePieceState[] gamePieceStates;

            [Header("Runtime Variables (Read-Only)")]
            public GamePieceController<TPiece, TData> controller;

            public int currentStateNum;
            public bool atTarget;
            public string movingTo = "";
            public string wasMovingTo = "";

            [NonSerialized] public Dictionary<string, GamePieceData> StateLookup = new();

            [HideInInspector] public RobotGamePieceController<TPiece, TData> gamePieceController;

            public List<(bool, GamePieceIntake<TPiece, TData>)> requestIntake = new();

            internal sealed class HeldPiece
            {
                internal GamePieceController<TPiece, TData> Controller;
                internal string StateName;
                internal int StateNum;
                internal int PossessionVersion;
                internal bool AtTarget;
                internal bool PositionReached;
                internal string TargetState;
                internal Transform ReservedTarget;
                internal Vector3 ReservedOffset;
                internal string ReservedState;
                internal GamePieceState RequestedDestination;
                internal Queue<(GamePieceState Target, GamePieceCurve Curve)> Path;
                internal GamePieceCurve Curve;
                internal Transform CurveStartFrame;
                internal Vector3 CurveStartOffset;
                internal float CurveProgress;
                internal float MoveSpeed;
                internal bool UseSpeedProfile;

                internal bool TryAdvancePath()
                {
                    if (TargetState != StateName || Path is not { Count: > 0 }) return false;
                    var (target, curve) = Path.Dequeue();
                    TargetState = target.name.Trim().ToLower();
                    Curve = curve;
                    return true;
                }
            }

            [NonSerialized] internal readonly List<HeldPiece> HeldPieces = new();
            [NonSerialized] internal string IntakeState;
            [NonSerialized] internal GamePieceState PathDestination;

            internal void ClearQueuedPaths()
            {
                PathDestination = null;
                foreach (var piece in HeldPieces)
                {
                    piece.RequestedDestination = null;
                    piece.Path = null;
                    piece.TargetState = null;
                }
            }

            /// <summary>Maximum held pieces. Zero means the count is unlimited.</summary>
            public int Capacity { get; private set; } = 1;

            public int PieceCount => HeldPieces.Count;
            internal bool HasRoom => Capacity == 0 || PieceCount < Capacity;

            /// <summary>
            /// Sets the capacity for this robot's piece type. Existing commands report and release
            /// the oldest held piece. A zero limit accepts pieces as long as there is physical room.
            /// </summary>
            public MoSimResult<MoSimLib.Void> SetCapacity(int capacity)
            {
                if (capacity < 0 || (capacity != 0 && capacity < PieceCount))
                    throw new ArgumentOutOfRangeException(nameof(capacity));
                Capacity = capacity;
                return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
            }

            internal void AddPiece(GamePieceController<TPiece, TData> piece, string stateName, int stateNum,
                bool arrived, Transform target)
            {
                var held = new HeldPiece
                {
                    Controller = piece,
                    PossessionVersion = piece.PossessionVersion,
                    StateName = stateName,
                    StateNum = stateNum,
                    AtTarget = arrived,
                    PositionReached = arrived,
                    TargetState = stateName,
                    MoveSpeed = arrived ? 0f : piece.GamePiece.rigidbody.velocity.magnitude / GamePieceRegion.InchesToMeters
                };
                if (arrived)
                {
                    held.ReservedTarget = target;
                    if (held.ReservedTarget)
                        held.ReservedOffset = held.ReservedTarget.InverseTransformPoint(piece.AnimationPosition);
                    held.ReservedState = stateName;
                }
                HeldPieces.Add(held);
                UpdatePrimary();
            }

            internal void RemoveMissingPieces()
            {
                if (HeldPieces.RemoveAll(held => !held.Controller || !held.Controller.gameObject.activeInHierarchy ||
                                                held.Controller.PossessionVersion != held.PossessionVersion) == 0) return;
                if (HeldPieces.Count == 0) PathDestination = null;
                UpdatePrimary();
            }

            internal void UpdatePrimary()
            {
                var primary = HeldPieces.Count > 0 ? HeldPieces[0] : null;
                controller = primary?.Controller;
                atTarget = primary?.PositionReached ?? false;
                currentStateNum = primary?.StateNum ?? 0;
                wasMovingTo = primary?.StateName ?? string.Empty;
            }

            private void RemovePrimary()
            {
                HeldPieces.RemoveAt(0);
                if (HeldPieces.Count == 0) PathDestination = null;
                UpdatePrimary();
            }

            internal GameObject PathOwner { get; set; }
            private List<GamePieceState> authoredPathStates;

            // Regions authored in the Scene view, or set from script at runtime. Keyed the same way
            // as StateLookup so a region can be overridden without touching the mod's own states.
            [NonSerialized] private Dictionary<string, GamePieceRegion> allowedRegions;

            private static string GetStateKey(string stateName) =>
                string.IsNullOrWhiteSpace(stateName) ? null : stateName.Trim().ToLower();

            internal void SetAuthoredRegions(Dictionary<string, GamePieceRegion> regions)
            {
                if (allowedRegions != null)
                {
                    foreach (var key in allowedRegions.Keys)
                        if (regions == null || !regions.ContainsKey(key)) InvalidateReservations(key);
                }
                if (regions != null)
                {
                    foreach (var entry in regions)
                        if (!HasRegionOverride(entry.Key, entry.Value)) InvalidateReservations(entry.Key);
                }
                allowedRegions = regions == null || regions.Count == 0 ? null : regions;
            }

            private bool HasRegionOverride(string key, GamePieceRegion region) =>
                allowedRegions != null && allowedRegions.TryGetValue(key, out var current) &&
                current.shape == region.shape && current.center.Equals(region.center) &&
                current.size.Equals(region.size) && current.radius == region.radius;

            private void InvalidateReservations(string key)
            {
                foreach (var held in HeldPieces)
                {
                    if (held.ReservedState != key) continue;
                    held.ReservedState = null;
                    held.ReservedTarget = null;
                    held.PositionReached = false;
                    // Preserve an already queued departure. Otherwise re-enter the same state on the next tick.
                    if (held.TargetState == null || held.TargetState == held.StateName) held.AtTarget = false;
                }
                UpdatePrimary();
            }

            /// <summary>The region to honour for a state: a scene or runtime override, else the state's own.</summary>
            internal GamePieceRegion ResolveAllowedRegion(string stateName, GamePieceRegion authored)
            {
                var key = GetStateKey(stateName);
                if (allowedRegions != null && key != null && allowedRegions.TryGetValue(key, out var region))
                    return region;
                return authored;
            }

            /// <summary>
            /// Script-side override of a state's allowed region, for mods that want to change it while
            /// running. Overrides the Scene-authored region and the state's own until cleared. Pass
            /// <see cref="GamePieceRegion.None"/> to pin the piece back to the exact point.
            /// </summary>
            public MoSimResult<MoSimLib.Void> SetAllowedRegion(string stateName, GamePieceRegion region)
            {
                var version = MoSim.ActiveVersion;
                SetAllowedRegionV1(stateName, region);
                return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
            }

            private void SetAllowedRegionV1(string stateName, GamePieceRegion region)
            {
                var key = GetStateKey(stateName);
                if (key == null || HasRegionOverride(key, region)) return;
                allowedRegions ??= new Dictionary<string, GamePieceRegion>();
                allowedRegions[key] = region;
                InvalidateReservations(key);
            }

            /// <summary>Drops a script or Scene override so the state's own region applies again.</summary>
            public MoSimResult<MoSimLib.Void> ClearAllowedRegionOverride(string stateName)
            {
                var version = MoSim.ActiveVersion;
                ClearAllowedRegionOverrideV1(stateName);
                return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
            }

            private void ClearAllowedRegionOverrideV1(string stateName)
            {
                var key = GetStateKey(stateName);
                if (key != null && allowedRegions?.Remove(key) == true) InvalidateReservations(key);
            }

            /// <summary>The region a state currently moves to, overrides included.</summary>
            public MoSimResult<GamePieceRegion> GetAllowedRegion(string stateName)
            {
                var version = MoSim.ActiveVersion;
                return MoSimResult<GamePieceRegion>.Success(GetAllowedRegionV1(stateName));
            }

            private GamePieceRegion GetAllowedRegionV1(string stateName)
            {
                var key = GetStateKey(stateName);
                var authored = key != null && StateLookup.TryGetValue(key, out var data)
                    ? data.allowedRegion
                    : GamePieceRegion.None;
                return ResolveAllowedRegion(stateName, authored);
            }

            internal IReadOnlyList<GamePieceState> GetOriginalPathStates()
            {
                if (authoredPathStates == null || gamePieceStates == null) return gamePieceStates;
                return gamePieceStates.Where(state => !authoredPathStates.Contains(state)).ToArray();
            }

            internal void SetAuthoredPathStates(List<GamePieceState> states)
            {
                if (authoredPathStates == null && (states == null || states.Count == 0)) return;
                var original = GetOriginalPathStates() ?? Array.Empty<GamePieceState>();
                if (authoredPathStates != null)
                {
                    foreach (var state in authoredPathStates) StateLookup.Remove(state.name.Trim().ToLower());
                }
                authoredPathStates = states;
                gamePieceStates = states == null ? original.ToArray() : original.Concat(states).ToArray();
                if (states == null) return;

                foreach (var state in states)
                {
                    StateLookup.TryAdd(state.name.Trim().ToLower(), new GamePieceData(state));
                }
            }

            /// <summary>Releases with force relative to the holding target, independent of the piece's orientation.</summary>
            public MoSimResult<bool> ReleaseGamePieceWithForce(Vector3 force,
                ForceMode forceMode, bool whenAtTarget) =>
                ReleaseGamePieceWithForce(force, forceMode, whenAtTarget, false);

            /// <summary>Optionally adds the holding body's velocity to the release.</summary>
            public MoSimResult<bool> ReleaseGamePieceWithForce(Vector3 force, ForceMode forceMode = ForceMode.Impulse,
                bool whenAtTarget = true, bool inheritParentVelocity = false)
            {
                var version = MoSim.ActiveVersion;
                return MoSimResult<bool>.Success(ReleaseGamePieceWithForceV1(force, forceMode, whenAtTarget, inheritParentVelocity));
            }

            private bool ReleaseGamePieceWithForceV1(Vector3 force,
                ForceMode forceMode, bool whenAtTarget, bool inheritParentVelocity)
            {
                RemoveMissingPieces();
                if (!controller || (whenAtTarget && !atTarget)) return false;

                controller.Release(force, forceMode, inheritParentVelocity);
                RemovePrimary();
                return true;
            }

            /// <summary>Starts force in the holding target's axes, then follows the piece's rotation throughout release.</summary>
            public MoSimResult<bool> ReleaseGamePieceWithContinuedForce(Vector3 force, float time, float maxSpeed,
                bool whenAtTarget) =>
                ReleaseGamePieceWithContinuedForce(force, time, maxSpeed, whenAtTarget, false);

            /// <summary>Optionally inherits holding-body velocity and applies maxSpeed relative to that initial velocity.</summary>
            public MoSimResult<bool> ReleaseGamePieceWithContinuedForce(Vector3 force, float time, float maxSpeed,
                bool whenAtTarget = true, bool inheritParentVelocity = false)
            {
                var version = MoSim.ActiveVersion;
                return MoSimResult<bool>.Success(ReleaseGamePieceWithContinuedForceV1(force, time, maxSpeed, whenAtTarget,
                    inheritParentVelocity));
            }

            private bool ReleaseGamePieceWithContinuedForceV1(Vector3 force, float time, float maxSpeed,
                bool whenAtTarget, bool inheritParentVelocity)
            {
                RemoveMissingPieces();
                if (!controller || (whenAtTarget && !atTarget)) return false;

                gamePieceController.RunCoroutine(controller.ContinuedRelease(force, time, maxSpeed,
                    inheritParentVelocity: inheritParentVelocity));
                RemovePrimary();
                return true;
            }

            public MoSimResult<bool> HasPiece()
            {
                var version = MoSim.ActiveVersion;
                return MoSimResult<bool>.Success(HasPieceV1());
            }

            private bool HasPieceV1()
            {
                RemoveMissingPieces();
                return PieceCount > 0;
            }
            
            public GamePieceState GetCurrentState()
            {
                var version = MoSim.ActiveVersion;
                return GetCurrentStateV1();
            }

            private GamePieceState GetCurrentStateV1()
            {
                return gamePieceStates?.FirstOrDefault(state => state != null &&
                    string.Equals(GetStateKey(state.name), wasMovingTo, StringComparison.OrdinalIgnoreCase));
            }
            
            public MoSimResult<MoSimLib.Void> SetTargetState(string stateName)
            {
                var version = MoSim.ActiveVersion;
                SetTargetStateV1(stateName);
                return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
            }

            private void SetTargetStateV1(string stateName)
            {
                var key = GetStateKey(stateName);
                if (key == null)
                {
                    Debug.LogError($"SetNodeTargetState called with null or empty stateName for node '{pieceName}'.");
                    return;
                }

                if (!StateLookup.ContainsKey(key))
                {
                    Debug.LogError($"State '{stateName}' not found in node '{pieceName}'.");
                    return;
                }

                movingTo = key;
                ClearQueuedPaths();
            }

            public MoSimResult<MoSimLib.Void> SetTargetState(GamePieceState state)
            {
                var version = MoSim.ActiveVersion;
                SetTargetStateV1(state);
                return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
            }

            private void SetTargetStateV1(GamePieceState state)
            {
                if (state == null)
                {
                    Debug.LogError($"SetNodeTargetState called with null state for node '{pieceName}'.");
                    return;
                }
                SetTargetStateV1(state.name);
            }
            
            public MoSimResult<MoSimLib.Void> RequestIntake(GamePieceIntake<TPiece, TData> intakePoint, bool requestIntake = true)
            {
                var version = MoSim.ActiveVersion;
                RequestIntakeV1(intakePoint, requestIntake);
                return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
            }

            private void RequestIntakeV1(GamePieceIntake<TPiece, TData> intakePoint, bool requestIntake)
            {
                if (!intakePoint)
                {
                    throw new NullReferenceException($"GamePieceNode '{pieceName}' not found.");
                }

                this.requestIntake.Add((requestIntake, intakePoint));
            }
            
            public MoSimResult<MoSimLib.Void> MoveIntake(GamePieceIntake<TPiece, TData> intake, Transform newTarget)
            {
                var version = MoSim.ActiveVersion;
                MoveIntakeV1(intake, newTarget);
                return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
            }

            private void MoveIntakeV1(GamePieceIntake<TPiece, TData> intake, Transform newTarget)
            {
                if (!intake) return;
                
                intake.ChangeTarget(newTarget);
            }
            
            public MoSimResult<bool> IntakeHasPieces(GamePieceIntake<TPiece, TData> intake)
            {
                var version = MoSim.ActiveVersion;
                return MoSimResult<bool>.Success(IntakeHasPiecesV1(intake));
            }

            private bool IntakeHasPiecesV1(GamePieceIntake<TPiece, TData> intake) => intake && intake.hasGamePiece;
        }
    }
}
