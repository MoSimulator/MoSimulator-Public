using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace MoSimLib
{
    /// <summary>A persistent ray index for a caller-owned snapshot of solid box and sphere colliders.</summary>
    /// <remarks>Build from the complete set the caller intends to query. Refit individual shapes
    /// after pose, geometry, or layer changes. Rebuild when membership changes. Queries take a unit
    /// direction and report the nearest entry from outside a shape.</remarks>
    public sealed class PrimitiveRayIndex : IDisposable
    {
        public readonly struct Hit
        {
            public readonly Collider Collider;
            public readonly Vector3 Point;
            public readonly Vector3 Normal;
            public readonly float Distance;

            internal Hit(Collider collider, Vector3 point, Vector3 normal, float distance)
            {
                Collider = collider;
                Point = point;
                Normal = normal;
                Distance = distance;
            }
        }

        private readonly Collider[] _colliders;
        private readonly int[] _parents;
        private readonly int[] _leaves;
        private NativeArray<Node> _nodes;
        private NativeArray<Shape> _shapes;

        public PrimitiveRayIndex(IReadOnlyList<Collider> colliders)
        {
            if (colliders == null) throw new ArgumentNullException(nameof(colliders));
            _colliders = new Collider[colliders.Count];
            var shapes = new Shape[colliders.Count];
            var order = new int[colliders.Count];
            for (int i = 0; i < colliders.Count; i++)
            {
                var collider = colliders[i];
                if (!Supports(collider))
                    throw new ArgumentException("Every collider must be an enabled, solid box or sphere with an orthogonal transform.", nameof(colliders));
                shapes[i] = Capture(collider);
                order[i] = i;
                _colliders[i] = collider;
            }

            var nodes = new List<Node>(Math.Max(0, colliders.Count * 2 - 1));
            if (order.Length > 0) Build(nodes, shapes, order, new int[order.Length], new float[order.Length], 0, order.Length);
            _parents = new int[nodes.Count];
            _leaves = new int[order.Length];
            if (nodes.Count > 0) _parents[0] = -1;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].Shape >= 0) _leaves[nodes[i].Shape] = i;
                else
                {
                    int left = i + 1;
                    _parents[left] = i;
                    _parents[nodes[left].Escape] = i;
                }
            }
            _nodes = new NativeArray<Node>(nodes.ToArray(), Allocator.Persistent);
            try
            {
                _shapes = new NativeArray<Shape>(shapes, Allocator.Persistent);
            }
            catch
            {
                _nodes.Dispose();
                throw;
            }
        }

        public static bool Supports(Collider collider)
        {
            if (!collider || !collider.enabled || !collider.gameObject.activeInHierarchy || collider.isTrigger)
                return false;
            if (collider is BoxCollider box)
            {
                if (math.any((float3)box.size <= 0f)) return false;
            }
            else if (!(collider is SphereCollider sphere) || !(sphere.radius > 0f)) return false;
            var matrix = collider.transform.localToWorldMatrix;
            float3 x = (Vector3)matrix.GetColumn(0);
            float3 y = (Vector3)matrix.GetColumn(1);
            float3 z = (Vector3)matrix.GetColumn(2);
            if (math.lengthsq(x) < 1e-12f || math.lengthsq(y) < 1e-12f || math.lengthsq(z) < 1e-12f) return false;
            x = math.normalize(x);
            y = math.normalize(y);
            z = math.normalize(z);
            return math.abs(math.dot(x, y)) <= 1e-5f && math.abs(math.dot(x, z)) <= 1e-5f &&
                math.abs(math.dot(y, z)) <= 1e-5f;
        }

        private static Shape Capture(Collider collider)
        {
            var matrix = collider.transform.localToWorldMatrix;
            float3 axisX = (Vector3)matrix.GetColumn(0);
            float3 axisY = (Vector3)matrix.GetColumn(1);
            float3 axisZ = (Vector3)matrix.GetColumn(2);
            var scale = new float3(math.length(axisX), math.length(axisY), math.length(axisZ));
            int layer = 1 << collider.gameObject.layer;
            if (collider is SphereCollider sphere)
            {
                float radius = sphere.radius * math.cmax(scale);
                float3 center = matrix.MultiplyPoint3x4(sphere.center);
                return new Shape { Min = center - radius, Max = center + radius, Center = center,
                    Radius = radius, Layer = layer };
            }

            var box = (BoxCollider)collider;
            var axes = new float3x3(axisX / scale.x, axisY / scale.y, axisZ / scale.z);
            float3 half = (float3)box.size * scale * 0.5f;
            float3 boxCenter = matrix.MultiplyPoint3x4(box.center);
            float3 extent = math.mul(new float3x3(math.abs(axes.c0), math.abs(axes.c1), math.abs(axes.c2)), half);
            return new Shape { Min = boxCenter - extent, Max = boxCenter + extent, Center = boxCenter,
                Axes = axes, Half = half, Layer = layer,
                WorldAligned = IsCardinal(axes.c0) && IsCardinal(axes.c1) && IsCardinal(axes.c2) };
        }

        private static bool IsCardinal(float3 axis)
        {
            axis = math.abs(axis);
            return math.cmax(axis) == 1f && math.csum(axis) == 1f && math.cmin(axis) == 0f;
        }

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask, out Hit hit)
        {
            if (!_nodes.IsCreated) throw new ObjectDisposedException(nameof(PrimitiveRayIndex));
            Kernel.Trace(_nodes, _shapes, origin, direction, maxDistance, layerMask,
                out int index, out float distance, out float3 normal);
            if (index < 0)
            {
                hit = default;
                return false;
            }
            hit = new Hit(_colliders[index], origin + direction * distance, normal, distance);
            return true;
        }

        /// <summary>Refreshes one collider by its index in the input list, without rebuilding the tree.</summary>
        public void Refit(int colliderIndex)
        {
            if (!_nodes.IsCreated) throw new ObjectDisposedException(nameof(PrimitiveRayIndex));
            if ((uint)colliderIndex >= (uint)_colliders.Length) throw new ArgumentOutOfRangeException(nameof(colliderIndex));
            Collider collider = _colliders[colliderIndex];
            if (!Supports(collider)) throw new InvalidOperationException("Rebuild the index when collider membership changes.");
            Shape shape = Capture(collider);
            _shapes[colliderIndex] = shape;
            int leaf = _leaves[colliderIndex];
            Node node = _nodes[leaf];
            node.Min = shape.Min;
            node.Max = shape.Max;
            node.Layers = shape.Layer;
            node.WorldAligned = shape.WorldAligned;
            _nodes[leaf] = node;
            for (int parent = _parents[leaf]; parent >= 0; parent = _parents[parent])
            {
                Node left = _nodes[parent + 1];
                Node right = _nodes[left.Escape];
                node = _nodes[parent];
                node.Min = math.min(left.Min, right.Min);
                node.Max = math.max(left.Max, right.Max);
                node.Layers = left.Layers | right.Layers;
                _nodes[parent] = node;
            }
        }

        public void Dispose()
        {
            if (_nodes.IsCreated) _nodes.Dispose();
            if (_shapes.IsCreated) _shapes.Dispose();
        }

        private static void Build(List<Node> nodes, Shape[] shapes, int[] order, int[] sorted, float[] costs, int start, int length)
        {
            Node node = new() { Shape = -1, Min = new float3(float.PositiveInfinity),
                Max = new float3(float.NegativeInfinity) };
            for (int i = start; i < start + length; i++)
            {
                Shape shape = shapes[order[i]];
                node.Min = math.min(node.Min, shape.Min);
                node.Max = math.max(node.Max, shape.Max);
                node.Layers |= shape.Layer;
            }
            int index = nodes.Count;
            nodes.Add(default);
            if (length == 1)
            {
                node.Shape = order[start];
                node.WorldAligned = shapes[node.Shape].WorldAligned;
            }
            else
            {
                int halfLength = ChooseSplit(shapes, order, sorted, costs, start, length);
                Build(nodes, shapes, order, sorted, costs, start, halfLength);
                Build(nodes, shapes, order, sorted, costs, start + halfLength, length - halfLength);
            }
            node.Escape = nodes.Count;
            nodes[index] = node;
        }

        private static int ChooseSplit(Shape[] shapes, int[] order, int[] sorted, float[] costs, int start, int length)
        {
            float bestCost = float.PositiveInfinity;
            int split = length / 2;
            int bestAxis = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                int component = axis;
                Array.Copy(order, start, sorted, 0, length);
                Array.Sort(sorted, 0, length, Comparer<int>.Create((a, b) =>
                    shapes[a].Center[component].CompareTo(shapes[b].Center[component])));
                float3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
                for (int i = 0; i < length - 1; i++)
                {
                    Shape shape = shapes[sorted[i]];
                    min = math.min(min, shape.Min);
                    max = math.max(max, shape.Max);
                    costs[i] = (i + 1) * SurfaceArea(max - min);
                }
                min = new float3(float.PositiveInfinity);
                max = new float3(float.NegativeInfinity);
                for (int i = length - 1; i > 0; i--)
                {
                    Shape shape = shapes[sorted[i]];
                    min = math.min(min, shape.Min);
                    max = math.max(max, shape.Max);
                    float cost = costs[i - 1] + (length - i) * SurfaceArea(max - min);
                    if (cost >= bestCost) continue;
                    bestCost = cost;
                    split = i;
                    bestAxis = axis;
                }
            }
            Array.Sort(order, start, length, Comparer<int>.Create((a, b) =>
                shapes[a].Center[bestAxis].CompareTo(shapes[b].Center[bestAxis])));
            return split;
        }

        private static float SurfaceArea(float3 extent) => extent.x * extent.y + extent.y * extent.z + extent.z * extent.x;

        private struct Shape
        {
            public float3 Min, Max, Center, Half;
            public float3x3 Axes;
            public float Radius;
            public int Layer;
            public bool WorldAligned;
        }

        private struct Node
        {
            public float3 Min, Max;
            public int Layers, Escape, Shape;
            public bool WorldAligned;
        }

        [BurstCompile]
        private static class Kernel
        {
            [BurstCompile]
            public static void Trace(in NativeArray<Node> nodes, in NativeArray<Shape> shapes, in float3 origin,
                in float3 direction, float maxDistance, int mask, out int index, out float distance, out float3 normal)
            {
                index = -1;
                distance = maxDistance;
                normal = default;
                bool3 parallel = direction == 0f;
                if (maxDistance < 0f || mask == 0 || math.all(parallel)) return;
                float3 inverse = math.rcp(math.select(direction, new float3(1f), parallel));
                int cursor = 0;
                while (cursor < nodes.Length)
                {
                    Node node = nodes[cursor];
                    if ((node.Layers & mask) == 0 ||
                        !Slabs(node.Min - origin, node.Max - origin, inverse, parallel, distance,
                            out float entry, out float3 entryByAxis))
                    {
                        cursor = node.Escape;
                        continue;
                    }
                    cursor++;
                    if (node.Shape < 0) continue;
                    if (node.WorldAligned)
                    {
                        if (entry < 0f || (index >= 0 && entry >= distance)) continue;
                        normal = entryByAxis.x == entry ? new float3(direction.x < 0f ? 1f : -1f, 0f, 0f) :
                            entryByAxis.y == entry ? new float3(0f, direction.y < 0f ? 1f : -1f, 0f) :
                                new float3(0f, 0f, direction.z < 0f ? 1f : -1f);
                        index = node.Shape;
                        distance = entry;
                        continue;
                    }
                    Shape shape = shapes[node.Shape];
                    if (shape.Radius > 0f)
                    {
                        float3 toCenter = shape.Center - origin;
                        float projection = math.dot(toCenter, direction);
                        float offsetSquared = math.lengthsq(toCenter - projection * direction);
                        float chordSquared = shape.Radius * shape.Radius - offsetSquared;
                        if (chordSquared < 0f) continue;
                        entry = projection - math.sqrt(chordSquared);
                        if (entry < 0f || entry > distance || (index >= 0 && entry == distance)) continue;
                        normal = math.normalize(direction * entry - toCenter);
                        index = node.Shape;
                        distance = entry;
                        continue;
                    }
                    float3 localOrigin = math.mul(origin - shape.Center, shape.Axes);
                    float3 localDirection = math.mul(direction, shape.Axes);
                    bool3 localParallel = localDirection == 0f;
                    float3 localInverse = math.rcp(math.select(localDirection, new float3(1f), localParallel));
                    if (!Slabs(-shape.Half - localOrigin, shape.Half - localOrigin, localInverse, localParallel,
                            distance, out entry, out entryByAxis) || entry < 0f)
                        continue;
                    if (index >= 0 && entry >= distance) continue;
                    int axis = entryByAxis.x == entry ? 0 : entryByAxis.y == entry ? 1 : 2;
                    normal = shape.Axes[axis] * (localDirection[axis] < 0f ? 1f : -1f);
                    index = node.Shape;
                    distance = entry;
                }
            }

            private static bool Slabs(float3 min, float3 max, float3 inverse, bool3 parallel, float limit,
                out float entry, out float3 entries)
            {
                float3 a = min * inverse;
                float3 b = max * inverse;
                entries = math.select(math.min(a, b), new float3(float.NegativeInfinity), parallel);
                float3 exits = math.select(math.max(a, b), new float3(float.PositiveInfinity), parallel);
                entry = math.cmax(entries);
                return !(math.any(parallel & (min > 0f | max < 0f))) &&
                    math.cmin(exits) >= math.max(entry, 0f) && entry <= limit;
            }
        }
    }
}
