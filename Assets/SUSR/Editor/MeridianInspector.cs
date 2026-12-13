using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SUSR.Editor
{
    public sealed class MeridianInspector : ShaderGUI
    {
        public static void SetBlend(Material material,bool transparent)
        {
            material.SetFloat("_SrcBlend",(float)(transparent?BlendMode.SrcAlpha:BlendMode.One));
            material.SetFloat("_DstBlend",(float)(transparent?BlendMode.OneMinusSrcAlpha:BlendMode.Zero));
            material.SetFloat("_WriteDepth",transparent?0:1);
            material.SetOverrideTag("RenderType",transparent?"Transparent":"Opaque");
            material.renderQueue=(int)(transparent?RenderQueue.Transparent:RenderQueue.Geometry);
            material.SetShaderPassEnabled("ShadowCaster",!transparent);
        }

        public override void OnGUI(MaterialEditor editor,MaterialProperty[] properties)
        {
            var writeDepth=FindProperty("_WriteDepth",properties);
            EditorGUI.showMixedValue=writeDepth.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            bool transparent=EditorGUILayout.Toggle("Alpha blending",writeDepth.floatValue<.5f);
            if(EditorGUI.EndChangeCheck())
            {
                editor.RegisterPropertyChangeUndo("Change SUSR surface");
                foreach(Material material in editor.targets)SetBlend(material,transparent);
            }
            EditorGUI.showMixedValue=false;
            base.OnGUI(editor,properties);
        }
    }
}
