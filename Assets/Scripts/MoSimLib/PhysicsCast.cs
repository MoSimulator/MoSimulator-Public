using UnityEngine;

namespace MoSimLib
{
    /// <summary>
    /// Filtered synchronous casts for queries whose results are needed immediately.
    /// </summary>
    /// <remarks>
    /// Each cast uses the supplied scene's single-hit query first, with its shape-specific
    /// initial-overlap behavior. If the filter rejects the hit, a second query searches the
    /// hits that fit in the caller's scratch array. Colliders at the same distance may be
    /// returned in either order. Use a multi-hit scene query directly if the result must
    /// include every initial overlap.
    /// </remarks>
    public static class PhysicsCast
    {
        public static bool Ray(PhysicsScene scene, Vector3 origin, Vector3 direction, float distance, int layerMask,
            QueryTriggerInteraction triggers, out RaycastHit hit) =>
            scene.Raycast(origin, direction, out hit, distance, layerMask, triggers);

        public static bool AnyRay(PhysicsScene scene, Vector3 origin, Vector3 direction, float distance, int layerMask,
            QueryTriggerInteraction triggers = QueryTriggerInteraction.UseGlobal) =>
            scene.Raycast(origin, direction, distance, layerMask, triggers);

        public static int RayHits(PhysicsScene scene, Vector3 origin, Vector3 direction, float distance, int layerMask,
            QueryTriggerInteraction triggers, RaycastHit[] results) =>
            scene.Raycast(origin, direction, results, distance, layerMask, triggers);

        public static bool Ray(Collider collider, Ray ray, float distance, out RaycastHit hit) =>
            collider.Raycast(ray, out hit, distance);

        public static bool Box(PhysicsScene scene, Vector3 center, Vector3 halfExtents, Quaternion rotation,
            Vector3 direction, float distance, int layerMask, QueryTriggerInteraction triggers, out RaycastHit hit) =>
            scene.BoxCast(center, halfExtents, direction, out hit, rotation, distance, layerMask, triggers);

        public interface IHitFilter<TResult>
        {
            /// <summary>Returns whether the native hit is usable and produces its result.</summary>
            /// <remarks>The same hit can be offered again during multi-hit fallback.</remarks>
            bool TryAccept(RaycastHit hit, out TResult result);
        }

        public static bool Ray<TFilter, TResult>(PhysicsScene scene, Vector3 origin, Vector3 direction,
            float distance, int layerMask, QueryTriggerInteraction triggers, RaycastHit[] scratch,
            TFilter filter, out TResult result)
            where TFilter : struct, IHitFilter<TResult>
        {
            if (!Ray(scene, origin, direction, distance, layerMask, triggers, out RaycastHit hit))
            {
                result = default;
                return false;
            }

            if (filter.TryAccept(hit, out result)) return true;
            int count = RayHits(scene, origin, direction, distance, layerMask, triggers, scratch);
            return ClosestAccepted(scratch, count, hit, filter, out result);
        }

        public static bool Box<TFilter, TResult>(PhysicsScene scene, Vector3 center, Vector3 halfExtents,
            Quaternion rotation, Vector3 direction, float distance, int layerMask,
            QueryTriggerInteraction triggers, RaycastHit[] scratch, TFilter filter, out TResult result)
            where TFilter : struct, IHitFilter<TResult>
        {
            if (!Box(scene, center, halfExtents, rotation, direction, distance, layerMask, triggers, out RaycastHit hit))
            {
                result = default;
                return false;
            }

            if (filter.TryAccept(hit, out result)) return true;
            // The non-allocating sweep overload receives a unit direction.
            int count = scene.BoxCast(center, halfExtents, direction / direction.magnitude, scratch,
                rotation, distance, layerMask, triggers);
            return ClosestAccepted(scratch, count, hit, filter, out result);
        }

        public static bool Sphere<TFilter, TResult>(PhysicsScene scene, Vector3 origin, float radius,
            Vector3 direction, float distance, int layerMask, QueryTriggerInteraction triggers,
            RaycastHit[] scratch, TFilter filter, out TResult result)
            where TFilter : struct, IHitFilter<TResult>
        {
            if (!scene.SphereCast(origin, radius, direction, out RaycastHit hit, distance, layerMask, triggers))
            {
                result = default;
                return false;
            }

            if (filter.TryAccept(hit, out result)) return true;
            int count = scene.SphereCast(origin, radius, direction / direction.magnitude, scratch,
                distance, layerMask, triggers);
            return ClosestAccepted(scratch, count, hit, filter, out result);
        }

        public static bool Capsule<TFilter, TResult>(PhysicsScene scene, Vector3 point1, Vector3 point2,
            float radius, Vector3 direction, float distance, int layerMask, QueryTriggerInteraction triggers,
            RaycastHit[] scratch, TFilter filter, out TResult result)
            where TFilter : struct, IHitFilter<TResult>
        {
            if (!scene.CapsuleCast(point1, point2, radius, direction, out RaycastHit hit, distance, layerMask, triggers))
            {
                result = default;
                return false;
            }

            if (filter.TryAccept(hit, out result)) return true;
            int count = scene.CapsuleCast(point1, point2, radius, direction / direction.magnitude, scratch,
                distance, layerMask, triggers);
            return ClosestAccepted(scratch, count, hit, filter, out result);
        }

        private static bool ClosestAccepted<TFilter, TResult>(
            RaycastHit[] hits, int count, in RaycastHit rejected, TFilter filter, out TResult result)
            where TFilter : struct, IHitFilter<TResult>
        {
            result = default;
            float closest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hits[i];
                if (!(hit.distance < closest) || SameHit(hit, rejected) ||
                    !filter.TryAccept(hit, out TResult accepted)) continue;
                closest = hit.distance;
                result = accepted;
            }
            return closest < float.PositiveInfinity;
        }

        // The multi-hit fallback normally returns the single-hit query's rejected hit
        // again. Filters see only the hit, so an identical one cannot be accepted and
        // its collider lookup can be skipped. Shapes whose initial-overlap report
        // differs between the two queries do not compare equal and are still offered.
        private static bool SameHit(in RaycastHit a, in RaycastHit b) =>
            a.colliderInstanceID == b.colliderInstanceID && a.distance == b.distance &&
            a.normal.Equals(b.normal) && a.point.Equals(b.point);
    }
}
