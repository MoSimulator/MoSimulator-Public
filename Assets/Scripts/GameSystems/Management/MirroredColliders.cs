using System.Linq;
using UnityEngine;

namespace GameSystems.Management
{
    /// <summary>
    /// PhysX has no box, sphere or capsule with a negative scale. Under a mirrored (negatively scaled) parent, Unity
    /// forces such a collider's size positive and logs three warning lines every time it is created, which on a
    /// mirrored robot is every spawn. This gives each one that sits on an object of its own a positive scale again by
    /// negating its own X scale and centre. That leaves the shape exactly where it was, and it is the shape PhysX was
    /// already using, so collisions, mass and inertia do not change. A collider sharing its object with a model or with
    /// children is left alone, since flipping it would flip those too.
    /// </summary>
    public static class MirroredColliders
    {
        /// <summary>Unflips the colliders under <paramref name="root"/> and returns how many objects changed.</summary>
        public static int Unflip(GameObject root)
        {
            if (!root)
            {
                return 0;
            }
#if UNITY_EDITOR
            // Changing a project asset here would change it on disk; those are fixed in the project instead.
            if (UnityEditor.AssetDatabase.Contains(root))
            {
                return 0;
            }
#endif
            var changed = 0;
            var owners = root.GetComponentsInChildren<Collider>(true)
                .Where(collider => collider is BoxCollider or SphereCollider or CapsuleCollider)
                .Select(collider => collider.transform)
                .Distinct()
                .ToList();
            foreach (var owner in owners)
            {
                if (owner.localToWorldMatrix.determinant >= 0 || owner.childCount > 0 ||
                    owner.GetComponents<Component>().Any(component => component is not Transform and not Collider))
                {
                    continue;
                }

                var scale = owner.localScale;
                owner.localScale = new Vector3(-scale.x, scale.y, scale.z);
                foreach (var collider in owner.GetComponents<Collider>())
                {
                    switch (collider)
                    {
                        case BoxCollider box:
                            box.center = Mirror(box.center);
                            break;
                        case SphereCollider sphere:
                            sphere.center = Mirror(sphere.center);
                            break;
                        case CapsuleCollider capsule:
                            capsule.center = Mirror(capsule.center);
                            break;
                    }
                }

                changed++;
            }

            return changed;
        }

        private static Vector3 Mirror(Vector3 point) => new(-point.x, point.y, point.z);
    }
}
