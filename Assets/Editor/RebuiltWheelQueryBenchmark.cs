using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Games.Rebuilt.GamePieceSystem;
using Games.Rebuilt.Robots;
using MoSimLib;
using RobotFramework.Components;
using RobotFramework.Controllers.Drivetrain;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

public static class RebuiltWheelQueryBenchmark
{
    private const string ScenePath = "Assets/Scenes/Rebuilt/Rebuilt.unity";
    private const string RobotPath = "Assets/Prefabs/Games/Rebuilt/Robots/";
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int WarmupSteps = 120;
    private const int MeasuredSteps = 1200;
    private const int RouteSteps = 120;

    private static readonly Type DriveType = typeof(DriveController);
    private static readonly FieldInfo Optimized = DriveType.GetField("UseOptimizedWheelQueries",
        BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly FieldInfo Patches = DriveType.GetField("_contactPatches", Instance);
    private static readonly Type PatchType = Patches.FieldType.GetElementType();
    private static readonly FieldInfo PatchHits = PatchType.GetField("Hits");
    private static readonly FieldInfo PatchCount = PatchType.GetField("Count");
    private static readonly FieldInfo PatchFloorCount = PatchType.GetField("FloorCount");
    private static readonly FieldInfo PatchLoad = PatchType.GetField("NormalLoad");
    private static readonly Type HitType = PatchHits.FieldType.GetElementType();
    private static readonly FieldInfo HitCollider = HitType.GetField("collider");
    private static readonly FieldInfo HitBody = HitType.GetField("rigidbody");
    private static readonly FieldInfo HitPoint = HitType.GetField("point");
    private static readonly FieldInfo HitNormal = HitType.GetField("normal");
    private static readonly FieldInfo HitDepth = HitType.GetField("depth");
    private static readonly FieldInfo HitLoad = HitType.GetField("normalLoad");
    private static readonly FieldInfo HitSupport = HitType.GetField("physicalSupport");

    public static void RunCastParity()
    {
        var rebuilt = EditorSceneManager.OpenPreviewScene(ScenePath);
        var empty = EditorSceneManager.NewPreviewScene();
        try
        {
            var physics = rebuilt.GetPhysicsScene();
            if (physics.Equals(Physics.defaultPhysicsScene) || physics.Equals(empty.GetPhysicsScene()))
                throw new InvalidOperationException("Cast parity requires two distinct preview physics scenes.");

            var carpet = rebuilt.GetRootGameObjects().Single(root => root.name == "RebuiltField")
                .transform.Find("Carpet").GetComponent<BoxCollider>();
            var bounds = carpet.bounds;
            var origin = new Vector3(Mathf.Lerp(bounds.min.x, bounds.max.x, 0.25f),
                bounds.max.y + 1.2f, Mathf.Lerp(bounds.min.z, bounds.max.z, 0.40f));
            var halfExtents = new Vector3(0.06f, 0.04f, 0.08f);
            var rotation = Quaternion.Euler(0f, 24f, 0f);
            var capsuleEnd = origin + Vector3.up * 0.16f;
            const float distance = 1.5f;
            const float radius = 0.06f;
            const QueryTriggerInteraction triggers = QueryTriggerInteraction.Ignore;
            int mask = 1 << carpet.gameObject.layer;
            var query = new QueryParameters(mask, false, triggers, Physics.queriesHitBackfaces);
            using var batch = new PhysicsCastBatch();
            Physics.SyncTransforms();

            CheckDirection(Vector3.down, true);
            batch.Clear();
            CheckDirection(Vector3.up, false);
            CheckFilteredCasts(empty);
            Debug.Log("Rebuilt cast parity passed for ray, oriented box, sphere and capsule, including normals, " +
                "filtered nearest hits, scene isolation and cleared-buffer misses.");

            void CheckDirection(Vector3 direction, bool expectHits)
            {
                int ray = batch.AddRay(physics, origin, direction, distance, query);
                int box = batch.AddBox(physics, origin, halfExtents, rotation, direction, distance, query);
                int sphere = batch.AddSphere(physics, origin, radius, direction, distance, query);
                int capsule = batch.AddCapsule(physics, origin, capsuleEnd, radius, direction, distance, query);
                int otherScene = batch.AddRay(empty.GetPhysicsScene(), origin, direction, distance, query);
                batch.Schedule(1);
                batch.Complete();

                Compare(ray, "ray", physics.Raycast(origin, direction, out var rayHit, distance, mask, triggers), rayHit);
                Compare(box, "box", physics.BoxCast(origin, halfExtents, direction, out var boxHit, rotation, distance, mask, triggers), boxHit);
                Compare(sphere, "sphere", physics.SphereCast(origin, radius, direction, out var sphereHit, distance, mask, triggers), sphereHit);
                Compare(capsule, "capsule", physics.CapsuleCast(origin, capsuleEnd, radius, direction, out var capsuleHit, distance, mask, triggers), capsuleHit);
                if (batch.TryGetHit(otherScene, 0, out _))
                    throw new InvalidOperationException("A cast hit geometry from the other physics scene.");

                void Compare(int index, string shape, bool nativeHit, RaycastHit expected)
                {
                    bool batchHit = batch.TryGetHit(index, 0, out var actual);
                    if (nativeHit != expectHits || batchHit != nativeHit || (batchHit && !SameHit(actual, expected)))
                        throw new InvalidOperationException($"Rebuilt {shape} cast mismatch for direction {direction:F2}.");
                }
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(empty);
            EditorSceneManager.ClosePreviewScene(rebuilt);
        }
    }

    private static void CheckFilteredCasts(Scene scene)
    {
        var physics = scene.GetPhysicsScene();
        var near = MakeTarget("Near cast target", 1f, 0);
        var far = MakeTarget("Far cast target", 0f, 2);
        var origin = Vector3.up * 2f;
        var capsuleEnd = origin + Vector3.up * 0.16f;
        var halfExtents = new Vector3(0.07f, 0.05f, 0.06f);
        var orientation = Quaternion.Euler(0f, 24f, 0f);
        var scratch = new RaycastHit[4];
        const float distance = 3f;
        const float radius = 0.06f;
        const QueryTriggerInteraction triggers = QueryTriggerInteraction.Ignore;
        int nearMask = 1 << near.gameObject.layer;
        int farMask = 1 << far.gameObject.layer;
        int bothLayers = nearMask | farMask;
        Physics.SyncTransforms();

        CheckDirection(Vector3.down, new IgnoreCollider(near.GetInstanceID()), farMask, far);
        CheckDirection(Vector3.down * 2f, new IgnoreCollider(near.GetInstanceID()), farMask, far);
        CheckDirection(Vector3.down, default, nearMask, near);
        CheckDirection(Vector3.up, default, bothLayers, null);
        CheckDirection(Vector3.zero, default, bothLayers, null);

        BoxCollider MakeTarget(string name, float height, int layer)
        {
            var target = new GameObject(name) { layer = layer };
            SceneManager.MoveGameObjectToScene(target, scene);
            target.transform.SetPositionAndRotation(Vector3.up * height, Quaternion.Euler(0f, 0f, 12f));
            var shape = target.AddComponent<BoxCollider>();
            shape.size = new Vector3(0.9f, 0.16f, 0.9f);
            return shape;
        }

        void CheckDirection(Vector3 direction, IgnoreCollider filter, int expectedMask, Collider expectedCollider)
        {
            physics.Raycast(origin, direction, out var expectedRay, distance, expectedMask, triggers);
            physics.BoxCast(origin, halfExtents, direction, out var expectedBox, orientation, distance, expectedMask, triggers);
            physics.SphereCast(origin, radius, direction, out var expectedSphere, distance, expectedMask, triggers);
            physics.CapsuleCast(origin, capsuleEnd, radius, direction, out var expectedCapsule, distance, expectedMask, triggers);

            Compare("ray", PhysicsCast.Ray(physics, origin, direction, distance, bothLayers, triggers,
                scratch, filter, out RaycastHit ray), ray, expectedRay);
            Compare("box", PhysicsCast.Box(physics, origin, halfExtents, orientation, direction, distance, bothLayers,
                triggers, scratch, filter, out RaycastHit box), box, expectedBox);
            Compare("sphere", PhysicsCast.Sphere(physics, origin, radius, direction, distance, bothLayers, triggers,
                scratch, filter, out RaycastHit sphere), sphere, expectedSphere);
            Compare("capsule", PhysicsCast.Capsule(physics, origin, capsuleEnd, radius, direction, distance, bothLayers,
                triggers, scratch, filter, out RaycastHit capsule), capsule, expectedCapsule);

            void Compare(string shape, bool hit, RaycastHit actual, RaycastHit expected)
            {
                if (expected.collider != expectedCollider || hit != (expectedCollider != null) ||
                    (hit && !SameHit(actual, expected)))
                    throw new InvalidOperationException($"Rebuilt filtered {shape} cast mismatch for direction {direction:F2}. " +
                        $"Expected target {expectedCollider?.GetInstanceID() ?? 0}. " +
                        $"Scalar {Describe(expected)}. Filtered result hit={hit}, {Describe(actual)}.");
            }
        }
    }

    private static string Describe(RaycastHit hit) =>
        $"collider {hit.colliderInstanceID}, distance {hit.distance:F6}, point {hit.point:F6}, normal {hit.normal:F6}";

    private static bool SameHit(RaycastHit actual, RaycastHit expected) =>
        actual.colliderInstanceID == expected.colliderInstanceID &&
        Mathf.Abs(actual.distance - expected.distance) <= 0.0001f &&
        (actual.point - expected.point).sqrMagnitude <= 1e-8f &&
        (actual.normal - expected.normal).sqrMagnitude <= 1e-8f;

    private readonly struct IgnoreCollider : PhysicsCast.IHitFilter<RaycastHit>
    {
        private readonly int _colliderId;
        public IgnoreCollider(int colliderId) => _colliderId = colliderId;

        public bool TryAccept(RaycastHit hit, out RaycastHit result)
        {
            result = hit;
            return hit.colliderInstanceID != _colliderId;
        }
    }

    public static void RunMixedCastThroughput()
    {
        var scene = EditorSceneManager.OpenPreviewScene(ScenePath);
        try
        {
            var physics = scene.GetPhysicsScene();
            var bounds = scene.GetRootGameObjects().Single(root => root.name == "RebuiltField")
                .transform.Find("Carpet").GetComponent<BoxCollider>().bounds;
            Physics.SyncTransforms();
            foreach (int count in new[] { 32, 128, 512 })
                MeasureMixedCastThroughput(physics, bounds, count);
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static void MeasureMixedCastThroughput(PhysicsScene physics, Bounds carpet, int count)
    {
        const int rounds = 100;
        const int warmups = 10;
        const float distance = 8f;
        const float radius = 0.06f;
        const int mask = Physics.DefaultRaycastLayers;
        const QueryTriggerInteraction triggers = QueryTriggerInteraction.Ignore;
        var direction = new Vector3(0.15f, -1f, 0.1f).normalized;
        var halfExtents = new Vector3(0.06f, 0.04f, 0.08f);
        var rotation = Quaternion.Euler(0f, 24f, 0f);
        var capsuleAxis = Vector3.up * 0.16f;
        var query = new QueryParameters(mask, false, triggers, Physics.queriesHitBackfaces);
        var origins = new Vector3[count];
        for (int i = 0; i < count; i++)
            origins[i] = new Vector3(
                Mathf.Lerp(carpet.min.x, carpet.max.x, Mathf.Repeat(i * 0.6180339f, 1f)),
                carpet.max.y + 6f,
                Mathf.Lerp(carpet.min.z, carpet.max.z, Mathf.Repeat(i * 0.4142136f, 1f)));

        using var batch = new PhysicsCastBatch();
        long scalarTicks = 0, batchTicks = 0;
        int hits = 0;
        for (int round = -warmups; round < rounds; round++)
        {
            long direct, scheduled;
            int directHits, scheduledHits;
            if ((round & 1) == 0)
            {
                direct = Direct(out directHits);
                scheduled = Scheduled(out scheduledHits);
            }
            else
            {
                scheduled = Scheduled(out scheduledHits);
                direct = Direct(out directHits);
            }
            if (directHits != scheduledHits)
                throw new InvalidOperationException($"Rebuilt mixed cast hit counts differ at {count} casts per round.");
            hits = directHits;
            if (round < 0) continue;
            scalarTicks += direct;
            batchTicks += scheduled;
        }

        double toMilliseconds = 1000d / (Stopwatch.Frequency * (double)rounds);
        Debug.Log($"Rebuilt mixed casts, {count} per round ({hits} hits): " +
            $"synchronous {scalarTicks * toMilliseconds:F4} ms, " +
            $"batch through immediate completion {batchTicks * toMilliseconds:F4} ms.");

        long Direct(out int hitCount)
        {
            hitCount = 0;
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < origins.Length; i++)
            {
                Vector3 origin = origins[i];
                bool hit = (i & 3) switch
                {
                    0 => physics.Raycast(origin, direction, out _, distance, mask, triggers),
                    1 => physics.BoxCast(origin, halfExtents, direction, out _, rotation, distance, mask, triggers),
                    2 => physics.SphereCast(origin, radius, direction, out _, distance, mask, triggers),
                    _ => physics.CapsuleCast(origin, origin + capsuleAxis, radius, direction, out _, distance, mask, triggers)
                };
                if (hit) hitCount++;
            }
            return Stopwatch.GetTimestamp() - start;
        }

        long Scheduled(out int hitCount)
        {
            hitCount = 0;
            long start = Stopwatch.GetTimestamp();
            batch.Clear();
            for (int i = 0; i < origins.Length; i++)
            {
                Vector3 origin = origins[i];
                switch (i & 3)
                {
                    case 0: batch.AddRay(physics, origin, direction, distance, query); break;
                    case 1: batch.AddBox(physics, origin, halfExtents, rotation, direction, distance, query); break;
                    case 2: batch.AddSphere(physics, origin, radius, direction, distance, query); break;
                    default: batch.AddCapsule(physics, origin, origin + capsuleAxis, radius, direction, distance, query); break;
                }
            }
            batch.Schedule();
            batch.Complete();
            for (int i = 0; i < origins.Length; i++)
            {
                if (batch.TryGetHit(i, 0, out _)) hitCount++;
            }
            return Stopwatch.GetTimestamp() - start;
        }
    }

    public static void Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run the Rebuilt physics benchmark in edit mode.");
        if (Optimized == null)
            throw new InvalidOperationException("DriveController lacks the editor wheel query comparison switch.");

        var scene = EditorSceneManager.OpenPreviewScene(ScenePath);
        var original = Optimized.GetValue(null);
        try
        {
            var physics = scene.GetPhysicsScene();
            if (!physics.IsValid() || physics.Equals(Physics.defaultPhysicsScene))
                throw new InvalidOperationException("Rebuilt benchmark requires an isolated physics scene.");

            var roots = scene.GetRootGameObjects();
            var field = roots.Single(root => root.name == "RebuiltField").transform;
            var carpet = field.Find("Carpet").GetComponent<BoxCollider>().bounds;
            var bump = field.Find("RedElements/RedBump").GetComponentsInChildren<Collider>()
                .Where(collider => collider.enabled && !collider.isTrigger &&
                    !Physics.GetIgnoreLayerCollision(LayerMask.NameToLayer("Robot"), collider.gameObject.layer))
                .OrderByDescending(collider => collider.bounds.size.sqrMagnitude).First().bounds;
            Vector3 crossing = bump.size.x < bump.size.z ? Vector3.right : Vector3.forward;
            Vector3 bumpStart = bump.center - crossing * (Vector3.Dot(bump.extents, crossing) + 0.65f);
            bumpStart.y = carpet.max.y;
            var carpetStart = new Vector3(Mathf.Lerp(carpet.min.x, carpet.max.x, 0.32f),
                carpet.max.y, Mathf.Lerp(carpet.min.z, carpet.max.z, 0.64f));

            using var fuelContacts = new RebuiltFuelContactModifier();
            var fuel = roots.Single(root => root.name == "RebuiltGamePieceWorld")
                .GetComponentsInChildren<RebuiltGamePieceController>().Select(piece => piece.GetComponent<Rigidbody>())
                .Where(body => body != null && !body.isKinematic).ToArray();
            if (fuel.Length == 0)
                throw new InvalidOperationException("No dynamic fuel found in the Rebuilt scene.");
            for (int i = 0; i < fuel.Length; i++)
            {
                // Match the normal RebuiltGamePieceController.Start setup in the preview scene.
                fuel[i].solverIterations = 1;
                fuel[i].solverVelocityIterations = 1;
                fuelContacts.RegisterFuel(i, fuel[i]);
            }
            fuelContacts.Enable();

            var carpetRobot = new Robot(scene, "Simbotics/Simbotics.prefab", fuelContacts);
            var bumpRobot = new Robot(scene, "2910/Blitz/2910A.prefab", fuelContacts);
            var pieceManager = roots.Single(root => root.name == "PieceManager")
                .GetComponent<RebuiltGamePieceManager>();
            var managerConfig = new SerializedObject(pieceManager);
            float depth = managerConfig.FindProperty("fuelCompressionDepth").floatValue;
            float startDot = managerConfig.FindProperty("fuelCompressionStartDot").floatValue;
            float friction = managerConfig.FindProperty("fuelCompressionFrictionMultiplier").floatValue;
            bool edgeGlide = managerConfig.FindProperty("fuelCompressedEdgeGlide").boolValue;

            var baseline = new long[MeasuredSteps / 2];
            var optimized = new long[MeasuredSteps / 2];
            var simulation = new long[MeasuredSteps];
            int awakeFuel = 0, awakeSamples = 0;
            for (int step = -WarmupSteps; step < MeasuredSteps; step++)
            {
                if (step % RouteSteps == 0)
                {
                    carpetRobot.Place(carpetStart, Vector3.right, Vector3.right * 2f);
                    bumpRobot.Place(bumpStart, crossing, crossing * 2.5f);
                    // Restart the routes periodically and keep the fuel load moving.
                    for (int i = 0; i < fuel.Length; i += 4)
                    {
                        var direction = Quaternion.Euler(0f, (i * 73 + step) % 360, 0f) * Vector3.forward;
                        fuel[i].AddForce(direction * 0.6f + Vector3.up * 0.2f, ForceMode.VelocityChange);
                    }
                    Physics.SyncTransforms();
                }

                // Apply wheel contact forces only once per step. Reverse the order on
                // alternating routes so each route offset is measured by both paths.
                bool useOptimized = ((step + step / RouteSteps) & 1) != 0;
                long queryTime = MeasureQueries(carpetRobot, bumpRobot, useOptimized);

                fuelContacts.PrepareStep(Physics.gravity, depth, startDot, friction, edgeGlide);
                long startTime = Stopwatch.GetTimestamp();
                physics.Simulate(Time.fixedDeltaTime);
                if (step >= 0)
                {
                    simulation[step] = Stopwatch.GetTimestamp() - startTime;
                    (useOptimized ? optimized : baseline)[step / 2] = queryTime;
                    if (step % 30 == 0)
                    {
                        awakeFuel += fuel.Count(body => !body.IsSleeping());
                        awakeSamples++;
                    }
                }
            }

            Debug.Log($"Rebuilt wheel query benchmark: {MeasuredSteps} steps at {Time.fixedDeltaTime * 1000f:F2} ms, " +
                $"two robots, {fuel.Length} dynamic fuel ({(double)awakeFuel / awakeSamples:F0} awake on average), " +
                $"auto-sync {Physics.autoSyncTransforms}.");
            Report("Original wheel contacts", baseline);
            Report("Optimized wheel contacts", optimized);
            Report("PhysicsScene.Simulate", simulation);
            var wheelSpeedup = 1d - optimized.Average() / baseline.Average();
            var scopeSpeedup = (baseline.Average() - optimized.Average()) / (baseline.Average() + simulation.Average());
            Debug.Log($"Wheel contact time reduction {wheelSpeedup:P1}. " +
                $"Estimated wheel contact plus simulation time reduction {scopeSpeedup:P1}.");

            int floorContacts = 0, obstacleContacts = 0, wheelPatches = 0;
            for (int sample = 0; sample < 80; sample++)
            {
                float progress = sample / 79f;
                var point = sample < 20
                    ? Vector3.Lerp(carpetStart, new Vector3(carpetStart.x, carpetStart.y, carpet.max.z), sample / 19f)
                    : bumpStart + crossing * (1.55f * progress);
                var robot = sample < 20 ? carpetRobot : bumpRobot;
                robot.Place(point + Vector3.up * (sample % 4 * 0.008f), crossing, Vector3.zero);
                Physics.SyncTransforms();
                Optimized.SetValue(null, false);
                robot.Query();
                var originalPatches = Capture(robot.Controller);
                Optimized.SetValue(null, true);
                robot.Query();
                var newPatches = Capture(robot.Controller);
                for (int wheel = 0; wheel < originalPatches.Length; wheel++)
                {
                    var before = originalPatches[wheel];
                    var after = newPatches[wheel];
                    if (!before.Matches(after))
                        throw new InvalidOperationException($"Rebuilt wheel contact mismatch at sample {sample}, " +
                            $"wheel {wheel}, {point:F3}. Original {before}; optimized {after}.");
                    floorContacts += before.FloorCount;
                    obstacleContacts += before.Hits.Length - before.FloorCount;
                    wheelPatches++;
                }
            }
            if (floorContacts == 0 || obstacleContacts == 0)
                throw new InvalidOperationException($"Insufficient parity coverage: {floorContacts} floor, {obstacleContacts} obstacle contacts.");
            Debug.Log($"Rebuilt wheel parity passed: {wheelPatches} wheel patches, {floorContacts} floor contacts, " +
                $"{obstacleContacts} obstacle contacts across carpet, perimeter and bump poses.");
        }
        finally
        {
            Optimized.SetValue(null, original);
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static long MeasureQueries(Robot first, Robot second, bool optimized)
    {
        Optimized.SetValue(null, optimized);
        long start = Stopwatch.GetTimestamp();
        first.Query();
        second.Query();
        return Stopwatch.GetTimestamp() - start;
    }

    private static void Report(string label, long[] ticks)
    {
        Array.Sort(ticks);
        double milliseconds = 1000d / Stopwatch.Frequency;
        Debug.Log($"{label}: mean {ticks.Average() * milliseconds:F4} ms, " +
            $"p50 {ticks[ticks.Length / 2] * milliseconds:F4} ms, " +
            $"p95 {ticks[(int)Math.Ceiling(ticks.Length * 0.95) - 1] * milliseconds:F4} ms per step.");
    }

    private static Patch[] Capture(DriveController controller)
    {
        var patches = (Array)Patches.GetValue(controller);
        var snapshot = new Patch[patches.Length];
        for (int i = 0; i < snapshot.Length; i++)
        {
            object patch = patches.GetValue(i);
            var hits = (Array)PatchHits.GetValue(patch);
            var contacts = new Contact[(int)PatchCount.GetValue(patch)];
            for (int j = 0; j < contacts.Length; j++)
                contacts[j] = new Contact(hits.GetValue(j));
            snapshot[i] = new Patch(contacts, (int)PatchFloorCount.GetValue(patch), (float)PatchLoad.GetValue(patch));
        }
        return snapshot;
    }

    private sealed class Robot
    {
        public readonly DriveController Controller;
        public readonly Action Query;
        private readonly Rigidbody[] _bodies;
        private readonly Vector3[] _offsets;
        private readonly Quaternion[] _rotations;
        private readonly float _groundOffset;

        public Robot(Scene scene, string prefabPath, RebuiltFuelContactModifier fuelContacts)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RobotPath + prefabPath);
            var root = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            var preloads = root.transform.Find("Preloads");
            if (preloads != null)
                preloads.gameObject.SetActive(false);
            Controller = root.GetComponent<DriveController>();
            DriveWheel[] wheels = root.GetComponentsInChildren<DriveWheel>();
            if (wheels.Length == 0)
                throw new InvalidOperationException($"No drive wheels in {prefabPath}.");

            var body = root.GetComponent<Rigidbody>();
            DriveType.GetField("_rb", Instance).SetValue(Controller, body);
            DriveType.GetField("_fieldLayerMask", Instance).SetValue(Controller, 1 << LayerMask.NameToLayer("Robot"));
            DriveType.GetField("_wheels", Instance).SetValue(Controller, wheels);
            var patches = Array.CreateInstance(PatchType, wheels.Length);
            for (int i = 0; i < wheels.Length; i++)
            {
                patches.SetValue(Activator.CreateInstance(PatchType, true), i);
                wheels[i].Collider.motorTorque = 1e-30f;
            }
            Patches.SetValue(Controller, patches);
            Controller.RefreshRobotRigidbodies();
            Query = (Action)DriveType.GetMethod("UpdateWheelContacts", Instance).CreateDelegate(typeof(Action), Controller);

            _bodies = root.GetComponentsInChildren<Rigidbody>();
            _offsets = _bodies.Select(rb =>
                Quaternion.Inverse(root.transform.rotation) * (rb.position - root.transform.position)).ToArray();
            _rotations = _bodies.Select(rb => Quaternion.Inverse(root.transform.rotation) * rb.rotation).ToArray();
            _groundOffset = root.transform.position.y - wheels.Min(wheel =>
                wheel.transform.TransformPoint(wheel.Collider.center).y -
                wheel.Collider.radius * Mathf.Abs(wheel.transform.lossyScale.y));
            fuelContacts.RegisterRobot(root.GetComponent<RebuiltRobotBase>());
        }

        public void Place(Vector3 ground, Vector3 forward, Vector3 velocity)
        {
            Vector3 origin = ground + Vector3.up * (_groundOffset + 0.003f);
            Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
            for (int i = 0; i < _bodies.Length; i++)
            {
                var body = _bodies[i];
                body.transform.SetPositionAndRotation(origin + rotation * _offsets[i], rotation * _rotations[i]);
                if (!body.isKinematic)
                {
                    body.velocity = velocity;
                    body.angularVelocity = Vector3.zero;
                }
            }
        }
    }

    private readonly struct Patch
    {
        public readonly Contact[] Hits;
        public readonly int FloorCount;
        private readonly float _load;

        public Patch(Contact[] hits, int floorCount, float load)
        {
            Hits = hits;
            FloorCount = floorCount;
            _load = load;
        }

        public bool Matches(Patch other)
        {
            if (Hits.Length != other.Hits.Length || FloorCount != other.FloorCount || Mathf.Abs(_load - other._load) > 0.02f)
                return false;
            var matched = new bool[Hits.Length];
            for (int i = 0; i < Hits.Length; i++)
            {
                // Floor contacts preserve sample order. Obstacle candidates can be returned in any order.
                if (i < FloorCount)
                {
                    if (!Hits[i].Matches(other.Hits[i])) return false;
                    continue;
                }
                int j = FloorCount;
                for (; j < Hits.Length; j++)
                {
                    if (!matched[j] && Hits[i].Matches(other.Hits[j])) break;
                }
                if (j == Hits.Length) return false;
                matched[j] = true;
            }
            return true;
        }

        public override string ToString() => $"{FloorCount} floor, {Hits.Length - FloorCount} obstacle, {_load:F3} N";
    }

    private readonly struct Contact
    {
        private readonly Collider _collider;
        private readonly Rigidbody _body;
        private readonly Vector3 _point;
        private readonly Vector3 _normal;
        private readonly float _depth;
        private readonly float _load;
        private readonly bool _support;

        public Contact(object hit)
        {
            _collider = (Collider)HitCollider.GetValue(hit);
            _body = (Rigidbody)HitBody.GetValue(hit);
            _point = (Vector3)HitPoint.GetValue(hit);
            _normal = (Vector3)HitNormal.GetValue(hit);
            _depth = (float)HitDepth.GetValue(hit);
            _load = (float)HitLoad.GetValue(hit);
            _support = (bool)HitSupport.GetValue(hit);
        }

        public bool Matches(Contact other) =>
            _collider == other._collider && _body == other._body && _support == other._support &&
            (_point - other._point).sqrMagnitude <= 1e-8f &&
            (_normal - other._normal).sqrMagnitude <= 1e-8f &&
            Mathf.Abs(_depth - other._depth) <= 0.0001f &&
            Mathf.Abs(_load - other._load) <= 0.02f;
    }

    public static void RunFinalComparison()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run the Rebuilt physics comparison in edit mode.");
        var original = Optimized.GetValue(null);
        try
        {
            // Use both run orders and reload the scene before each trial.
            var baseline = new List<(double TotalMs, double QueryMs)>(4);
            var optimized = new List<(double TotalMs, double QueryMs)>(4);
            foreach (bool useShared in new[] { false, true, true, false, true, false, false, true })
                (useShared ? optimized : baseline).Add(RunTrial(useShared));
            double before = baseline.Average(result => result.TotalMs);
            double after = optimized.Average(result => result.TotalMs);
            double queryBefore = baseline.Average(result => result.QueryMs);
            double queryAfter = optimized.Average(result => result.QueryMs);
            Debug.Log($"Rebuilt final comparison: {before:F4} -> {after:F4} ms/step " +
                $"({1d - after / before:P1} less, {before - after:F4} ms saved). " +
                $"Wheel and roller contact phases: {queryBefore:F4} -> {queryAfter:F4} ms/step.");
        }
        finally
        {
            Optimized.SetValue(null, original);
        }
    }

    private static readonly FieldInfo ReuseTread = DriveType.GetField("ReuseTreadForBenchmark",
        BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly FieldInfo HitSample = HitType.GetField("sampleSlot");
    private static readonly FieldInfo ReuseRollerCandidates = typeof(InteractionRoller).Assembly
        .GetType("RobotFramework.Components.InteractionRollerQueries")
        .GetField("ReuseCandidatesForBenchmark", BindingFlags.Static | BindingFlags.NonPublic);

    public static void RunContactReuse()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run contact reuse measurements in edit mode.");
        var original = Optimized.GetValue(null);
        try
        {
            var baseline = new List<(double TotalMs, double QueryMs)>();
            var reuse = new List<(double TotalMs, double QueryMs)>();
            foreach (bool enabled in new[] { false, true, true, false, true, false })
                (enabled ? reuse : baseline).Add(RunTrial(true, reuseContacts: enabled, contactExperiment: true));
            double before = baseline.Average(result => result.TotalMs);
            double after = reuse.Average(result => result.TotalMs);
            double queryBefore = baseline.Average(result => result.QueryMs);
            double queryAfter = reuse.Average(result => result.QueryMs);
            Debug.Log($"Rebuilt contact reuse speed: {Time.fixedDeltaTime * 1000f:F3} ms fixed tick, " +
                $"physics {before:F4} -> {after:F4} ms ({1d - after / before:P1} less), " +
                $"wheel and roller phase {queryBefore:F4} -> {queryAfter:F4} ms ({1d - queryAfter / queryBefore:P1} less).");
            var accuracy = new ContactReuseAccuracy();
            RunTrial(true, contactExperiment: true, accuracy: accuracy);
            accuracy.Report();
        }
        finally
        {
            ReuseTread.SetValue(null, false);
            ReuseRollerCandidates.SetValue(null, false);
            Optimized.SetValue(null, original);
        }
    }

    public static string ValidateRollerReuseDefaults()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            var scratch = new GameObject("Roller reuse defaults validation");
            SceneManager.MoveGameObjectToScene(scratch, scene);
            var roller = scratch.AddComponent<InteractionRoller>();
            var serialized = new SerializedObject(roller);
            var motor = serialized.FindProperty("motor");
            var reuse = serialized.FindProperty("overlapReuse");
            foreach (InteractionRoller.RollerMotor preset in Enum.GetValues(typeof(InteractionRoller.RollerMotor)))
            {
                serialized.Update();
                motor.intValue = (int)preset;
                reuse.enumValueIndex = 0;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                bool expected = preset == InteractionRoller.RollerMotor.Tiny ||
                    preset == InteractionRoller.RollerMotor.Small || preset == InteractionRoller.RollerMotor.Medium ||
                    preset == InteractionRoller.RollerMotor.FullSize;
                if (roller.ReuseOverlapForOneTick != expected)
                    throw new InvalidOperationException($"Incorrect default overlap reuse for {preset}.");
                roller.ReuseOverlapForOneTick = false;
                if (roller.ReuseOverlapForOneTick) throw new InvalidOperationException($"Could not disable reuse for {preset}.");
                roller.ReuseOverlapForOneTick = true;
                if (!roller.ReuseOverlapForOneTick) throw new InvalidOperationException($"Could not enable reuse for {preset}.");
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RobotPath + "1706/RatchetRockers.prefab");
            if (prefab == null || !prefab.GetComponentsInChildren<InteractionRoller>(true)
                .Any(component => component.ReuseOverlapForOneTick))
                throw new InvalidOperationException("The existing Ratchet Rockers prefab did not inherit the new defaults.");
            return "Verified all six motor defaults, both explicit overrides, and inherited reuse on the existing Rebuilt prefab.";
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    public static string RunOptionalRollerReuse()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run roller reuse measurements in edit mode.");
        var state = new TickReuse<int>();
        if (state.TryReuse(1, out _)) throw new InvalidOperationException("An empty cache returned a value.");
        state.Store(uint.MaxValue, 42);
        if (state.TryReuse(uint.MaxValue, out _) || !state.TryReuse(0, out int value) || value != 42 ||
            !state.TryReuse(0, out _) || state.TryReuse(1, out _))
            throw new InvalidOperationException("A cached value did not expire one tick after refresh.");
        state.Store(2, 43);
        state.Invalidate();
        if (state.TryReuse(3, out _)) throw new InvalidOperationException("An invalidated cache returned a value.");

        var original = Optimized.GetValue(null);
        try
        {
            var baseline = new List<(double TotalMs, double QueryMs)>();
            var reuse = new List<(double TotalMs, double QueryMs)>();
            foreach (bool enabled in new[] { false, true, true, false })
                (enabled ? reuse : baseline).Add(RunTrial(true, contactExperiment: true, rollerReuseOption: enabled));
            double before = baseline.Average(result => result.TotalMs);
            double after = reuse.Average(result => result.TotalMs);
            double queryBefore = baseline.Average(result => result.QueryMs);
            double queryAfter = reuse.Average(result => result.QueryMs);
            string performance = $"Rebuilt optional roller reuse: {Time.fixedDeltaTime * 1000f:F3} ms tick, " +
                $"physics {before:F4} -> {after:F4} ms ({1d - after / before:P1} less), " +
                $"wheel and roller phase {queryBefore:F4} -> {queryAfter:F4} ms.";
            Debug.Log(performance);
            var accuracy = new ContactReuseAccuracy();
            RunTrial(true, contactExperiment: true, accuracy: accuracy, rollerReuseOption: true);
            accuracy.ReportRollers();
            return performance + "\n" + accuracy.RollerReport() + "\n" +
                "Passed cache age, wraparound, motion, option toggle and explicit invalidation checks.";
        }
        finally
        {
            Optimized.SetValue(null, original);
        }
    }

    private sealed class ContactReuseAccuracy
    {
        private readonly List<float> _pointError = new();
        private readonly List<float> _normalError = new();
        private readonly List<float> _switchedNormalError = new();
        private readonly List<float> _impulseError = new();
        private TreadContact[] _previous;
        private int _freshHits, _oldHits, _missed, _stale, _otherCollider;
        private int _freshImpulses, _oldImpulses, _missedImpulses, _staleImpulses;
        private FieldInfo _rollerId, _target, _impulse;

        public void Wheels(Robot[] robots, bool compare)
        {
            var current = new List<TreadContact>();
            foreach (Robot robot in robots)
            {
                var patches = (Array)Patches.GetValue(robot.Controller);
                foreach (object patch in patches)
                {
                    var hits = (Array)PatchHits.GetValue(patch);
                    int count = (int)PatchFloorCount.GetValue(patch);
                    var samples = new TreadContact[10];
                    for (int i = 0; i < count; i++)
                    {
                        object hit = hits.GetValue(i);
                        int slot = (int)HitSample.GetValue(hit);
                        samples[slot] = new TreadContact((Collider)HitCollider.GetValue(hit),
                            (Vector3)HitPoint.GetValue(hit), (Vector3)HitNormal.GetValue(hit));
                    }
                    current.AddRange(samples);
                }
            }
            if (compare && _previous != null)
            {
                for (int i = 0; i < current.Count; i++)
                {
                    TreadContact fresh = current[i], old = _previous[i];
                    if (fresh.Collider) _freshHits++;
                    if (old.Collider) _oldHits++;
                    if (fresh.Collider && !old.Collider) _missed++;
                    else if (!fresh.Collider && old.Collider) _stale++;
                    else if (fresh.Collider && old.Collider)
                    {
                        if (fresh.Collider != old.Collider)
                        {
                            _otherCollider++;
                            _switchedNormalError.Add(Vector3.Angle(fresh.Normal, old.Normal));
                        }
                        else
                        {
                            _pointError.Add(Vector3.Distance(fresh.Point, old.Point) * 1000f);
                            _normalError.Add(Vector3.Angle(fresh.Normal, old.Normal));
                        }
                    }
                }
            }
            _previous = current.ToArray();
        }

        public void Rollers(object[] old, IList fresh)
        {
            _freshImpulses += fresh.Count;
            _oldImpulses += old.Length;
            var previous = new Dictionary<(int, Rigidbody), Vector3>();
            foreach (object request in old) previous[Key(request)] = (Vector3)_impulse.GetValue(request);
            foreach (object request in fresh)
            {
                if (previous.Remove(Key(request), out Vector3 impulse))
                    _impulseError.Add(Vector3.Distance(impulse, (Vector3)_impulse.GetValue(request)));
                else _missedImpulses++;
            }
            _staleImpulses += previous.Count;

            (int, Rigidbody) Key(object request)
            {
                if (_rollerId == null)
                {
                    Type type = request.GetType();
                    _rollerId = type.GetField("RollerId");
                    _target = type.GetField("Target");
                    _impulse = type.GetField("Impulse");
                }
                return ((int)_rollerId.GetValue(request), (Rigidbody)_target.GetValue(request));
            }
        }

        public void Report()
        {
            Debug.Log($"Rebuilt contact reuse tread accuracy: {_freshHits} fresh, {_oldHits} previous, " +
                $"{_missed} missing, {_stale} stale, {_otherCollider} switched collider. " +
                $"Same-collider point error {Summary(_pointError, "mm")}, normal error {Summary(_normalError, "deg")}.");
            if (_otherCollider != 0)
                Debug.Log($"Rebuilt contact reuse switched-collider normal error: {Summary(_switchedNormalError, "deg")}.");
            ReportRollers();
        }

        public void ReportRollers() => Debug.Log(RollerReport());

        public string RollerReport() =>
            $"Rebuilt contact reuse roller accuracy: {_freshImpulses} fresh, {_oldImpulses} reused-candidate impulses, " +
            $"{_missedImpulses} missing, {_staleImpulses} extra. Matching impulse error {Summary(_impulseError, "N*s")}.";

        private static string Summary(List<float> samples, string unit)
        {
            if (samples.Count == 0) return "no matched samples";
            samples.Sort();
            return $"p50 {samples[(samples.Count - 1) / 2]:F3}, p95 {samples[(samples.Count - 1) * 95 / 100]:F3}, " +
                $"max {samples[^1]:F3} {unit}";
        }

        private readonly struct TreadContact
        {
            public readonly Collider Collider;
            public readonly Vector3 Point, Normal;
            public TreadContact(Collider collider, Vector3 point, Vector3 normal)
            {
                Collider = collider;
                Point = point;
                Normal = normal;
            }
        }
    }

    private static (double TotalMs, double QueryMs) RunTrial(bool optimized, bool reuseContacts = false,
        bool contactExperiment = false, ContactReuseAccuracy accuracy = null, bool? rollerReuseOption = null)
    {
        const int steps = 840;
        var scene = EditorSceneManager.OpenPreviewScene(ScenePath);
        IList requests = null;
        try
        {
            Optimized.SetValue(null, optimized);
            var physics = scene.GetPhysicsScene();
            var roots = scene.GetRootGameObjects();
            var field = roots.Single(root => root.name == "RebuiltField").transform;
            var carpet = field.Find("Carpet").GetComponent<BoxCollider>().bounds;
            var bump = contactExperiment ? field.Find("RedElements/RedBump").GetComponentsInChildren<Collider>()
                .Where(collider => collider.enabled && !collider.isTrigger &&
                    !Physics.GetIgnoreLayerCollision(LayerMask.NameToLayer("Robot"), collider.gameObject.layer))
                .OrderByDescending(collider => collider.bounds.size.sqrMagnitude).First().bounds : default;
            Vector3 bumpHeading = bump.size.x < bump.size.z ? Vector3.right : Vector3.forward;
            var config = new SerializedObject(roots.Single(root => root.name == "PieceManager")
                .GetComponent<RebuiltGamePieceManager>());
            float depth = config.FindProperty("fuelCompressionDepth").floatValue;
            float startDot = config.FindProperty("fuelCompressionStartDot").floatValue;
            float friction = config.FindProperty("fuelCompressionFrictionMultiplier").floatValue;
            bool edgeGlide = config.FindProperty("fuelCompressedEdgeGlide").boolValue;
            using var fuelContacts = new RebuiltFuelContactModifier();
            var fuel = roots.Single(root => root.name == "RebuiltGamePieceWorld")
                .GetComponentsInChildren<RebuiltGamePieceController>().Select(piece => piece.GetComponent<Rigidbody>())
                .Where(body => body && !body.isKinematic).ToArray();
            for (int i = 0; i < fuel.Length; i++)
            {
                fuel[i].solverIterations = 1;
                fuel[i].solverVelocityIterations = 1;
                fuelContacts.RegisterFuel(i, fuel[i]);
            }
            fuelContacts.Enable();

            var robots = new Robot[6];
            var rollers = new List<InteractionRoller>();
            var intakeRollers = new InteractionRoller[robots.Length];
            var startRoller = typeof(InteractionRoller).GetMethod("Start", Instance);
            for (int i = 0; i < robots.Length; i++)
            {
                robots[i] = new Robot(scene, "1706/RatchetRockers.prefab", fuelContacts);
                var activeRollers = robots[i].Controller.GetComponentsInChildren<InteractionRoller>()
                    .Where(roller => roller.isActiveAndEnabled && roller.GetComponentInParent<Rigidbody>()).ToArray();
                if (activeRollers.Length == 0) throw new InvalidOperationException("Rebuilt trial needs active rollers.");
                foreach (var roller in activeRollers)
                {
                    if (rollerReuseOption.HasValue) roller.ReuseOverlapForOneTick = rollerReuseOption.Value;
                    startRoller.Invoke(roller, null);
                }
                rollers.AddRange(activeRollers);
                intakeRollers[i] = activeRollers.FirstOrDefault(roller =>
                    roller.transform.parent.name.IndexOf("Intake", StringComparison.OrdinalIgnoreCase) >= 0) ?? activeRollers[0];
            }

            const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
            var assembly = typeof(InteractionRoller).Assembly;
            var runner = assembly.GetType("RobotFramework.Components.InteractionRollerQueries");
            var stepRollers = (Action<PhysicsScene, List<InteractionRoller>, List<int>, PhysicsOverlapBatch>)runner
                .GetMethod("Run", Static).CreateDelegate(typeof(Action<PhysicsScene, List<InteractionRoller>, List<int>, PhysicsOverlapBatch>));
            var stepRollersWithTick = (Action<PhysicsScene, List<InteractionRoller>, List<int>, PhysicsOverlapBatch, uint>)runner
                .GetMethod("RunWithTick", Static).CreateDelegate(
                    typeof(Action<PhysicsScene, List<InteractionRoller>, List<int>, PhysicsOverlapBatch, uint>));
            var resolveType = assembly.GetType("RobotFramework.Components.InteractionRollerImpulseResolver");
            var resolver = new GameObject("Benchmark impulse resolver");
            SceneManager.MoveGameObjectToScene(resolver, scene);
            var resolve = (Action)resolveType.GetMethod("FixedUpdate", Instance)
                .CreateDelegate(typeof(Action), resolver.AddComponent(resolveType));
            requests = (IList)resolveType.GetField("Requests", Static).GetValue(null);
            var handles = new List<int>(rollers.Count);
            int capacity = (int)runner.GetField("BatchHitCapacity", Static).GetRawConstantValue();
            using var batch = optimized ? new PhysicsOverlapBatch(capacity) : null;

            long totalTicks = 0, queryTicks = 0;
            for (int step = -WarmupSteps; step < steps; step++)
            {
                bool reuseTick = (step & 1) != 0;
                if (contactExperiment)
                {
                    ReuseTread.SetValue(null, reuseContacts && reuseTick);
                    ReuseRollerCandidates.SetValue(null, reuseContacts && reuseTick);
                }
                if (step % RouteSteps == 0)
                {
                    if (rollerReuseOption == true)
                        foreach (var roller in rollers) roller.InvalidateOverlapReuse();
                    for (int i = 0; i < robots.Length; i++)
                    {
                        Vector3 radial = Quaternion.Euler(0f, i * 60f, 0f) * Vector3.forward;
                        var ground = new Vector3(carpet.center.x + radial.x * 3.1f, carpet.max.y, carpet.center.z + radial.z * 3.1f);
                        float speed = contactExperiment && (i & 1) != 0 ? 4.5f : 0.8f;
                        Vector3 heading = -radial;
                        if (contactExperiment && i == 1)
                        {
                            heading = bumpHeading;
                            ground = bump.center - heading * (Vector3.Dot(bump.extents, heading) + 0.65f);
                            ground.y = carpet.max.y;
                        }
                        robots[i].Place(ground, heading, heading * speed);
                        var contact = intakeRollers[i].transform.position;
                        for (int j = 0; j < 3; j++)
                        {
                            var ball = fuel[i * 3 + j];
                            ball.transform.position = contact + radial * (j - 1) * 0.11f + Vector3.up * 0.045f;
                            ball.velocity = -radial * 0.25f;
                            ball.angularVelocity = Vector3.zero;
                        }
                    }
                    for (int i = 20; i < fuel.Length; i += 4)
                    {
                        var direction = Quaternion.Euler(0f, (i * 73 + step) % 360, 0f) * Vector3.forward;
                        fuel[i].AddForce(direction * 0.6f + Vector3.up * 0.2f, ForceMode.VelocityChange);
                    }
                    Physics.SyncTransforms();
                }
                long start = Stopwatch.GetTimestamp();
                foreach (var robot in robots) robot.Query();
                if (accuracy != null && !rollerReuseOption.HasValue && step >= -1)
                    accuracy.Wheels(robots, step >= 0 && reuseTick);
                object[] reusedRequests = null;
                if (accuracy != null && step >= 0 && reuseTick)
                {
                    if (rollerReuseOption.HasValue)
                        stepRollersWithTick(physics, rollers, handles, batch, unchecked((uint)step));
                    else
                    {
                        ReuseRollerCandidates.SetValue(null, true);
                        stepRollers(physics, rollers, handles, batch);
                    }
                    reusedRequests = requests.Cast<object>().ToArray();
                    requests.Clear();
                    ReuseRollerCandidates.SetValue(null, false);
                }
                if (rollerReuseOption.HasValue && reusedRequests == null)
                    stepRollersWithTick(physics, rollers, handles, batch, unchecked((uint)step));
                else
                    stepRollers(physics, rollers, handles, batch);
                if (reusedRequests != null) accuracy.Rollers(reusedRequests, requests);
                resolve();
                long queries = Stopwatch.GetTimestamp() - start;
                fuelContacts.PrepareStep(Physics.gravity, depth, startDot, friction, edgeGlide);
                physics.Simulate(Time.fixedDeltaTime);
                if (step < 0) continue;
                queryTicks += queries;
                totalTicks += Stopwatch.GetTimestamp() - start;
            }

            double toMs = 1000d / Stopwatch.Frequency / steps;
            var result = (TotalMs: totalTicks * toMs, QueryMs: queryTicks * toMs);
            if (rollerReuseOption == true && accuracy != null)
            {
                var roller = rollers[0];
                var single = new List<InteractionRoller> { roller };
                var canReuse = (Func<InteractionRoller, PhysicsScene, uint, bool>)typeof(InteractionRoller)
                    .GetMethod("CanReuseOverlap", Instance)
                    .CreateDelegate(typeof(Func<InteractionRoller, PhysicsScene, uint, bool>));
                const uint testTick = 10000;
                roller.InvalidateOverlapReuse();
                stepRollersWithTick(physics, single, handles, null, testTick);
                if (canReuse(roller, physics, testTick) || !canReuse(roller, physics, testTick + 1) ||
                    canReuse(roller, physics, testTick + 2))
                    throw new InvalidOperationException("The scalar roller path did not cache exactly one tick.");

                Vector3 position = roller.transform.localPosition;
                roller.transform.position += Vector3.up * 2f;
                if (canReuse(roller, physics, testTick + 1))
                    throw new InvalidOperationException("A large roller pose change reused a contact query.");
                roller.transform.localPosition = position;
                roller.ReuseOverlapForOneTick = false;
                roller.ReuseOverlapForOneTick = true;
                if (canReuse(roller, physics, testTick + 1))
                    throw new InvalidOperationException("Toggling reuse retained the previous overlap.");
                stepRollersWithTick(physics, single, handles, null, testTick + 2);
                roller.InvalidateOverlapReuse();
                if (canReuse(roller, physics, testTick + 3))
                    throw new InvalidOperationException("Explicit invalidation retained the previous overlap.");
                Debug.Log("Rebuilt optional roller cache checks passed: age, motion, option toggle and explicit invalidation.");
            }
            string mode = rollerReuseOption.HasValue ? (accuracy != null ? "optional roller reuse shadow"
                    : rollerReuseOption.Value ? "optional roller reuse" : "optional roller reuse disabled")
                : contactExperiment ? (accuracy != null ? "fresh contact shadow" : reuseContacts ? "one-tick reuse" : "fresh contacts")
                : optimized ? "shared" : "scalar";
            Debug.Log($"Rebuilt final trial {mode}: {steps} steps, {robots.Length} robots, " +
                $"{rollers.Count} rollers, {fuel.Length} fuel. Physics {result.TotalMs:F4} ms, contacts {result.QueryMs:F4} ms.");
            return result;
        }
        finally
        {
            if (contactExperiment)
            {
                ReuseTread.SetValue(null, false);
                ReuseRollerCandidates.SetValue(null, false);
            }
            requests?.Clear();
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }
}
