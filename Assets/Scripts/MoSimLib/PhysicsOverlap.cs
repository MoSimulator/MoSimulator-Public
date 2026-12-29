using UnityEngine;

namespace MoSimLib
{
    /// <summary>Immediate overlap queries for callers that need results before the next query.</summary>
    public static class PhysicsOverlap
    {
        public static Collider[] Box(Vector3 center, Vector3 halfExtents, Quaternion rotation,
            int layerMask = Physics.AllLayers, QueryTriggerInteraction triggers = QueryTriggerInteraction.UseGlobal) =>
            Physics.OverlapBox(center, halfExtents, rotation, layerMask, triggers);

        public static int Box(Vector3 center, Vector3 halfExtents, Collider[] results, Quaternion rotation,
            int layerMask = Physics.AllLayers, QueryTriggerInteraction triggers = QueryTriggerInteraction.UseGlobal) =>
            Box(Physics.defaultPhysicsScene, center, halfExtents, results, rotation, layerMask, triggers);

        public static int Box(PhysicsScene scene, Vector3 center, Vector3 halfExtents, Collider[] results,
            Quaternion rotation, int layerMask, QueryTriggerInteraction triggers) =>
            scene.OverlapBox(center, halfExtents, results, rotation, layerMask, triggers);

        public static int Capsule(PhysicsScene scene, Vector3 start, Vector3 end, float radius, Collider[] results,
            int layerMask, QueryTriggerInteraction triggers) =>
            scene.OverlapCapsule(start, end, radius, results, layerMask, triggers);

        public static bool AnyBox(Vector3 center, Vector3 halfExtents, Quaternion rotation, int layerMask,
            QueryTriggerInteraction triggers = QueryTriggerInteraction.UseGlobal) =>
            Physics.CheckBox(center, halfExtents, rotation, layerMask, triggers);

        public static bool AnyCapsule(Vector3 start, Vector3 end, float radius, int layerMask,
            QueryTriggerInteraction triggers = QueryTriggerInteraction.UseGlobal) =>
            Physics.CheckCapsule(start, end, radius, layerMask, triggers);
    }
}
