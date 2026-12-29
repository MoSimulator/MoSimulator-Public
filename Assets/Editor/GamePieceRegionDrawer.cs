using RobotFramework.GamePieceSystem;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Keeps the legacy inspector for an allowed region to the fields its shape actually uses, so a
/// state authored in script or in the Inspector reads the same way it does in Animation Edit Mode.
/// </summary>
[CustomPropertyDrawer(typeof(GamePieceRegion))]
internal sealed class GamePieceRegionDrawer : PropertyDrawer
{
    private const float Spacing = 2f;

    public override void OnGUI(Rect area, SerializedProperty property, GUIContent label)
    {
        using var scope = new EditorGUI.PropertyScope(area, label, property);
        var shape = property.FindPropertyRelative(nameof(GamePieceRegion.shape));
        var row = new Rect(area.x, area.y, area.width, EditorGUIUtility.singleLineHeight);
        property.isExpanded = EditorGUI.Foldout(row, property.isExpanded, scope.content, true);
        if (!property.isExpanded || shape == null) return;

        using var indent = new EditorGUI.IndentLevelScope();
        row = Next(row);
        EditorGUI.PropertyField(row, shape);
        if ((GamePieceRegionShape)shape.intValue == GamePieceRegionShape.None) return;

        row = Next(row);
        EditorGUI.PropertyField(row, property.FindPropertyRelative(nameof(GamePieceRegion.center)),
            new GUIContent("Center (in)", "Offset from the point, in inches, in the point's own axes."));
        row = Next(row);
        if ((GamePieceRegionShape)shape.intValue == GamePieceRegionShape.Box)
        {
            EditorGUI.PropertyField(row, property.FindPropertyRelative(nameof(GamePieceRegion.size)),
                new GUIContent("Size (in)", "Full size of the box, in inches."));
        }
        else
        {
            EditorGUI.PropertyField(row, property.FindPropertyRelative(nameof(GamePieceRegion.radius)),
                new GUIContent("Radius (in)", "Radius of the sphere, in inches."));
        }
    }

    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
    {
        float line = EditorGUIUtility.singleLineHeight + Spacing;
        if (!property.isExpanded) return line;
        var shape = property.FindPropertyRelative(nameof(GamePieceRegion.shape));
        int rows = shape != null && (GamePieceRegionShape)shape.intValue != GamePieceRegionShape.None ? 4 : 2;
        return line * rows;
    }

    private static Rect Next(Rect row) =>
        new(row.x, row.y + EditorGUIUtility.singleLineHeight + Spacing, row.width, row.height);
}
