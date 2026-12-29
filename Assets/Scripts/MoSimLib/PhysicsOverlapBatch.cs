using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace MoSimLib
{
    /// <summary>Reusable per-scene box, capsule and sphere overlap queries.</summary>
    public sealed class PhysicsOverlapBatch : IDisposable
    {
        private const int Box = 0;
        private const int Capsule = 1;
        private const int Sphere = 2;
        private const int ShapeCount = 3;
        private readonly int _maxHits;
        private readonly int _minCommandsPerJob;
        private bool _hasResults;
        private Buffer<OverlapBoxCommand> _boxes;
        private Buffer<OverlapCapsuleCommand> _capsules;
        private Buffer<OverlapSphereCommand> _spheres;

        public PhysicsOverlapBatch(int maxHits, int minCommandsPerJob = 8)
        {
            if (maxHits < 1) throw new ArgumentOutOfRangeException(nameof(maxHits));
            if (minCommandsPerJob < 1) throw new ArgumentOutOfRangeException(nameof(minCommandsPerJob));
            _maxHits = maxHits;
            _minCommandsPerJob = minCommandsPerJob;
        }

        public void Clear()
        {
            _hasResults = false;
            _boxes.Clear();
            _capsules.Clear();
            _spheres.Clear();
        }

        public int AddBox(PhysicsScene scene, Vector3 center, Vector3 halfExtents, Quaternion rotation, QueryParameters query)
        {
            _hasResults = false;
            return _boxes.Add(new OverlapBoxCommand(scene, center, halfExtents, rotation, query)) * ShapeCount + Box;
        }

        public int AddCapsule(PhysicsScene scene, Vector3 start, Vector3 end, float radius, QueryParameters query)
        {
            // PhysX's scalar capsule overlap accepts repeated endpoints. The job command
            // needs a segment, so submit the equivalent sphere in that case.
            if ((end - start).sqrMagnitude == 0f) return AddSphere(scene, start, radius, query);
            _hasResults = false;
            return _capsules.Add(new OverlapCapsuleCommand(scene, start, end, radius, query)) * ShapeCount + Capsule;
        }

        public int AddSphere(PhysicsScene scene, Vector3 center, float radius, QueryParameters query)
        {
            _hasResults = false;
            return _spheres.Add(new OverlapSphereCommand(scene, center, radius, query)) * ShapeCount + Sphere;
        }

        /// <summary>Completes queries before returning. Synchronize transforms first if required.</summary>
        public void Execute()
        {
            _hasResults = false;
            _boxes.Prepare(_maxHits);
            _capsules.Prepare(_maxHits);
            _spheres.Prepare(_maxHits);
            JobHandle boxJob = default, capsuleJob = default, sphereJob = default;
            try
            {
                if (_boxes.Count > 0)
                    boxJob = OverlapBoxCommand.ScheduleBatch(_boxes.Commands, _boxes.Hits, _minCommandsPerJob, _maxHits);
                if (_capsules.Count > 0)
                    capsuleJob = OverlapCapsuleCommand.ScheduleBatch(_capsules.Commands, _capsules.Hits, _minCommandsPerJob, _maxHits);
                if (_spheres.Count > 0)
                    sphereJob = OverlapSphereCommand.ScheduleBatch(_spheres.Commands, _spheres.Hits, _minCommandsPerJob, _maxHits);
            }
            finally
            {
                JobHandle.CombineDependencies(boxJob, capsuleJob, sphereJob).Complete();
            }
            _hasResults = true;
        }

        /// <summary>Copies the hits from Execute. A return value of -1 means the batch slot may be truncated.</summary>
        public int CopyHits(int query, Collider[] destination)
        {
            if (!_hasResults) throw new InvalidOperationException("Execute the batch before reading overlap hits.");
            if (query < 0) throw new ArgumentOutOfRangeException(nameof(query));
            int start = query / ShapeCount * _maxHits;
            switch (query % ShapeCount)
            {
                case Box: return _boxes.CopyHits(start, _maxHits, destination);
                case Capsule: return _capsules.CopyHits(start, _maxHits, destination);
                default: return _spheres.CopyHits(start, _maxHits, destination);
            }
        }

        public void Dispose()
        {
            _hasResults = false;
            _boxes.Dispose();
            _capsules.Dispose();
            _spheres.Dispose();
        }

        // ColliderHit.collider is a native instance-ID lookup per hit. The same few
        // colliders are hit every tick, and instance IDs are never reused within a
        // session, so a managed map answers repeats without crossing into native code.
        private static readonly Dictionary<int, Collider> Colliders = new(256);

        private static Collider ResolveCollider(ColliderHit hit)
        {
            int id = hit.instanceID;
            if (Colliders.TryGetValue(id, out Collider collider))
            {
                if (collider) return collider;
                Colliders.Remove(id);
                return null;
            }
            collider = hit.collider;
            if (collider) Colliders.Add(id, collider);
            return collider;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetColliderCache() => Colliders.Clear();

        private struct Buffer<T> where T : unmanaged
        {
            private NativeList<T> _commands;
            private NativeList<ColliderHit> _hits;

            public int Count => _commands.IsCreated ? _commands.Length : 0;
            public NativeArray<T> Commands => _commands.AsArray();
            public NativeArray<ColliderHit> Hits => _hits.AsArray();

            public int Add(T command)
            {
                if (!_commands.IsCreated) _commands = new NativeList<T>(Allocator.Persistent);
                int index = _commands.Length;
                _commands.Add(command);
                return index;
            }

            public void Prepare(int maxHits)
            {
                int length = checked(Count * maxHits);
                if (length == 0) return;
                if (!_hits.IsCreated) _hits = new NativeList<ColliderHit>(length, Allocator.Persistent);
                // Some commands leave empty result slots untouched. Clear the reused
                // allocation so a miss cannot expose an earlier collider instance ID.
                _hits.Clear();
                _hits.Resize(length, NativeArrayOptions.ClearMemory);
            }

            public int CopyHits(int start, int maxHits, Collider[] destination)
            {
                if (!_hits.IsCreated || (uint)start >= (uint)_hits.Length)
                    throw new ArgumentOutOfRangeException(nameof(start));
                int count = 0;
                for (int i = 0; i < maxHits; i++)
                {
                    ColliderHit hit = _hits[start + i];
                    if (hit.instanceID == 0) return count;
                    Collider collider = ResolveCollider(hit);
                    if (!collider) continue;
                    if (count == destination.Length) return -1;
                    destination[count++] = collider;
                }
                return -1;
            }

            public void Clear()
            {
                if (_commands.IsCreated) _commands.Clear();
            }

            public void Dispose()
            {
                if (_commands.IsCreated) _commands.Dispose();
                if (_hits.IsCreated) _hits.Dispose();
            }
        }
    }
}
