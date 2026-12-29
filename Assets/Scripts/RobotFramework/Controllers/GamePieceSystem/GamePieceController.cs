// GamePieceController.cs - State holder with minimal logic
using System;
using System.Collections;
using System.Collections.Generic;
using MoSimLib;
using RobotFramework.GamePieceSystem;
using RobotFramework.Interfaces;
using UnityEngine;

namespace RobotFramework.Controllers.GamePieceSystem
{
    public abstract class GamePieceController<TPiece, TData> : MonoBehaviour
        where TPiece : GamePiece<TData>
        where TData : IGamePieceData
    {
        [SerializeField] protected TData gamePieceData;
        protected TPiece gamePiece;

        public TPiece GamePiece => gamePiece;
        public string PieceName => gamePieceData.Name;
        public bool IsScored { get; set; } = false;

        // State
        public Vector3 Distance { get; private set; }
        public float DistanceMagnitude { get; private set; }

        private float _startingMass;
        private float _startingDrag;
        private float _startingAngularDrag;
        private bool _moving;
        private bool _isControlled;

        // Where in the holding target the piece came to rest. Zero for a point with no allowed
        // region, which is the exact target and the behaviour every existing mod has.
        private Vector3 _holdOffset;
        private Transform _animationFrame;
        private Transform _poseParent;
        private Pose _localPose;
        private RobotBase _ignoredRobot;
        private Collider[] _ignoredRobotColliders = Array.Empty<Collider>();

        private Transform _gamePieceWorld;
        private Collider[] _colliders;
        private Transform _colliderParent;
        private Vector3 _startPosition;
        private Quaternion _startRotation;

        internal float ClearanceRadius { get; private set; }
        internal int PossessionVersion { get; private set; }

        // Physics writes a child Rigidbody's world pose back after its parent moves. Keep the
        // last accepted pose in the actual parent (the mechanism or the shared robot frame).
        internal Vector3 AnimationPosition =>
            _poseParent ? _poseParent.TransformPoint(_localPose.position) : transform.position;

        private void CaptureLocalPose()
        {
            _poseParent = transform.parent;
            transform.GetLocalPositionAndRotation(out _localPose.position, out _localPose.rotation);
        }

        private void RestoreLocalPose()
        {
            if (_poseParent) transform.SetLocalPositionAndRotation(_localPose.position, _localPose.rotation);
        }

        internal void SetPreloadOffset(Vector3 offset)
        {
            _holdOffset = offset;
            CaptureLocalPose();
        }

        private void Awake()
        {
            gamePiece = Activator.CreateInstance<TPiece>();
            gamePiece.Initialize(gamePieceData, gameObject);
        }

        protected void Start()
        {
            _moving = false;
            _isControlled = false;
            _colliderParent = Utils.FindChild("Colliders", gameObject).transform;
            _startPosition = _colliderParent.localPosition;
            _startRotation = _colliderParent.localRotation;
            _colliders = new Collider[_colliderParent.transform.childCount];
            
            for (var i = 0; i < _colliderParent.transform.childCount; i++)
            {
                var collider = _colliderParent.GetChild(i).GetComponent<Collider>();
                _colliders[i] = collider;
                if (!collider || collider.isTrigger) continue;
                ClearanceRadius = Mathf.Max(ClearanceRadius, GetReach(collider, transform.position));
            }

            if (!GamePiece.rigidbody)
            {
                GamePiece.rigidbody = gameObject.GetComponent<Rigidbody>();
                _startingMass = GamePiece.rigidbody.mass;
                _startingDrag = GamePiece.rigidbody.drag;
                _startingAngularDrag = GamePiece.rigidbody.angularDrag;
            }

            if (GamePiece.rigidbody)
            {
                GamePiece.rigidbody.automaticInertiaTensor = false;
                GamePiece.rigidbody.inertiaTensor = new Vector3(0.01f, 0.01f, 0f);
                GamePiece.rigidbody.inertiaTensorRotation = Quaternion.identity;
                GamePiece.rigidbody.ResetInertiaTensor();
            }
            else
            {
                Debug.LogError("GamePieceController: Rigidbody is null on " + gameObject.name);
            }
        }

        // Distance from the origin to the farthest point of a collider. Exact for spheres and boxes at any rotation.
        private static float GetReach(Collider collider, Vector3 origin)
        {
            var bounds = collider.bounds;
            var offset = bounds.center - origin;
            if (collider is SphereCollider) return offset.magnitude + bounds.extents.x;

            var extents = bounds.extents;
            if (collider is BoxCollider box)
            {
                offset = Quaternion.Inverse(box.transform.rotation) * offset;
                extents = Abs(Vector3.Scale(box.size, box.transform.lossyScale)) * 0.5f;
            }
            return (Abs(offset) + extents).magnitude;

            static Vector3 Abs(Vector3 v) => new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        }

        private void LateUpdate()
        {
            if (!_gamePieceWorld)
            {
                _gamePieceWorld = GameObject.FindGameObjectWithTag("GamePieceWorld").transform;
            }

            if (!GamePiece.rigidbody)
            {
                GamePiece.rigidbody = gameObject.GetComponent<Rigidbody>();
                _startingMass = GamePiece.rigidbody.mass;
                _startingDrag = GamePiece.rigidbody.drag;
                _startingAngularDrag = GamePiece.rigidbody.angularDrag;
            }

            if (!GamePiece.transform)
                GamePiece.transform = gameObject.transform;

            if (!GamePiece.owner)
                GamePiece.owner = transform.parent.gameObject;

            if (!GamePiece.gameObject)
                GamePiece.gameObject = gameObject;

            // Render against the parent's final pose, even while moving between waypoints.
            RestoreLocalPose();
            if (GamePiece.owner.layer == LayerMask.NameToLayer("Robot") && !_moving)
            {
                Controlled();
            }
        }

        private void OnDestroy()
        {
            PieceController.ClearState(gameObject.GetInstanceID());
        }

        /// <summary>
        /// Undoes everything a robot did to this piece while carrying it, so it can be parked and
        /// handed out again instead of destroyed. Mirrors <see cref="UseRobot"/> - a piece that is
        /// released normally goes through that, and a pooled one has to end up in the same state -
        /// plus the collider child, which is reparented onto the robot while carried.
        /// Returns false if the piece can no longer be reused, which the pool answers by replacing it.
        /// </summary>
        public bool ReturnToPool()
        {
            PossessionVersion++;
            _poseParent = null;
            _animationFrame = null;
            StopAllCoroutines();

            // _colliders is only assigned in Start, so a null one means this piece has never been
            // used and needs no undoing. A non-null one with no collider child left means the child
            // was destroyed along with the robot carrying it, and the piece is unusable for good.
            var used = _colliders != null;
            if (used && !_colliderParent) return false;

            var body = GamePiece != null && GamePiece.rigidbody ? GamePiece.rigidbody : GetComponent<Rigidbody>();

            // Only a piece that was being carried has any of this to undo. IgnoreRobot is the sole
            // thing that moves the collider child onto the robot and rewrites the layer filters on
            // every one of them, and UseRobot has already put it all back for anything released
            // normally - so undoing it on every pooled piece meant thousands of PhysX filter writes
            // and an inertia recompute per restart, on pieces that were already correct.
            // The parent check covers the frame between Move parenting the colliders onto a robot and
            // LateUpdate noticing, where the flag has not caught up yet.
            if (used && (_isControlled || _colliderParent.parent != transform))
            {
                _colliderParent.parent = transform;
                _colliderParent.localPosition = _startPosition;
                _colliderParent.localRotation = _startRotation;

                var noExclusions = LayerMask.GetMask();

                for (var i = 0; i < _colliders.Length; i++)
                {
                    if (_colliders[i])
                    {
                        _colliders[i].excludeLayers = noExclusions;
                    }
                }

                if (body)
                {
                    body.excludeLayers = noExclusions;
                    body.automaticCenterOfMass = true;
                    body.automaticInertiaTensor = false;
                    body.inertiaTensor = new Vector3(0.01f, 0.01f, 0f);
                    body.inertiaTensorRotation = Quaternion.identity;
                    body.ResetInertiaTensor();

                    body.mass = _startingMass;
                    body.drag = _startingDrag;
                    body.angularDrag = _startingAngularDrag;
                }
            }

            // Going kinematic drops the force and torque the piece has accumulated but not yet
            // integrated, which is the momentum that used to survive a restart and fling things. Only
            // a live body has any to drop, and writing these to one that is already kinematic is both
            // pointless and a logged warning per call.
            if (body && !body.isKinematic)
            {
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.isKinematic = true;
            }

            IsScored = false;
            _isControlled = false;
            _moving = false;
            _holdOffset = Vector3.zero;

            if (GamePiece != null)
            {
                GamePiece.isScored = false;
                GamePiece.owner = null;
            }

            // Normally cleared by OnDestroy, which a pooled piece never reaches.
            PieceController.ClearState(gameObject.GetInstanceID());
            return true;
        }

        public MoSimResult<int> MoveBreakable(Transform target, float intakeSpeed, float intakeForce, float maxDistance,
            float accuracy, float rotationForce, float maxRotationSpeed, bool useRotation, bool smoothHandoff,
            bool planarTolerance, Vector3 boxExtents, bool lockXAxis, bool lockYAxis, bool lockZAxis)
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<int>.Success(MoveBreakableV1(target, intakeSpeed, intakeForce, maxDistance, accuracy, rotationForce,
                maxRotationSpeed, useRotation, smoothHandoff, planarTolerance, boxExtents, lockXAxis,
                lockYAxis, lockZAxis));
        }

        internal int MoveBreakableV1(Transform target, float intakeSpeed, float intakeForce, float maxDistance,
            float accuracy, float rotationForce, float maxRotationSpeed, bool useRotation, bool smoothHandoff,
            bool planarTolerance, Vector3 boxExtents, bool lockXAxis, bool lockYAxis, bool lockZAxis, Vector3? position = null, Transform animationFrame = null)
        {
            if (!_gamePieceWorld) return 0;
            int result = PieceController.MoveToBreakableV1(
                GamePiece, target, intakeSpeed, intakeForce, maxDistance, accuracy,
                rotationForce, maxRotationSpeed, useRotation, planarTolerance, boxExtents,
                lockXAxis, lockYAxis, lockZAxis, out var distance, out var distanceMagnitude, position);

            Distance = distance;
            DistanceMagnitude = distanceMagnitude;

            if (result == 0) _moving = true;
            if (result == 1)
            {
                PossessionVersion++;
                GamePiece.owner = target.gameObject;
                _moving = smoothHandoff;
                _holdOffset = position.HasValue ? target.InverseTransformPoint(position.Value) : Vector3.zero;
                Controlled(smoothHandoff);
                HoldInAnimationFrame(animationFrame);
            }

            return result;
        }

        public MoSimResult<int> Move(Transform target, float moveSpeed, float angularSpeed, bool smoothHandoff)
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<int>.Success(MoveV1(target, moveSpeed, angularSpeed, smoothHandoff,
                GamePieceRegion.None));
        }

        /// <summary>
        /// Moves to the nearest spot <paramref name="allowedRegion"/> permits around the target. An
        /// unset region is the exact target, which is what the overload without one passes.
        /// </summary>
        public MoSimResult<int> Move(Transform target, float moveSpeed, float angularSpeed, bool smoothHandoff,
            GamePieceRegion allowedRegion)
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<int>.Success(MoveV1(target, moveSpeed, angularSpeed, smoothHandoff, allowedRegion));
        }

        private int MoveV1(Transform target, float moveSpeed, float angularSpeed, bool smoothHandoff,
            GamePieceRegion allowedRegion)
        {
            if (!_gamePieceWorld) return 0;
            _moving = true;
            _animationFrame = null;
            _poseParent = null;
            int result = PieceController.MoveTo(
                GamePiece, gamePieceData, target, moveSpeed, angularSpeed, allowedRegion, out var distance,
                out var distanceMagnitude);

            Distance = distance;
            DistanceMagnitude = distanceMagnitude;

            if (result == 1)
            {
                _moving = smoothHandoff;
                // Hold the piece where the region let it stop. Without this the per-frame snap in
                // Controlled would drag it back onto the exact point a frame later.
                _holdOffset = allowedRegion.IsSet
                    ? target.InverseTransformPoint(GamePiece.transform.position)
                    : Vector3.zero;
                SetParent(target);
                CaptureLocalPose();
            }
            return result;
        }

        // A shared rigid frame keeps adjacent pieces clear when their target mechanisms articulate.
        internal void HoldInAnimationFrame(Transform frame)
        {
            if (!_gamePieceWorld || _animationFrame == frame) return;
            RestoreLocalPose();
            var parent = frame ? frame : GamePiece.owner.transform;
            _animationFrame = frame;
            transform.SetParent(parent, true);
            _colliderParent.SetParent(parent, true);
            CaptureLocalPose();
            _holdOffset = _localPose.position;
        }

        internal bool MoveToReservedPosition(Transform target, Vector3 offset, float speed, float acceleration,
            float deceleration, float angularSpeed, bool smoothHandoff, Func<Vector3, bool> canMove,
            GamePieceGraph.ConnectionArc? arc, bool carryTime, ref float curveProgress, ref float currentSpeed,
            ref float time)
        {
            if (!_gamePieceWorld) return false;

            var goal = target.TransformPoint(offset);
            var currentPosition = AnimationPosition;
            Distance = goal - currentPosition;
            DistanceMagnitude = Distance.magnitude;
            float remaining = arc is { } path ? path.Length * (1f - curveProgress) : DistanceMagnitude;
            float duration = carryTime ? GetTravelTime(remaining, speed, acceleration, currentSpeed) : time;
            bool reachedWaypoint = carryTime && duration <= time;
            duration = Mathf.Min(time, duration);
            float nextSpeed = currentSpeed;
            float step = GetTravelDistance(remaining, speed, acceleration, deceleration, duration, ref nextSpeed);
            time -= duration;
            bool reachedBrakingEndpoint = deceleration > 0f && remaining - step <= 0.00001f;
            float progress = curveProgress;
            Vector3 position;
            bool arrived;
            if (arc is { } connection)
            {
                progress = speed == 0f || connection.Length <= 0f || reachedWaypoint || reachedBrakingEndpoint
                    ? 1f : Mathf.Clamp01(curveProgress + step / connection.Length);
                position = connection.Evaluate(progress);
                arrived = progress >= 1f;
            }
            else
            {
                position = speed == 0f || reachedWaypoint || reachedBrakingEndpoint
                    ? goal : Vector3.MoveTowards(currentPosition, goal, step);
                arrived = position == goal;
            }
            if (arrived) position = goal;
            if (!canMove(position))
            {
                currentSpeed = 0f;
                return false;
            }
            curveProgress = progress;
            currentSpeed = nextSpeed;

            var currentRotation = _poseParent ? _poseParent.rotation * _localPose.rotation : transform.rotation;
            var targetRotation = PieceController.ResolveTargetRotation(currentRotation, target.rotation, gamePieceData);
            var rotation = angularSpeed == 0f ? targetRotation :
                Quaternion.RotateTowards(currentRotation, targetRotation, angularSpeed * duration);
            if (_animationFrame && !_isControlled && GamePiece.owner) IgnoreRobot();
            transform.SetPositionAndRotation(position, rotation);
            GamePiece.rigidbody.position = position;
            GamePiece.rigidbody.rotation = rotation;
            GamePiece.rigidbody.velocity = Vector3.zero;
            GamePiece.rigidbody.angularVelocity = Vector3.zero;
            GamePiece.rigidbody.useGravity = false;
            _colliderParent.SetPositionAndRotation(transform.TransformPoint(_startPosition), rotation * _startRotation);
            _moving = !arrived || smoothHandoff;

            if (arrived)
            {
                _holdOffset = offset;
                if (_animationFrame) GamePiece.owner = target.gameObject;
                else SetParent(target);
            }
            CaptureLocalPose();
            return arrived;
        }

        // Intermediate legs use only the time needed to reach the waypoint, leaving the rest for the next leg.
        private static float GetTravelTime(float remainingMeters, float maxSpeed, float acceleration, float currentSpeed)
        {
            if (maxSpeed == 0f || remainingMeters <= 0f) return 0f;
            if (maxSpeed < 0f) return float.PositiveInfinity;

            float distance = remainingMeters / GamePieceRegion.InchesToMeters;
            float speed = Mathf.Min(currentSpeed, maxSpeed);
            if (acceleration <= 0f || speed >= maxSpeed) return distance / maxSpeed;

            float accelerationTime = (maxSpeed - speed) / acceleration;
            float accelerationDistance = (speed + maxSpeed) * 0.5f * accelerationTime;
            if (distance >= accelerationDistance)
                return accelerationTime + (distance - accelerationDistance) / maxSpeed;

            float arrivalSpeed = Mathf.Sqrt(speed * speed + 2f * acceleration * distance);
            return 2f * distance / (speed + arrivalSpeed);
        }

        private static float GetTravelDistance(float remainingMeters, float maxSpeed, float acceleration,
            float deceleration, float time, ref float currentSpeed)
        {
            if (maxSpeed == 0f || remainingMeters <= 0f) return 0f;

            float metersPerInch = GamePieceRegion.InchesToMeters;
            if (maxSpeed < 0f || (acceleration <= 0f && deceleration <= 0f))
            {
                currentSpeed = Mathf.Max(0f, maxSpeed);
                return maxSpeed * metersPerInch * time;
            }

            float remaining = remainingMeters / metersPerInch;
            float speed = Mathf.Min(currentSpeed, maxSpeed);
            float peakSpeed = maxSpeed;
            if (deceleration > 0f)
            {
                float stoppingSpeedSquared = 2f * deceleration * remaining;
                // Solve for the speed where the acceleration and braking distances meet.
                float peakSpeedSquared = acceleration > 0f
                    ? (acceleration * stoppingSpeedSquared + deceleration * speed * speed) / (acceleration + deceleration)
                    : stoppingSpeedSquared;
                peakSpeed = Mathf.Min(maxSpeed, Mathf.Sqrt(peakSpeedSquared));
            }

            if (acceleration <= 0f) speed = Mathf.Max(speed, peakSpeed);
            float accelerationTime = acceleration > 0f ? Mathf.Clamp((peakSpeed - speed) / acceleration, 0f, time) : 0f;
            float acceleratedSpeed = speed + acceleration * accelerationTime;
            float distance = (speed + acceleratedSpeed) * 0.5f * accelerationTime;
            time -= accelerationTime;
            speed = acceleratedSpeed;

            float cruiseDistance = deceleration > 0f
                ? Mathf.Max(0f, remaining - distance - speed * speed / (2f * deceleration))
                : float.PositiveInfinity;
            float cruiseTime = speed > 0f ? Mathf.Min(time, cruiseDistance / speed) : 0f;
            distance += speed * cruiseTime;
            time -= cruiseTime;

            if (deceleration > 0f)
            {
                float brakingTime = Mathf.Min(time, speed / deceleration);
                float brakedSpeed = Mathf.Max(0f, speed - deceleration * brakingTime);
                distance += (speed + brakedSpeed) * 0.5f * brakingTime;
                speed = brakedSpeed;
            }

            currentSpeed = speed;
            return distance * metersPerInch;
        }

        /// <summary>Releases with force in the holding target's local axes, independent of piece symmetry.</summary>
        public MoSimResult<MoSimLib.Void> Release(Vector3 force, ForceMode forceMode) =>
            Release(force, forceMode, false);

        /// <summary>Optionally adds the holding body's velocity at the piece's position.</summary>
        public MoSimResult<MoSimLib.Void> Release(Vector3 force, ForceMode forceMode = ForceMode.Impulse,
            bool inheritParentVelocity = false)
        {
            var version = MoSim.ActiveVersion;
            ReleaseV1(force, forceMode, inheritParentVelocity);
            return MoSimResult<MoSimLib.Void>.Success(new MoSimLib.Void());
        }

        private void EndAnimation()
        {
            // Release can happen after physics but before LateUpdate.
            RestoreLocalPose();
            _poseParent = null;
            _animationFrame = null;
        }

        private void ReleaseV1(Vector3 force, ForceMode forceMode, bool inheritParentVelocity)
        {
            if (!_gamePieceWorld) return;
            PossessionVersion++;
            EndAnimation();
            // Capture the holding frame before SetParent replaces the owner with the world.
            var worldForce = GamePiece.owner.transform.TransformDirection(force);
            var inheritedVelocity = inheritParentVelocity ? GetHoldingVelocity() : Vector3.zero;
            _holdOffset = Vector3.zero;
            UseRobot();
            var rb = Utils.FindParentObjectComponent<Rigidbody>(GamePiece.gameObject);
            SetParent(_gamePieceWorld);
            _colliderParent.parent = gameObject.transform;
            _colliderParent.localPosition = Vector3.zero + _startPosition;
            _colliderParent.localRotation = Quaternion.identity * _startRotation;
            GamePiece.rigidbody.velocity = inheritedVelocity;
            GamePiece.rigidbody.angularVelocity = Vector3.zero;
            GamePiece.rigidbody.AddForce(worldForce, forceMode);
            if (rb && forceMode != ForceMode.VelocityChange) rb.AddForceAtPosition(-worldForce, GamePiece.transform.position, forceMode);
        }

        /// <summary>Starts force in the holding target's axes, then follows the piece's rotation during release.</summary>
        public MoSimResult<IEnumerator> ContinuedRelease(Vector3 force, float time, float maxSpeed,
            ForceMode forceMode) =>
            ContinuedRelease(force, time, maxSpeed, forceMode, false);

        /// <summary>Optionally inherits holding-body velocity and measures maxSpeed relative to that initial velocity.</summary>
        public MoSimResult<IEnumerator> ContinuedRelease(Vector3 force, float time, float maxSpeed,
            ForceMode forceMode = ForceMode.Impulse, bool inheritParentVelocity = false)
        {
            var version = MoSim.ActiveVersion;
            return MoSimResult<IEnumerator>.Success(ContinuedReleaseV1(force, time, maxSpeed, forceMode, inheritParentVelocity));
        }

        private IEnumerator ContinuedReleaseV1(Vector3 force, float time, float maxSpeed, ForceMode forceMode,
            bool inheritParentVelocity)
        {
            if (!_gamePieceWorld) yield break;
            int releaseVersion = ++PossessionVersion;
            EndAnimation();
            // Cancel the initial symmetric orientation, while retaining a piece-local force after detachment.
            var localForce = transform.InverseTransformDirection(GamePiece.owner.transform.TransformDirection(force));
            var inheritedVelocity = inheritParentVelocity ? GetHoldingVelocity() : Vector3.zero;
            _holdOffset = Vector3.zero;
            UseRobot();
            SetParent(_gamePieceWorld);
            var startTime = Time.time;
            _colliderParent.parent = gameObject.transform;
            _colliderParent.localPosition = Vector3.zero + _startPosition;
            _colliderParent.localRotation = Quaternion.identity * _startRotation;
            GamePiece.rigidbody.velocity = inheritedVelocity;
            GamePiece.rigidbody.angularVelocity = Vector3.zero;
            
            while (PossessionVersion == releaseVersion && Time.time - startTime < time)
            {
                if ((GamePiece.rigidbody.velocity - inheritedVelocity).magnitude < maxSpeed)
                {
                    GamePiece.rigidbody.AddForce(transform.TransformDirection(localForce), forceMode);
                }
                yield return null;
                yield return new WaitForFixedUpdate();
            }
        }

        private Vector3 GetHoldingVelocity()
        {
            // The piece can be parented to a shared animation frame while its owner is the holding mechanism.
            var holdingBody = GamePiece.owner.GetComponentInParent<Rigidbody>();
            // IgnoreRobot moves the held body's center of mass to the mechanism pivot.
            return holdingBody ? holdingBody.GetPointVelocity(transform.position) : Vector3.zero;
        }

        private void SetParent(Transform parent)
        {
            if (!_gamePieceWorld) return;
            GamePiece.owner = parent.gameObject;
            GamePiece.transform.parent = parent;
            _colliderParent.parent = parent;
        }

        private void Controlled(bool smoothHandoff = false)
        {
            if (!_gamePieceWorld) return;
            GamePiece.transform.parent = _animationFrame ? _animationFrame : GamePiece.owner.transform;
            if (!_isControlled)
            {
                IgnoreRobot();
            }

            if (!smoothHandoff && !_animationFrame)
            {
                GamePiece.transform.rotation = PieceController.ResolveTargetRotation(
                    GamePiece.transform.rotation, GamePiece.owner.transform.rotation, gamePieceData);
                GamePiece.transform.localPosition = _holdOffset;

                // The colliders are siblings of the carried piece; retain its symmetric orientation.
                var localRotation = GamePiece.transform.localRotation;
                _colliderParent.localPosition = _holdOffset + localRotation * _startPosition;
                _colliderParent.localRotation = localRotation * _startRotation;
                GamePiece.rigidbody.rotation = GamePiece.transform.rotation;
                GamePiece.rigidbody.position = GamePiece.transform.position;
            }
            CaptureLocalPose();
            GamePiece.rigidbody.useGravity = false;
            GamePiece.rigidbody.velocity = Vector3.zero;
            GamePiece.rigidbody.angularVelocity = Vector3.zero;
        }

        private void IgnoreRobot()
        {
            var version = MoSim.ActiveVersion;
            if (version > new MoSimVersion(25, 3, 2))
            {
                IgnoreRobotV2();
                return;
            }

            IgnoreRobotV1();
        }

        private void IgnoreRobotV1()
        {
            if (!_gamePieceWorld) return;
            GamePiece.rigidbody.isKinematic = false;
            GamePiece.rigidbody.automaticInertiaTensor = false;
            GamePiece.rigidbody.inertiaTensor = Vector3.zero;
            GamePiece.rigidbody.automaticCenterOfMass = false;
            GamePiece.rigidbody.detectCollisions = false;
            GamePiece.rigidbody.centerOfMass = transform.InverseTransformPoint(GamePiece.owner.transform.parent.position);
            GamePiece.rigidbody.interpolation = RigidbodyInterpolation.None;
            GamePiece.rigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;
            
            var parent = Utils.FindParentObjectComponent<Rigidbody>(gameObject);
            parent.excludeLayers = (1 << gameObject.layer) | (1 << LayerMask.NameToLayer("Robot"));
            GamePiece.rigidbody.excludeLayers = LayerMask.GetMask("Robot");
            _colliderParent.parent = transform.parent.transform;
            
            for (var i = 0; i < _colliders.Length; i++)
            {
                _colliders[i].excludeLayers = LayerMask.GetMask("Robot");
            }

            _isControlled = true;
        }

        private void UseRobot()
        {
            var version = MoSim.ActiveVersion;
            if (version > new MoSimVersion(25, 3, 2))
            {
                UseRobotV2();
                return;
            }

            UseRobotV1();
        }

        private void UseRobotV1()
        {
            if (!_gamePieceWorld) return;
            Utils.FindParentObjectComponent<Rigidbody>(gameObject).excludeLayers = LayerMask.GetMask("Robot");

            GamePiece.rigidbody.automaticInertiaTensor = false;
            GamePiece.rigidbody.inertiaTensor = new Vector3(0.01f, 0.01f, 0f);
            GamePiece.rigidbody.inertiaTensorRotation = Quaternion.identity;
            GamePiece.rigidbody.ResetInertiaTensor();

            GamePiece.rigidbody.automaticCenterOfMass = true;
            GamePiece.rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            GamePiece.rigidbody.collisionDetectionMode = CollisionDetectionMode.Continuous;
            GamePiece.rigidbody.isKinematic = false;
            GamePiece.rigidbody.useGravity = true;
            GamePiece.rigidbody.angularDrag = _startingAngularDrag;
            GamePiece.rigidbody.mass = _startingMass;
            GamePiece.rigidbody.drag = _startingDrag;
            GamePiece.rigidbody.excludeLayers = LayerMask.GetMask();
            GamePiece.rigidbody.detectCollisions = true;
            _colliderParent.parent = GamePiece.transform;
            _colliderParent.position = GamePiece.transform.position;
            _colliderParent.rotation = GamePiece.transform.rotation;
            
            for (var i = 0; i < _colliders.Length; i++)
            {
                _colliders[i].excludeLayers = LayerMask.GetMask();
            }

            _isControlled = false;
        }

        private void IgnoreRobotV2()
        {
            if (!_gamePieceWorld) return;

            GamePiece.rigidbody.isKinematic = false;
            GamePiece.rigidbody.automaticInertiaTensor = false;
            GamePiece.rigidbody.inertiaTensor = Vector3.zero;
            GamePiece.rigidbody.automaticCenterOfMass = false;
            // Keep the held piece Rigidbody non-colliding as in V1. Its colliders are
            // reparented to the robot while held; enabling this body changes its dynamics.
            GamePiece.rigidbody.detectCollisions = false;
            GamePiece.rigidbody.centerOfMass = transform.InverseTransformPoint(GamePiece.owner.transform.parent.position);
            GamePiece.rigidbody.interpolation = RigidbodyInterpolation.None;
            GamePiece.rigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;
            GamePiece.rigidbody.excludeLayers = LayerMask.GetMask();
            _colliderParent.parent = transform.parent.transform;

            for (var i = 0; i < _colliders.Length; i++)
            {
                _colliders[i].excludeLayers = LayerMask.GetMask();
            }

            _ignoredRobot = GamePiece.owner.GetComponentInParent<RobotBase>();
            if (_ignoredRobot != null)
            {
                SetRobotCollisionsIgnored(true);
            }

            _isControlled = true;
        }

        private void UseRobotV2()
        {
            if (!_gamePieceWorld) return;

            SetRobotCollisionsIgnored(false);
            _ignoredRobot = null;

            GamePiece.rigidbody.automaticInertiaTensor = false;
            GamePiece.rigidbody.inertiaTensor = new Vector3(0.01f, 0.01f, 0f);
            GamePiece.rigidbody.inertiaTensorRotation = Quaternion.identity;
            GamePiece.rigidbody.ResetInertiaTensor();

            GamePiece.rigidbody.automaticCenterOfMass = true;
            GamePiece.rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            GamePiece.rigidbody.collisionDetectionMode = CollisionDetectionMode.Continuous;
            GamePiece.rigidbody.isKinematic = false;
            GamePiece.rigidbody.useGravity = true;
            GamePiece.rigidbody.angularDrag = _startingAngularDrag;
            GamePiece.rigidbody.mass = _startingMass;
            GamePiece.rigidbody.drag = _startingDrag;
            GamePiece.rigidbody.excludeLayers = LayerMask.GetMask();
            GamePiece.rigidbody.detectCollisions = true;
            _colliderParent.parent = GamePiece.transform;
            _colliderParent.position = GamePiece.transform.position;
            _colliderParent.rotation = GamePiece.transform.rotation;

            for (var i = 0; i < _colliders.Length; i++)
            {
                _colliders[i].excludeLayers = LayerMask.GetMask();
            }

            _isControlled = false;
        }

        private void SetRobotCollisionsIgnored(bool ignored)
        {
            if (!ignored)
            {
                // Restore the pickup snapshot even if the robot or its exclusions changed.
                Utils.IgnoreCollisionsBetween(_colliders, _ignoredRobotColliders, false);
                _ignoredRobotColliders = Array.Empty<Collider>();
                return;
            }

            if (_ignoredRobot?.Rigidbodies == null) return;

            // While held, the collider container is a sibling of the piece's Rigidbody.
            // Use the cached colliders directly rather than asking the Rigidbody for children.
            var robotColliders = new List<Collider>();
            var exclusions = _ignoredRobot.GamePieceCollisionIgnoreExclusions;
            foreach (var robotRigidbody in _ignoredRobot.Rigidbodies)
            {
                if (robotRigidbody == null ||
                    (exclusions != null && Array.IndexOf(exclusions, robotRigidbody) >= 0)) continue;

                foreach (var collider in robotRigidbody.GetComponentsInChildren<Collider>())
                {
                    // A parent's search also finds nested rigidbodies and the held piece.
                    // Only include this body's own colliders, excluding the piece itself.
                    if (collider.attachedRigidbody == robotRigidbody &&
                        Array.IndexOf(_colliders, collider) < 0)
                    {
                        robotColliders.Add(collider);
                    }
                }
            }

            _ignoredRobotColliders = robotColliders.ToArray();
            Utils.IgnoreCollisionsBetween(_colliders, _ignoredRobotColliders);
        }
    }
}
