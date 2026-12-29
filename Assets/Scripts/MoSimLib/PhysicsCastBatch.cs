using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace MoSimLib
{
    /// <summary>
    /// Reuses cast command and hit buffers across mixed batches. Each command queries its
    /// supplied physics scene and returns native hit geometry, including the normal.
    /// </summary>
    /// <remarks>
    /// Use from the main thread. Cast directions must be normalized. The caller owns transform
    /// synchronization and must complete the batch before changing or simulating queried scenes.
    /// </remarks>
    public sealed class PhysicsCastBatch : IDisposable
    {
        private enum State { Collecting, Scheduled, Completed, Disposed }
        private enum Shape { Ray, Box, Sphere, Capsule }

        private readonly List<(Shape Shape, int Slot)> _casts = new();
        private CastBuffer<RaycastCommand> _rays;
        private CastBuffer<BoxcastCommand> _boxes;
        private CastBuffer<SpherecastCommand> _spheres;
        private CastBuffer<CapsulecastCommand> _capsules;
        private JobHandle _jobs;
        private State _state;

        public PhysicsCastBatch(int maxHits = 1)
        {
            if (maxHits < 1) throw new ArgumentOutOfRangeException(nameof(maxHits));
            MaxHits = maxHits;
        }

        public int MaxHits { get; }
        public int Count => _casts.Count;

        public int AddRay(PhysicsScene scene, Vector3 origin, Vector3 direction, float distance,
            QueryParameters query)
        {
            RequireState(State.Collecting);
            return Add(Shape.Ray, _rays.Add(new RaycastCommand(scene, origin, direction, query, distance)));
        }

        public int AddBox(PhysicsScene scene, Vector3 center, Vector3 halfExtents, Quaternion rotation,
            Vector3 direction, float distance, QueryParameters query)
        {
            RequireState(State.Collecting);
            return Add(Shape.Box,
                _boxes.Add(new BoxcastCommand(scene, center, halfExtents, rotation, direction, query, distance)));
        }

        public int AddSphere(PhysicsScene scene, Vector3 origin, float radius, Vector3 direction,
            float distance, QueryParameters query)
        {
            RequireState(State.Collecting);
            return Add(Shape.Sphere,
                _spheres.Add(new SpherecastCommand(scene, origin, radius, direction, query, distance)));
        }

        public int AddCapsule(PhysicsScene scene, Vector3 point1, Vector3 point2, float radius,
            Vector3 direction, float distance, QueryParameters query)
        {
            RequireState(State.Collecting);
            return Add(Shape.Capsule,
                _capsules.Add(new CapsulecastCommand(scene, point1, point2, radius, direction, query, distance)));
        }

        /// <summary>
        /// Schedules one job batch per populated shape. Synchronize dirty transforms before
        /// calling when those changes must be visible to the queries.
        /// </summary>
        public JobHandle Schedule(int minCommandsPerJob = 8, JobHandle dependency = default)
        {
            RequireState(State.Collecting);
            if (minCommandsPerJob < 1) throw new ArgumentOutOfRangeException(nameof(minCommandsPerJob));

            _rays.PrepareResults(MaxHits);
            _boxes.PrepareResults(MaxHits);
            _spheres.PrepareResults(MaxHits);
            _capsules.PrepareResults(MaxHits);

            _state = State.Scheduled;
            _jobs = dependency;
            bool scheduled = false;
            if (_rays.Count != 0)
                Track(RaycastCommand.ScheduleBatch(_rays.Commands, _rays.Results, minCommandsPerJob, MaxHits, dependency),
                    ref scheduled);
            if (_boxes.Count != 0)
                Track(BoxcastCommand.ScheduleBatch(_boxes.Commands, _boxes.Results, minCommandsPerJob, MaxHits, dependency),
                    ref scheduled);
            if (_spheres.Count != 0)
                Track(SpherecastCommand.ScheduleBatch(_spheres.Commands, _spheres.Results, minCommandsPerJob, MaxHits, dependency),
                    ref scheduled);
            if (_capsules.Count != 0)
                Track(CapsulecastCommand.ScheduleBatch(_capsules.Commands, _capsules.Results, minCommandsPerJob, MaxHits, dependency),
                    ref scheduled);
            return _jobs;
        }

        public void Complete()
        {
            if (_state == State.Completed) return;
            RequireState(State.Scheduled);
            _jobs.Complete();
            _jobs = default;
            _state = State.Completed;
        }

        /// <summary>
        /// Gets the requested valid hit after completion. The hit order within a cast is
        /// the native query order. The order of casts is the order in which they were added.
        /// </summary>
        public bool TryGetHit(int castIndex, int hitIndex, out RaycastHit hit)
        {
            RequireState(State.Completed);
            if ((uint)castIndex >= (uint)_casts.Count) throw new ArgumentOutOfRangeException(nameof(castIndex));
            if ((uint)hitIndex >= (uint)MaxHits) throw new ArgumentOutOfRangeException(nameof(hitIndex));

            var (shape, slot) = _casts[castIndex];
            int start = slot * MaxHits;
            switch (shape)
            {
                case Shape.Ray: return _rays.TryGetHit(start, hitIndex, out hit);
                case Shape.Box: return _boxes.TryGetHit(start, hitIndex, out hit);
                case Shape.Sphere: return _spheres.TryGetHit(start, hitIndex, out hit);
                case Shape.Capsule: return _capsules.TryGetHit(start, hitIndex, out hit);
                default: throw new InvalidOperationException();
            }
        }

        /// <summary>Discards commands and results while retaining capacity for the next batch.</summary>
        public void Clear()
        {
            if (_state != State.Completed) RequireState(State.Collecting);
            _casts.Clear();
            _rays.Clear();
            _boxes.Clear();
            _spheres.Clear();
            _capsules.Clear();
            _state = State.Collecting;
        }

        public void Dispose()
        {
            if (_state == State.Disposed) return;
            if (_state == State.Scheduled) Complete();
            _rays.Dispose();
            _boxes.Dispose();
            _spheres.Dispose();
            _capsules.Dispose();
            _casts.Clear();
            _state = State.Disposed;
        }

        private int Add(Shape shape, int slot)
        {
            int index = _casts.Count;
            _casts.Add((shape, slot));
            return index;
        }

        private void Track(JobHandle job, ref bool scheduled)
        {
            _jobs = scheduled ? JobHandle.CombineDependencies(_jobs, job) : job;
            scheduled = true;
        }

        private void RequireState(State expected)
        {
            if (_state == expected) return;
            if (_state == State.Disposed) throw new ObjectDisposedException(nameof(PhysicsCastBatch));
            throw new InvalidOperationException($"Cast batch must be {expected}. Current state is {_state}.");
        }

        private struct CastBuffer<T> where T : unmanaged
        {
            private NativeList<T> _commands;
            private NativeList<RaycastHit> _results;

            public int Count => _commands.IsCreated ? _commands.Length : 0;
            public NativeArray<T> Commands => _commands.AsArray();
            public NativeArray<RaycastHit> Results => _results.AsArray();

            public int Add(T command)
            {
                if (!_commands.IsCreated) _commands = new NativeList<T>(Allocator.Persistent);
                int index = _commands.Length;
                _commands.Add(command);
                return index;
            }

            public void PrepareResults(int maxHits)
            {
                int length = checked(Count * maxHits);
                if (length == 0) return;
                if (!_results.IsCreated) _results = new NativeList<RaycastHit>(length, Allocator.Persistent);
                _results.ResizeUninitialized(length);
            }

            public bool TryGetHit(int start, int hitIndex, out RaycastHit hit)
            {
                // The query writes only the first unused slot. Later slots can retain a
                // valid-looking hit from a prior batch.
                for (int i = 0; i <= hitIndex; i++)
                {
                    hit = _results[start + i];
                    if (hit.colliderInstanceID != 0)
                    {
                        if (i == hitIndex) return true;
                        continue;
                    }
                    break;
                }
                hit = default;
                return false;
            }

            public void Clear()
            {
                if (_commands.IsCreated) _commands.Clear();
            }

            public void Dispose()
            {
                if (_commands.IsCreated) _commands.Dispose();
                if (_results.IsCreated) _results.Dispose();
            }
        }
    }
}
