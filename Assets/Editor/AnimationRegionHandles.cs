using RobotFramework.GamePieceSystem;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

/// <summary>Scene view drawing and dragging for an animation point's allowed region.</summary>
internal static class AnimationRegionHandles
{
    private static readonly BoxBoundsHandle Box = new() { handleColor = Color.white, wireframeColor = Color.white };
    private static readonly SphereBoundsHandle Sphere = new() { handleColor = Color.white, wireframeColor = Color.white };

    /// <summary>Read-only outline, for every point the overlay shows.</summary>
    internal static void Draw(Transform target, GamePieceRegion region)
    {
        if (!target || !region.IsSet || Event.current.type != EventType.Repaint) return;
        using var scope = new Handles.DrawingScope(Handles.color, Frame(target));
        switch (region.shape)
        {
            case GamePieceRegionShape.Box:
                Handles.DrawWireCube(Center(region), Size(region));
                break;
            case GamePieceRegionShape.Sphere:
                Handles.DrawWireDisc(Center(region), Vector3.up, Radius(region));
                Handles.DrawWireDisc(Center(region), Vector3.right, Radius(region));
                Handles.DrawWireDisc(Center(region), Vector3.forward, Radius(region));
                break;
        }
    }

    /// <summary>
    /// Draggable face or radius handles for the selected point. Returns true when the drag changed
    /// the region, with the new value in <paramref name="region"/>.
    /// </summary>
    internal static bool Edit(Transform target, ref GamePieceRegion region)
    {
        if (!target || !region.IsSet) return false;
        using var scope = new Handles.DrawingScope(Handles.color, Frame(target));
        EditorGUI.BeginChangeCheck();
        var center = Center(region);
        Vector3 size;
        float radius;
        switch (region.shape)
        {
            case GamePieceRegionShape.Box:
                Box.center = center;
                Box.size = Size(region);
                Box.DrawHandle();
                center = Box.center;
                size = Box.size;
                radius = region.radius;
                break;
            case GamePieceRegionShape.Sphere:
                Sphere.center = center;
                Sphere.radius = Radius(region);
                Sphere.DrawHandle();
                center = Sphere.center;
                radius = Sphere.radius / GamePieceRegion.InchesToMeters;
                size = region.size;
                break;
            default:
                return false;
        }

        if (!EditorGUI.EndChangeCheck()) return false;
        region.center = center / GamePieceRegion.InchesToMeters;
        region.size = region.shape == GamePieceRegionShape.Box ? size / GamePieceRegion.InchesToMeters : size;
        region.radius = radius;
        return true;
    }

    // The point's own position and rotation, deliberately without its scale, matching the runtime.
    private static Matrix4x4 Frame(Transform target) =>
        Matrix4x4.TRS(target.position, target.rotation, Vector3.one);

    private static Vector3 Center(GamePieceRegion region) => region.center * GamePieceRegion.InchesToMeters;

    private static Vector3 Size(GamePieceRegion region) => new(
        Mathf.Abs(region.size.x) * GamePieceRegion.InchesToMeters,
        Mathf.Abs(region.size.y) * GamePieceRegion.InchesToMeters,
        Mathf.Abs(region.size.z) * GamePieceRegion.InchesToMeters);

    private static float Radius(GamePieceRegion region) => Mathf.Abs(region.radius) * GamePieceRegion.InchesToMeters;
}
