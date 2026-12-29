using System.Collections.Generic;
using MoSimLib;
using UnityEngine;

namespace RobotFramework.Components
{
    // Collect at the end of the roller update phase, before the impulse resolver.
    [DefaultExecutionOrder(1001)]
    internal sealed class InteractionRollerQueries : MonoBehaviour
    {
        internal const int MinimumBatchSize = 48;
        internal const int BatchHitCapacity = 32;
#if UNITY_EDITOR
        internal static bool ReuseCandidatesForBenchmark;
#endif

        private static InteractionRollerQueries _instance;
        private readonly List<InteractionRoller> _queued = new(64);
        private readonly List<int> _handles = new(64);
        private readonly PhysicsOverlapBatch _batch = new(BatchHitCapacity);
        private uint _tick;

        private void Awake() => _instance = this;

        internal static bool Enqueue(InteractionRoller roller)
        {
            if (!_instance) return false;
            _instance._queued.Add(roller);
            return true;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            _batch.Dispose();
        }

        private void FixedUpdate() => Flush(Physics.defaultPhysicsScene);

        internal void Flush(PhysicsScene scene)
        {
            try
            {
                RunWithTick(scene, _queued, _handles, _batch, unchecked(++_tick));
            }
            finally
            {
                _queued.Clear();
            }
        }

        internal static void Run(PhysicsScene scene, List<InteractionRoller> rollers, List<int> handles,
            PhysicsOverlapBatch batch) => RunStep(scene, rollers, handles, batch, null);

        internal static void RunWithTick(PhysicsScene scene, List<InteractionRoller> rollers, List<int> handles,
            PhysicsOverlapBatch batch, uint tick) => RunStep(scene, rollers, handles, batch, tick);

        private static void RunStep(PhysicsScene scene, List<InteractionRoller> rollers, List<int> handles,
            PhysicsOverlapBatch batch, uint? tick)
        {
            if (rollers.Count == 0) return;
            bool canPrepareBatch = batch != null && rollers.Count >= MinimumBatchSize;
            bool batched = canPrepareBatch && PrepareBatch(scene, rollers, handles, batch, tick);
            bool syncedForReuse = batched;
            for (int i = 0; i < rollers.Count; i++)
            {
                var roller = rollers[i];
                if (!roller || !roller.isActiveAndEnabled) continue;
                int handle = -1;
                if (batched) handle = handles[i];
                else if (tick.HasValue)
                {
                    bool reused = canPrepareBatch ? handles[i] == InteractionRoller.ReusedOverlap
                        : roller.CanReuseOverlap(scene, tick.Value);
                    if (reused) handle = InteractionRoller.ReusedOverlap;
                }
                if (handle == InteractionRoller.ReusedOverlap && !syncedForReuse)
                {
                    if (Physics.autoSyncTransforms) Physics.SyncTransforms();
                    syncedForReuse = true;
                }
                roller.StepContacts(scene, batch, handle, tick);
            }
        }

        internal static bool Prepare(PhysicsScene scene, List<InteractionRoller> rollers, List<int> handles,
            PhysicsOverlapBatch batch)
        {
            return batch != null && rollers.Count >= MinimumBatchSize && PrepareBatch(scene, rollers, handles, batch, null);
        }

        private static bool PrepareBatch(PhysicsScene scene, List<InteractionRoller> rollers, List<int> handles,
            PhysicsOverlapBatch batch, uint? tick)
        {
#if UNITY_EDITOR
            if (!tick.HasValue && ReuseCandidatesForBenchmark) return false;
#endif
            batch.Clear();
            handles.Clear();
            int commandCount = 0;
            foreach (var roller in rollers)
            {
                int handle = -1;
                if (roller && roller.CanCollectOverlap)
                {
                    if (tick.HasValue && roller.CanReuseOverlap(scene, tick.Value))
                        handle = InteractionRoller.ReusedOverlap;
                    else
                    {
                        handle = roller.QueueOverlap(scene, batch);
                        commandCount++;
                    }
                }
                handles.Add(handle);
            }
            if (commandCount < MinimumBatchSize) return false;
            if (Physics.autoSyncTransforms) Physics.SyncTransforms();
            batch.Execute();
            return true;
        }
    }
}
