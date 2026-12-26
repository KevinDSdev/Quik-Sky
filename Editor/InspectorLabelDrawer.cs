using UnityEditor;
using UnityEngine;

namespace PhysicalAtmosphere.Editor
{
    [CustomPropertyDrawer(typeof(InspectorLabelAttribute))]
    public sealed class InspectorLabelDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            var attr = (InspectorLabelAttribute)attribute;
            label.text = attr.Label;
            EditorGUI.PropertyField(position, property, label, true);
        }
    }
}
