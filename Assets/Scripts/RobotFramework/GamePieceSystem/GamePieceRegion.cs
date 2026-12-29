using System;
using UnityEngine;

namespace RobotFramework.GamePieceSystem
{
    /// <summary>The volume an animation point accepts a game piece anywhere inside.</summary>
    public enum GamePieceRegionShape
    {
        /// <summary>No region. The piece targets the point exactly, as it always has.</summary>
        None = 0,

        /// <summary>A sphere of <see cref="GamePieceRegion.radius"/> around the point.</summary>
        Sphere = 1,

        /// <summary>A box of <see cref="GamePieceRegion.size"/> in the point's local axes.</summary>
        Box = 2,
    }

    /// <summary>
    /// An optional region around an animation point that the game piece is allowed to sit anywhere
    /// inside of. With no region (the default) a piece drives to the exact point, which is the
    /// behaviour every existing mod gets. With a region the piece only travels as far as the nearest
    /// allowed spot, so a piece that already sits inside the volume stays where it is instead of
    /// sliding to one shared position.
    /// </summary>
    /// <remarks>
    /// Distances are in inches, matching <see cref="GamePieceState.stateMoveSpeed"/>. The region
    /// follows the point's position and rotation; the point's scale is deliberately ignored so a
    /// scaled mechanism cannot silently resize the authored volume.
    /// </remarks>
    [Serializable]
    public struct GamePieceRegion
    {
        /// <summary>Inches to Unity metres, the conversion the rest of the animation system uses.</summary>
        public const float InchesToMeters = 0.0254f;

        [Tooltip("The shape of the allowed region. None keeps the exact-point behaviour.")]
        public GamePieceRegionShape shape;

        [Tooltip("Offset of the region from the point, in inches, in the point's local axes.")]
        public Vector3 center;

        [Tooltip("Full size of the box region, in inches, in the point's local axes.")]
        public Vector3 size;

        [Tooltip("Radius of the sphere region, in inches.")]
        public float radius;

        /// <summary>True when this region actually constrains anything.</summary>
        public bool IsSet => shape != GamePieceRegionShape.None;

        /// <summary>A box region of the given full size, both in inches.</summary>
        public static GamePieceRegion FromBox(Vector3 sizeInches, Vector3 centerInches = default) => new()
        {
            shape = GamePieceRegionShape.Box,
            size = new Vector3(Mathf.Abs(sizeInches.x), Mathf.Abs(sizeInches.y), Mathf.Abs(sizeInches.z)),
            center = centerInches,
        };

        /// <summary>A sphere region of the given radius, both in inches.</summary>
        public static GamePieceRegion FromSphere(float radiusInches, Vector3 centerInches = default) => new()
        {
            shape = GamePieceRegionShape.Sphere,
            radius = Mathf.Abs(radiusInches),
            center = centerInches,
        };

        /// <summary>The exact-point behaviour, for clearing a region that was set elsewhere.</summary>
        public static GamePieceRegion None => default;

        /// <summary>World position of the region's middle, which is the point itself when unoffset.</summary>
        public Vector3 ResolveCenter(Transform target)
        {
            if (!target) return Vector3.zero;
            if (!IsSet) return target.position;
            return target.position + target.rotation * (center * InchesToMeters);
        }

        /// <summary>
        /// The allowed position closest to <paramref name="worldPosition"/>. Returns the point itself
        /// when no region is set, so callers need no special case.
        /// </summary>
        public Vector3 Clamp(Transform target, Vector3 worldPosition)
        {
            if (!target) return worldPosition;
            if (!IsSet) return target.position;

            var middle = ResolveCenter(target);
            var local = Quaternion.Inverse(target.rotation) * (worldPosition - middle);

            switch (shape)
            {
                case GamePieceRegionShape.Box:
                    var half = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)) *
                               (0.5f * InchesToMeters);
                    local = new Vector3(
                        Mathf.Clamp(local.x, -half.x, half.x),
                        Mathf.Clamp(local.y, -half.y, half.y),
                        Mathf.Clamp(local.z, -half.z, half.z));
                    break;

                case GamePieceRegionShape.Sphere:
                    float reach = Mathf.Abs(radius) * InchesToMeters;
                    if (local.magnitude > reach) local = local.normalized * reach;
                    break;
            }

            return middle + target.rotation * local;
        }

        /// <summary>True when the world position is already somewhere the point allows.</summary>
        public bool Contains(Transform target, Vector3 worldPosition)
        {
            if (!target) return false;
            if (!IsSet) return (worldPosition - target.position).sqrMagnitude <= 0f;
            return (Clamp(target, worldPosition) - worldPosition).sqrMagnitude <= 1e-10f;
        }
    }
}
