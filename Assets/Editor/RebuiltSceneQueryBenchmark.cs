using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Games.Rebuilt.FieldScripts;
using Games.Rebuilt.GamePieceSystem;
using Games.Rebuilt.Scoring;
using Games.Reefscape.Robots;
using GameSystems.Cameras;
using MoSimLib;
using RobotFramework.Components;
using RobotFramework.Controllers.Drivetrain;
using Unity.Collections;
using Unity.Jobs;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

public static class RebuiltSceneQueryBenchmark
{
    private const int MaxHits = 64;
    private const int MeasuredRounds = 1000;
    private const QueryTriggerInteraction IgnoreTriggers = QueryTriggerInteraction.Ignore;

    public static void Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run the scene query benchmark in edit mode.");
        var scene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/Rebuilt/Rebuilt.unity");
        try
        {
            var physics = scene.GetPhysicsScene();
            var roots = scene.GetRootGameObjects();
            var field = roots.Single(root => root.name == "RebuiltField");
            var fieldRollers = field.GetComponentsInChildren<InteractionRoller>(true);
            var hubRollers = fieldRollers.Where(HasBody).Select(RollerQuery).ToArray();
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Prefabs/Games/Rebuilt/Robots/1706/RatchetRockers.prefab");
            var robot = (GameObject)PrefabUtility.InstantiatePrefab(asset, scene);
            var carpet = field.transform.Find("Carpet").GetComponent<BoxCollider>().bounds;
            robot.transform.position = new Vector3(carpet.center.x, carpet.max.y + 0.04f, carpet.center.z);
            var robotComponents = robot.GetComponentsInChildren<InteractionRoller>().Where(HasBody).ToList();
            var robotRollers = robotComponents.Select(RollerQuery).ToArray();
            var fuel = roots.Single(root => root.name == "RebuiltGamePieceWorld")
                .GetComponentsInChildren<RebuiltGamePieceController>();
            Physics.SyncTransforms();
            Debug.Log($"Rebuilt scene queries with {fuel.Length} actual fuel pieces and one Ratchet Rockers robot.");
            Debug.Log($"Rebuilt scene query field rollers: {fieldRollers.Length} serialized, {hubRollers.Length} active with a rigidbody.");
            if (hubRollers.Length > 0)
                MeasureOverlaps("Hub rollers, scene fuel", physics, hubRollers);
            MeasureOverlaps("Robot rollers, all capsules submitted as-is", physics, robotRollers, false);
            MeasureOverlaps("Robot rollers, scene fuel", physics, robotRollers);

            // Add contacts to a repeatable snapshot using the scene's own fuel collider geometry.
            var loaded = hubRollers.Take(8).Concat(robotRollers.Take(8)).ToArray();
            for (int i = 0; i < loaded.Length; i++)
            {
                var body = fuel[i].GetComponent<Rigidbody>();
                body.position = loaded[i].Center + Vector3.up * 0.025f;
            }
            Physics.SyncTransforms();
            MeasureOverlaps("Robot rollers, fuel at rollers", physics, robotRollers);

            var wheelQueries = robot.GetComponentsInChildren<DriveWheel>().Select(wheel =>
            {
                wheel.Collider.GetWorldPose(out Vector3 center, out _);
                float radius = wheel.Collider.radius * Mathf.Abs(wheel.transform.lossyScale.y) + 0.0005f;
                float halfWidth = Mathf.Max(0.01f, Number(wheel.GetComponentInParent<DriveController>(),
                    "contactPatchWidthInches")) * 0.0254f * 0.5f + 0.0005f;
                return Overlap.Box(center, new Vector3(halfWidth, radius, radius), wheel.transform.rotation,
                    ~LayerMask.GetMask("Robot"), IgnoreTriggers);
            }).ToArray();
            MeasureOverlaps("Wheel obstacle volumes", physics, wheelQueries);

            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            var hubQueries = field.GetComponentsInChildren<HubScoring>().SelectMany(hub =>
            {
                typeof(HubScoring).GetMethod("Awake", Private).Invoke(hub, null);
                var volumes = (Collider[])typeof(HubScoring).GetField("occupyColliders", Private).GetValue(hub);
                var extents = (Vector3[])typeof(HubScoring).GetField("halfExtents", Private).GetValue(hub);
                return volumes.Select((volume, i) => Overlap.Box(volume.transform.position, extents[i],
                    volume.transform.rotation, LayerMask.GetMask("GamePiece1"), QueryTriggerInteraction.UseGlobal));
            }).ToArray();
            MeasureOverlaps("Hub scoring volumes", physics, hubQueries);
            var towerQueries = field.GetComponentsInChildren<TowerProtection>().SelectMany(tower =>
                ((Collider[])typeof(TowerProtection).GetField("towerColliders", Private).GetValue(tower))
                .Where(volume => volume != null).Select(volume => Overlap.Box(volume.bounds.center,
                    volume.bounds.extents, Quaternion.identity, LayerMask.GetMask("Robot"),
                    QueryTriggerInteraction.UseGlobal))).ToArray();
            MeasureOverlaps("Tower protection volumes", physics, towerQueries);
            var climbQueries = field.GetComponentsInChildren<TowerClimbScoring>().SelectMany(tower =>
                new[] { "validClimbCheck", "l2BumperZone", "l3BumperZone" }.Select(property =>
                {
                    var volume = (BoxCollider)typeof(TowerClimbScoring).GetField(property, Private).GetValue(tower);
                    var box = new OverlapBoxBounds(volume, false);
                    return Overlap.Box(box.Center, box.Bounds, box.Rotation,
                        LayerMask.GetMask("Robot"), QueryTriggerInteraction.UseGlobal);
                })).ToArray();
            MeasureOverlaps("Tower climb volumes", physics, climbQueries);
            var outpostQueries = field.GetComponentsInChildren<Outpost>().SelectMany(outpost =>
                new[] { "corralCollider", "chuteCollider" }.Select(property =>
                {
                    var volume = (Collider)new SerializedObject(outpost).FindProperty(property).objectReferenceValue;
                    return Overlap.Box(volume.bounds.center, volume.bounds.extents, Quaternion.identity,
                        LayerMask.GetMask("GamePiece1"), QueryTriggerInteraction.Collide);
                })).ToArray();
            MeasureOverlaps("Outpost fuel volumes", physics, outpostQueries);

            var cameras = roots.SelectMany(root => root.GetComponentsInChildren<DriverStationVCam>(true)).ToArray();
            MeasureCameras(physics, cameras);

            var sixRobotRollers = robotRollers.ToList();
            var allComponents = new List<InteractionRoller>(robotComponents);
            for (int i = 0; i < 5; i++)
            {
                var otherRobot = (GameObject)PrefabUtility.InstantiatePrefab(asset, scene);
                var offset = Quaternion.Euler(0f, i * 72f, 0f) * (Vector3.forward * 2.7f);
                otherRobot.transform.position = robot.transform.position + offset;
                var components = otherRobot.GetComponentsInChildren<InteractionRoller>().Where(HasBody).ToArray();
                allComponents.AddRange(components);
                sixRobotRollers.AddRange(components.Select(RollerQuery));
                if (i == 1)
                {
                    Physics.SyncTransforms();
                    MeasureOverlaps("Three Ratchet Rockers robots", physics, sixRobotRollers.ToArray());
                }
            }
            Physics.SyncTransforms();
            MeasureOverlaps("Six Ratchet Rockers robots", physics, sixRobotRollers.ToArray());
            MeasureRuntimeRollers(physics, allComponents, robotComponents.Count);
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static void MeasureRuntimeRollers(PhysicsScene physics, List<InteractionRoller> allRollers, int robotRollerCount)
    {
        const int rounds = 400;
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        var assembly = typeof(InteractionRoller).Assembly;
        var runner = assembly.GetType("RobotFramework.Components.InteractionRollerQueries");
        var run = (Action<PhysicsScene, List<InteractionRoller>, List<int>, PhysicsOverlapBatch>)runner
            .GetMethod("Run", Static).CreateDelegate(typeof(Action<PhysicsScene, List<InteractionRoller>, List<int>, PhysicsOverlapBatch>));
        var prepare = (Func<PhysicsScene, List<InteractionRoller>, List<int>, PhysicsOverlapBatch, bool>)runner
            .GetMethod("Prepare", Static).CreateDelegate(typeof(Func<PhysicsScene, List<InteractionRoller>, List<int>, PhysicsOverlapBatch, bool>));
        var read = (Func<InteractionRoller, PhysicsScene, PhysicsOverlapBatch, int, int>)typeof(InteractionRoller)
            .GetMethod("ReadOverlap", Private).CreateDelegate(typeof(Func<InteractionRoller, PhysicsScene, PhysicsOverlapBatch, int, int>));
        var startRoller = typeof(InteractionRoller).GetMethod("Start", Private);
        var buffers = typeof(InteractionRoller).GetField("_overlapBuffer", Private);
        var resolver = assembly.GetType("RobotFramework.Components.InteractionRollerImpulseResolver");
        var requests = (IList)resolver.GetField("Requests", Static).GetValue(null);
        foreach (var roller in allRollers) startRoller.Invoke(roller, null);
        Physics.SyncTransforms();
        var handles = new List<int>(allRollers.Count);
        int capacity = (int)runner.GetField("BatchHitCapacity", Static).GetRawConstantValue();
        using var batch = new PhysicsOverlapBatch(capacity);
        using var tinyBatch = new PhysicsOverlapBatch(1);
        using var compactBatch = new PhysicsOverlapBatch(8);
        using var mediumBatch = new PhysicsOverlapBatch(16);
        using var shortJobs = new PhysicsOverlapBatch(capacity, 4);
        using var longJobs = new PhysicsOverlapBatch(capacity, 16);
        foreach (int count in new[] { robotRollerCount, robotRollerCount * 3, allRollers.Count })
        {
            var rollers = allRollers.GetRange(0, count);
            try
            {
                int[][] originalHits = rollers.Select(roller => CaptureHits(roller, null, -1)).ToArray();
                int totalHits = originalHits.Sum(hits => hits.Length);
                int fallbacks = originalHits.Count(hits => hits.Length >= capacity);
                bool isBatched = ValidateHits(batch, true);
                if (isBatched) ValidateHits(tinyBatch);
                run(physics, rollers, handles, null);
                var originalContacts = CopyRequests();
                run(physics, rollers, handles, batch);
                var optimizedContacts = CopyRequests();
                if (!originalContacts.SequenceEqual(optimizedContacts))
                    throw new InvalidOperationException($"Roller impulse requests differ at {count} rollers.");

                long scalarQuery = 0, optimizedQuery = 0, scalarStep = 0, optimizedStep = 0;
                for (int i = -40; i < rounds; i++)
                {
                    long originalQuery, fasterQuery, originalStep, fasterStep;
                    if ((i & 1) == 0)
                    {
                        originalQuery = TimeQueries(null);
                        fasterQuery = TimeQueries(batch);
                        originalStep = TimeStep(null);
                        fasterStep = TimeStep(batch);
                    }
                    else
                    {
                        fasterQuery = TimeQueries(batch);
                        originalQuery = TimeQueries(null);
                        fasterStep = TimeStep(batch);
                        originalStep = TimeStep(null);
                    }
                    if (i < 0) continue;
                    scalarQuery += originalQuery;
                    optimizedQuery += fasterQuery;
                    scalarStep += originalStep;
                    optimizedStep += fasterStep;
                }
                double toMicroseconds = 1_000_000d / Stopwatch.Frequency / rounds;
                Debug.Log($"Rebuilt runtime rollers {count}: {(isBatched ? "batched" : "scalar")}, {totalHits} candidates, " +
                    $"{fallbacks} full-slot fallbacks, {originalContacts.Length} matching impulse requests. " +
                    $"Queries {scalarQuery * toMicroseconds:F2} -> {optimizedQuery * toMicroseconds:F2} us. " +
                    $"Full contact phase {scalarStep * toMicroseconds:F2} -> {optimizedStep * toMicroseconds:F2} us.");
                if (isBatched)
                {
                    var options = new[] { batch, compactBatch, mediumBatch, shortJobs, longJobs };
                    var labels = new[] { "baseline batch", "8 hits", "16 hits", "4/job", "16/job" };
                    var eligible = new bool[options.Length];
                    for (int i = 0; i < options.Length; i++)
                    {
                        try
                        {
                            ValidateHits(options[i], true);
                            run(physics, rollers, handles, options[i]);
                            eligible[i] = originalContacts.SequenceEqual(CopyRequests());
                        }
                        catch (InvalidOperationException exception)
                        {
                            requests.Clear();
                            Debug.Log($"Rebuilt runtime tuning {count} rollers, {labels[i]}: {exception.Message}");
                        }
                    }
                    var ticks = new long[options.Length];
                    for (int i = -30; i < rounds; i++)
                    {
                        for (int j = 0; j < options.Length; j++)
                        {
                            int option = (j + i + options.Length * 10) % options.Length;
                            if (!eligible[option]) continue;
                            long elapsed = TimeQueries(options[option]);
                            if (i >= 0) ticks[option] += elapsed;
                        }
                    }
                    Debug.Log($"Rebuilt runtime tuning {count} rollers: " + string.Join(", ", labels.Select((label, i) =>
                        eligible[i] ? $"{label} {ticks[i] * toMicroseconds:F2} us" : $"{label} failed parity")) + ".");
                }

                bool ValidateHits(PhysicsOverlapBatch overlapBatch, bool allowReorderedHits = false)
                {
                    bool scheduled = prepare(physics, rollers, handles, overlapBatch);
                    for (int i = 0; i < rollers.Count; i++)
                    {
                        int[] actual = CaptureHits(rollers[i], overlapBatch, scheduled ? handles[i] : -1);
                        if (originalHits[i].SequenceEqual(actual)) continue;
                        bool sameSet = originalHits[i].OrderBy(id => id).SequenceEqual(actual.OrderBy(id => id));
                        if (!allowReorderedHits || !sameSet)
                            throw new InvalidOperationException($"Overlap {(sameSet ? "order" : "set")} differs at roller {i}, " +
                                $"{originalHits[i].Length} original vs {actual.Length} batched hits.");
                    }
                    return scheduled;
                }

                long TimeQueries(PhysicsOverlapBatch overlapBatch)
                {
                    long start = Stopwatch.GetTimestamp();
                    bool scheduled = prepare(physics, rollers, handles, overlapBatch);
                    for (int i = 0; i < rollers.Count; i++)
                        read(rollers[i], physics, overlapBatch, scheduled ? handles[i] : -1);
                    return Stopwatch.GetTimestamp() - start;
                }

                long TimeStep(PhysicsOverlapBatch overlapBatch)
                {
                    long start = Stopwatch.GetTimestamp();
                    run(physics, rollers, handles, overlapBatch);
                    long elapsed = Stopwatch.GetTimestamp() - start;
                    requests.Clear();
                    return elapsed;
                }
            }
            finally
            {
                requests.Clear();
            }
        }

        var phase = new GameObject("Roller benchmark dispatcher");
        SceneManager.MoveGameObjectToScene(phase, allRollers[0].gameObject.scene);
        var queryRunner = phase.AddComponent(runner);
        var impulseRunner = phase.AddComponent(resolver);
        var tickRoller = typeof(InteractionRoller).GetMethod("FixedUpdate", Private);
        var flush = runner.GetMethod("Flush", Private);
        var resolve = resolver.GetMethod("FixedUpdate", Private);
        var arguments = new object[] { physics };
        const int replaySteps = 72;
        int replayRequests = 0;
        try
        {
            runner.GetMethod("Awake", Private).Invoke(queryRunner, null);
            for (int step = 0; step < replaySteps; step++)
            {
                run(physics, allRollers, handles, null);
                var scalarRequests = CopyRequests();
                foreach (var roller in allRollers) tickRoller.Invoke(roller, null);
                flush.Invoke(queryRunner, arguments);
                if (!scalarRequests.SequenceEqual(requests.Cast<object>()))
                    throw new InvalidOperationException($"Queued roller impulse requests differ at simulated step {step}.");
                replayRequests += requests.Count;
                resolve.Invoke(impulseRunner, null);
                flush.Invoke(queryRunner, arguments);
                if (requests.Count != 0)
                    throw new InvalidOperationException("The query runner replayed an empty queue.");
                physics.Simulate(Time.fixedDeltaTime);
            }
        }
        finally
        {
            requests.Clear();
            runner.GetMethod("OnDestroy", Private).Invoke(queryRunner, null);
            UnityEngine.Object.DestroyImmediate(phase);
        }
        Debug.Log($"Rebuilt runtime roller replay: {replaySteps} simulated steps, {replayRequests} matching impulse requests.");

        int[] CaptureHits(InteractionRoller roller, PhysicsOverlapBatch overlapBatch, int handle)
        {
            int hits = read(roller, physics, overlapBatch, handle);
            return ((Collider[])buffers.GetValue(roller)).Take(hits).Select(collider => collider.GetInstanceID()).ToArray();
        }

        object[] CopyRequests()
        {
            object[] result = requests.Cast<object>().ToArray();
            requests.Clear();
            return result;
        }
    }

    public static void RunReefscapeIntake()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run the intake query benchmark in edit mode.");
        var scene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/Reefscape/Reefscape.unity");
        try
        {
            var physics = scene.GetPhysicsScene();
            int mask = LayerMask.GetMask("Coral");
            var pref = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Prefabs/Games/Reefscape/Robots/2910/2910.prefab");
            var robot = (GameObject)PrefabUtility.InstantiatePrefab(pref, scene);
            var settings = new SerializedObject(robot.GetComponent<JackInTheBot>());
            var sensors = new[] { "rightIntakeSensor", "leftIntakeSensor" }
                .Select(property => (Transform)settings.FindProperty(property).objectReferenceValue).ToArray();
            var target = (Transform)settings.FindProperty("coralIntakeState")
                .FindPropertyRelative("stateTarget").objectReferenceValue;
            var origins = sensors.Select(sensor => sensor.position).ToArray();
            Vector3 direction = target.forward;
            const float distance = 0.0254f * 5f;
            var query = new QueryParameters(mask, false, QueryTriggerInteraction.UseGlobal, Physics.queriesHitBackfaces);
            using var batch = new PhysicsCastBatch();
            Physics.SyncTransforms();
            var coral = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Collider>())
                .Where(collider => collider.enabled && (1 << collider.gameObject.layer & mask) != 0)
                .Where(collider => collider.attachedRigidbody != null)
                .GroupBy(collider => collider.attachedRigidbody).Select(group => group.First()).Take(2).ToArray();
            Measure("original scene");
            for (int i = 0; i < coral.Length; i++)
                coral[i].attachedRigidbody.position += origins[i] + direction * 0.085f - coral[i].bounds.center;
            Physics.SyncTransforms();
            Measure("coral at sensors");

            void Measure(string label)
            {
                foreach (Vector3 origin in origins)
                    if (PhysicsCast.AnyRay(physics, origin, direction, distance, mask) !=
                        physics.Raycast(origin, direction, distance, mask))
                        throw new InvalidOperationException("Reefscape shared boolean ray differs from Unity.");
                long scalar = 0, jobs = 0;
                int hits = 0;
                for (int round = -60; round < MeasuredRounds; round++)
                {
                    long start = Stopwatch.GetTimestamp();
                    hits = 0;
                    foreach (Vector3 origin in origins)
                        if (physics.Raycast(origin, direction, distance, mask)) hits++;
                    long elapsedScalar = Stopwatch.GetTimestamp() - start;
                    start = Stopwatch.GetTimestamp();
                    batch.Clear();
                    foreach (Vector3 origin in origins)
                        batch.AddRay(physics, origin, direction, distance, query);
                    batch.Schedule(1);
                    batch.Complete();
                    int batchHits = 0;
                    for (int i = 0; i < origins.Length; i++)
                        if (batch.TryGetHit(i, 0, out _)) batchHits++;
                    long elapsedJobs = Stopwatch.GetTimestamp() - start;
                    if (batchHits != hits) throw new InvalidOperationException("Reefscape intake ray results differ.");
                    if (round < 0) continue;
                    scalar += elapsedScalar;
                    jobs += elapsedJobs;
                }
                Debug.Log($"Reefscape scene query 2910 intake, {label}: {origins.Length} rays, {hits} hits, " +
                    $"boolean scalar {Microseconds(scalar):F2} us, jobs {Microseconds(jobs):F2} us.");
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    public static void RunStandaloneRays()
    {
        MeasureStandaloneRays(false);
        MeasureStandaloneRays(true);
    }

    private static void MeasureStandaloneRays(bool includeSpheres)
    {
        var scene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/Rebuilt/Rebuilt.unity");
        try
        {
            var roots = scene.GetRootGameObjects();
            var field = roots.Single(root => root.name == "RebuiltField");
            var all = roots.SelectMany(root => root.GetComponentsInChildren<Collider>()).ToArray();
            var boxes = field.GetComponentsInChildren<BoxCollider>().Where(PrimitiveRayIndex.Supports).ToArray();
            var spheres = includeSpheres ? all.OfType<SphereCollider>().Where(PrimitiveRayIndex.Supports).ToArray()
                : Array.Empty<SphereCollider>();
            if (includeSpheres && spheres.Length == 0)
                throw new InvalidOperationException("The Rebuilt fixture contains no supported sphere colliders.");
            var shapes = boxes.Cast<Collider>().Concat(spheres).ToArray();
            var keep = new HashSet<Collider>(shapes);
            foreach (var collider in all)
                if (!keep.Contains(collider)) collider.enabled = false;
            Physics.SyncTransforms();
            var physics = scene.GetPhysicsScene();
            var timer = Stopwatch.StartNew();
            using var index = new PrimitiveRayIndex(shapes);
            double buildMs = timer.Elapsed.TotalMilliseconds;
            var carpetCollider = field.transform.Find("Carpet").GetComponent<BoxCollider>();
            var carpet = carpetCollider.bounds;
            const int count = 1536;
            const float distance = 6f;
            int mask = Physics.AllLayers;
            var random = new System.Random(45206);
            var rays = new Ray[count];
            var masks = new int[count];
            for (int i = 0; i < count; i++)
            {
                float x = Mathf.Lerp(carpet.min.x - 1f, carpet.max.x + 1f, (float)random.NextDouble());
                float z = Mathf.Lerp(carpet.min.z - 1f, carpet.max.z + 1f, (float)random.NextDouble());
                float azimuth = (float)random.NextDouble() * Mathf.PI * 2f;
                var horizontal = new Vector3(Mathf.Sin(azimuth), 0f, Mathf.Cos(azimuth));
                switch (i % 3)
                {
                    case 0: rays[i] = new Ray(new Vector3(x, 3f, z), Vector3.down); break;
                    case 1: rays[i] = new Ray(new Vector3(x, (float)random.NextDouble() * 2.2f + 0.06f, z), horizontal); break;
                    default: rays[i] = new Ray(new Vector3(x, 3f, z), (horizontal * 0.7f + Vector3.down).normalized); break;
                }
                if (spheres.Length != 0 && i % 5 == 0)
                {
                    var bounds = spheres[i % spheres.Length].bounds;
                    rays[i] = new Ray(bounds.center - horizontal * 0.13f + Vector3.up * 0.16f,
                        (horizontal * 0.13f - Vector3.up * 0.15f).normalized);
                }
                masks[i] = i % 7 == 0 ? mask & ~LayerMask.GetMask("GamePiece1") : mask;
            }

            int expectedCount = ValidateRays(out int colliderTies);

            const int rounds = 200;
            long nativeTicks = 0, indexTicks = 0;
            for (int round = -20; round < rounds; round++)
            {
                long native, custom;
                if ((round & 1) == 0)
                {
                    native = TimeNative();
                    custom = TimeIndex();
                }
                else
                {
                    custom = TimeIndex();
                    native = TimeNative();
                }
                if (round < 0) continue;
                nativeTicks += native;
                indexTicks += custom;
            }

            double perRay = 1_000_000d / Stopwatch.Frequency / rounds / count;
            Debug.Log($"Rebuilt standalone rays: {boxes.Length} box and {spheres.Length} sphere colliders, {count} ray poses, " +
                $"{expectedCount} hits, {colliderTies} coincident results with different collider IDs. " +
                $"Unity {nativeTicks * perRay:F3} us/ray, index {indexTicks * perRay:F3} us/ray, build {buildMs:F2} ms.");

            carpetCollider.center = carpetCollider.transform.InverseTransformPoint(carpet.center + Vector3.up * 0.03f);
            index.Refit(Array.IndexOf(shapes, carpetCollider));
            if (spheres.Length != 0)
            {
                var sphere = spheres[0];
                Vector3 movedCenter = new(carpet.center.x, 10f, carpet.center.z);
                sphere.center = sphere.transform.InverseTransformPoint(movedCenter);
                index.Refit(Array.IndexOf(shapes, sphere));
                rays[0] = new Ray(movedCenter + Vector3.up, Vector3.down);
                masks[0] = mask;
                if (!index.Raycast(rays[0].origin, rays[0].direction, distance, mask, out var hit) || hit.Collider != sphere)
                    throw new InvalidOperationException("The refitted sphere was not found at its new position.");
            }
            Physics.SyncTransforms();
            ValidateRays(out _);
            Debug.Log($"Rebuilt standalone refit: geometry and normal parity across {count} rays after moving " +
                $"{(includeSpheres ? "one box and one sphere" : "one box")}.");

            int ValidateRays(out int ties)
            {
                int hits = 0;
                ties = 0;
                for (int i = 0; i < rays.Length; i++)
                {
                    var ray = rays[i];
                    bool native = physics.Raycast(ray.origin, ray.direction, out var expected, distance, masks[i], IgnoreTriggers);
                    bool custom = index.Raycast(ray.origin, ray.direction, distance, masks[i], out var actual);
                    if (native != custom || (native && (Mathf.Abs(expected.distance - actual.Distance) > 0.00025f ||
                            (expected.point - actual.Point).sqrMagnitude > 0.00025f * 0.00025f ||
                            (expected.normal - actual.Normal).sqrMagnitude > 1e-6f)))
                        throw new InvalidOperationException($"Standalone ray mismatch from {ray.origin:F6} toward {ray.direction:F6}. " +
                            $"Unity: {native} {expected.collider?.name} at {expected.distance:F6}, normal {expected.normal:F5}. " +
                            $"Index: {custom} {actual.Collider?.name} at {actual.Distance:F6}, normal {actual.Normal:F5}.");
                    if (!native) continue;
                    hits++;
                    if (expected.collider != actual.Collider) ties++;
                }
                return hits;
            }

            long TimeNative()
            {
                int hits = 0;
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < rays.Length; i++)
                    if (physics.Raycast(rays[i].origin, rays[i].direction, out _, distance, masks[i], IgnoreTriggers)) hits++;
                long elapsed = Stopwatch.GetTimestamp() - start;
                if (hits != expectedCount) throw new InvalidOperationException("Native ray hit count changed.");
                return elapsed;
            }

            long TimeIndex()
            {
                int hits = 0;
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < rays.Length; i++)
                    if (index.Raycast(rays[i].origin, rays[i].direction, distance, masks[i], out _)) hits++;
                long elapsed = Stopwatch.GetTimestamp() - start;
                if (hits != expectedCount) throw new InvalidOperationException("Indexed ray hit count changed.");
                return elapsed;
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static bool HasBody(InteractionRoller roller) =>
        roller.isActiveAndEnabled && roller.GetComponentInParent<Rigidbody>() != null;

    private static float Number(Component component, string property) =>
        new SerializedObject(component).FindProperty(property).floatValue;

    private static Overlap RollerQuery(InteractionRoller roller)
    {
        roller.EnforceUnitWorldScale();
        var settings = new SerializedObject(roller);
        const float MetresPerInch = 0.0254f;
        float radius = settings.FindProperty("radius").floatValue * MetresPerInch;
        float halfLength = settings.FindProperty("length").floatValue * MetresPerInch * 0.5f;
        int mask = ~settings.FindProperty("ignoreLayers").intValue;
        var frame = roller.transform;
        if (settings.FindProperty("useBeltMode").boolValue)
        {
            float halfBelt = settings.FindProperty("beltLength").floatValue * MetresPerInch * 0.5f;
            return Overlap.Box(frame.position, new Vector3(halfLength, radius, halfBelt), frame.rotation, mask, IgnoreTriggers);
        }

        var offset = frame.right * Mathf.Max(0f, halfLength - radius);
        return Overlap.Capsule(frame.position - offset, frame.position + offset, radius, mask);
    }

    private static void MeasureOverlaps(string label, PhysicsScene physics, Overlap[] queries,
        bool useSphereForCollapsedCapsule = true)
    {
        if (queries.Length == 0)
        {
            Debug.Log($"Rebuilt scene query {label}: no configured volumes in this fixture.");
            return;
        }

        var boxQueries = queries.Where(query => query.Radius == 0f).ToArray();
        var capsuleQueries = queries.Where(query => query.Radius != 0f &&
            !(useSphereForCollapsedCapsule && query.IsCollapsedCapsule)).ToArray();
        var sphereQueries = useSphereForCollapsedCapsule
            ? queries.Where(query => query.IsCollapsedCapsule).ToArray()
            : Array.Empty<Overlap>();
        using var boxes = new NativeArray<OverlapBoxCommand>(boxQueries.Length, Allocator.Persistent);
        using var capsules = new NativeArray<OverlapCapsuleCommand>(capsuleQueries.Length, Allocator.Persistent);
        using var spheres = new NativeArray<OverlapSphereCommand>(sphereQueries.Length, Allocator.Persistent);
        var boxCommands = boxes;
        var capsuleCommands = capsules;
        var sphereCommands = spheres;
        using var boxHits = new NativeArray<ColliderHit>(boxes.Length * MaxHits, Allocator.Persistent);
        using var capsuleHits = new NativeArray<ColliderHit>(capsules.Length * MaxHits, Allocator.Persistent);
        using var sphereHits = new NativeArray<ColliderHit>(spheres.Length * MaxHits, Allocator.Persistent);
        var scratch = new Collider[MaxHits];
        var orderedQueries = boxQueries.Concat(capsuleQueries).Concat(sphereQueries).ToArray();
        var scalarIds = new int[queries.Length][];
        var batchIds = new int[queries.Length][];
        for (int i = 0; i < queries.Length; i++)
        {
            scalarIds[i] = new int[MaxHits];
            batchIds[i] = new int[MaxHits];
        }

        long originals = 0, batches = 0;
        for (int round = -60; round < MeasuredRounds; round++)
        {
            long original, batch;
            if ((round & 1) == 0)
            {
                original = Scalar();
                batch = Batched();
            }
            else
            {
                batch = Batched();
                original = Scalar();
            }
            if (round < 0) continue;
            originals += original;
            batches += batch;
        }

        int mismatches = 0, collapsedMismatches = 0, differentOrder = 0, matches = 0, occupied = 0, saturated = 0;
        for (int i = 0; i < queries.Length; i++)
        {
            int hits = scalarIds[i].Count(id => id != 0);
            matches += hits;
            if (hits > 0) occupied++;
            if (hits == MaxHits || batchIds[i][MaxHits - 1] != 0) saturated++;
            if (scalarIds[i].SequenceEqual(batchIds[i])) continue;
            if (scalarIds[i].OrderBy(id => id).SequenceEqual(batchIds[i].OrderBy(id => id))) differentOrder++;
            else
            {
                mismatches++;
                if (orderedQueries[i].IsCollapsedCapsule) collapsedMismatches++;
            }
        }
        Debug.Log($"Rebuilt scene query {label}: {queries.Length} volumes ({boxes.Length} boxes, " +
            $"{capsules.Length} capsules, {spheres.Length} spheres), " +
            $"{matches} hits across {occupied}, scalar {Microseconds(originals):F2} us, jobs {Microseconds(batches):F2} us, " +
            $"set differences {mismatches} ({collapsedMismatches} collapsed capsules), " +
            $"order-only differences {differentOrder}, saturated {saturated}.");

        long Scalar()
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < orderedQueries.Length; i++)
            {
                int count = orderedQueries[i].Execute(physics, scratch);
                for (int hit = 0; hit < count; hit++) scalarIds[i][hit] = scratch[hit].GetInstanceID();
            }
            return Stopwatch.GetTimestamp() - start;
        }

        long Batched()
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < boxes.Length; i++)
            {
                var query = boxQueries[i];
                boxCommands[i] = new OverlapBoxCommand(physics, query.Center, query.ExtentOrEnd, query.Rotation, query.Parameters);
            }
            for (int i = 0; i < capsules.Length; i++)
            {
                var query = capsuleQueries[i];
                capsuleCommands[i] = new OverlapCapsuleCommand(physics, query.Start, query.ExtentOrEnd, query.Radius, query.Parameters);
            }
            for (int i = 0; i < spheres.Length; i++)
            {
                var query = sphereQueries[i];
                sphereCommands[i] = new OverlapSphereCommand(physics, query.Start, query.Radius, query.Parameters);
            }
            var boxJob = boxes.Length == 0 ? default : OverlapBoxCommand.ScheduleBatch(boxes, boxHits, 8, MaxHits);
            var capsuleJob = capsules.Length == 0 ? default : OverlapCapsuleCommand.ScheduleBatch(capsules, capsuleHits, 8, MaxHits);
            var sphereJob = spheres.Length == 0 ? default : OverlapSphereCommand.ScheduleBatch(spheres, sphereHits, 8, MaxHits);
            JobHandle.CombineDependencies(boxJob, capsuleJob, sphereJob).Complete();
            ReadHits(boxHits, boxes.Length, 0);
            ReadHits(capsuleHits, capsules.Length, boxes.Length);
            ReadHits(sphereHits, spheres.Length, boxes.Length + capsules.Length);
            return Stopwatch.GetTimestamp() - start;
        }

        void ReadHits(NativeArray<ColliderHit> results, int slots, int offset)
        {
            for (int i = 0; i < slots; i++)
            {
                for (int hit = 0; hit < MaxHits; hit++)
                {
                    var result = results[i * MaxHits + hit];
                    if (result.instanceID == 0) break;
                    var collider = result.collider;
                    batchIds[offset + i][hit] = collider != null ? collider.GetInstanceID() : 0;
                }
            }
        }
    }

    private static void MeasureCameras(PhysicsScene physics, DriverStationVCam[] cameras)
    {
        Measure("Driver lean ray", false);
        Measure("Driver stand-at-window box", true);

        void Measure(string label, bool boxCast)
        {
            using var batch = new PhysicsCastBatch();
            const float distance = 5f;
            var parameters = new QueryParameters(Physics.AllLayers, false, IgnoreTriggers, Physics.queriesHitBackfaces);
            var frames = cameras.Select(camera =>
            {
                var frame = camera.transform;
                var collider = camera.GetComponent<BoxCollider>();
                var lens = camera.GetComponentInChildren<Unity.Cinemachine.CinemachineCamera>(true);
                var origin = boxCast ? frame.TransformPoint(collider.center) : lens.transform.position;
                var extents = boxCast ? Vector3.Scale(collider.size, frame.lossyScale) * 0.5f : Vector3.zero;
                return (origin, extents, frame.forward, frame.rotation);
            }).ToArray();
            var expected = new RaycastHit[frames.Length];
            long scalar = 0, immediate = 0, jobs = 0;
            for (int n = -60; n < MeasuredRounds; n++)
            {
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < frames.Length; i++)
                {
                    var (origin, extents, direction, rotation) = frames[i];
                    if (boxCast)
                        physics.BoxCast(origin, extents, direction, out expected[i], rotation, distance, Physics.AllLayers, IgnoreTriggers);
                    else
                        physics.Raycast(origin, direction, out expected[i], distance, Physics.AllLayers, IgnoreTriggers);
                }
                long elapsedScalar = Stopwatch.GetTimestamp() - start;
                start = Stopwatch.GetTimestamp();
                for (int i = 0; i < frames.Length; i++)
                {
                    var (origin, extents, direction, rotation) = frames[i];
                    RaycastHit hit;
                    if (boxCast)
                        PhysicsCast.Box(physics, origin, extents, rotation, direction, distance,
                            Physics.AllLayers, IgnoreTriggers, out hit);
                    else
                        PhysicsCast.Ray(physics, origin, direction, distance,
                            Physics.AllLayers, IgnoreTriggers, out hit);
                    if (n == -1) CheckHit(expected[i], hit);
                }
                long elapsedImmediate = Stopwatch.GetTimestamp() - start;
                start = Stopwatch.GetTimestamp();
                batch.Clear();
                foreach (var (origin, extents, direction, rotation) in frames)
                {
                    if (boxCast) batch.AddBox(physics, origin, extents, rotation, direction, distance, parameters);
                    else batch.AddRay(physics, origin, direction, distance, parameters);
                }
                batch.Schedule(1);
                batch.Complete();
                for (int i = 0; i < frames.Length; i++)
                {
                    batch.TryGetHit(i, 0, out var hit);
                    if (n == -1) CheckHit(expected[i], hit);
                }
                long elapsedJobs = Stopwatch.GetTimestamp() - start;
                if (n < 0) continue;
                scalar += elapsedScalar;
                immediate += elapsedImmediate;
                jobs += elapsedJobs;
            }
            Debug.Log($"Rebuilt scene query {label}: {frames.Length} stations, " +
                $"{expected.Count(hit => hit.colliderInstanceID != 0)} hits, scalar {Microseconds(scalar):F2} us, " +
                $"immediate {Microseconds(immediate):F2} us, jobs {Microseconds(jobs):F2} us, hit and normal parity passed.");
        }
    }

    private static void CheckHit(RaycastHit expected, RaycastHit actual)
    {
        if (expected.colliderInstanceID != actual.colliderInstanceID ||
            Mathf.Abs(expected.distance - actual.distance) > 0.0001f ||
            (expected.normal - actual.normal).sqrMagnitude > 1e-8f ||
            (expected.point - actual.point).sqrMagnitude > 1e-8f)
            throw new InvalidOperationException($"Driver cast result differs for collider {expected.colliderInstanceID}.");
    }

    private static double Microseconds(long ticks) => ticks * (1_000_000d / Stopwatch.Frequency / MeasuredRounds);

    private readonly struct Overlap
    {
        public readonly Vector3 Start;
        public readonly Vector3 ExtentOrEnd;
        public readonly Quaternion Rotation;
        public readonly float Radius;
        private readonly int _mask;
        private readonly QueryTriggerInteraction _triggers;

        private Overlap(Vector3 start, Vector3 extentOrEnd, Quaternion rotation, float radius, int mask,
            QueryTriggerInteraction triggers)
        {
            Start = start;
            ExtentOrEnd = extentOrEnd;
            Rotation = rotation;
            Radius = radius;
            _mask = mask;
            _triggers = triggers;
        }

        public Vector3 Center => Radius == 0f ? Start : (Start + ExtentOrEnd) * 0.5f;
        public bool IsCollapsedCapsule => Radius != 0f && (ExtentOrEnd - Start).sqrMagnitude == 0f;
        public QueryParameters Parameters => new(_mask, false, _triggers, Physics.queriesHitBackfaces);

        public static Overlap Box(Vector3 center, Vector3 halfExtents, Quaternion rotation, int mask,
            QueryTriggerInteraction triggers) => new(center, halfExtents, rotation, 0f, mask, triggers);
        public static Overlap Capsule(Vector3 start, Vector3 end, float radius, int mask) =>
            new(start, end, Quaternion.identity, radius, mask, IgnoreTriggers);

        public int Execute(PhysicsScene scene, Collider[] scratch) => Radius == 0f
            ? scene.OverlapBox(Start, ExtentOrEnd, scratch, Rotation, _mask, _triggers)
            : scene.OverlapCapsule(Start, ExtentOrEnd, Radius, scratch, _mask, _triggers);
    }
}
