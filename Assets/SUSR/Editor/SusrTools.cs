using UnityEngine;
using UnityEditor;
using UnityEngine.Rendering;
using System.Collections.Generic;
using System.IO;
namespace SUSR.Editor
{
    public static class SusrTools
    {
        const string Preset="Assets/SUSR/Studio.asset";
        [MenuItem("Tools/SUSR/Activate for current quality")]
        public static void Activate(){
            var asset=AssetDatabase.LoadAssetAtPath<SusrAsset>(Preset);
            if(!asset||!asset.fallback||!asset.composite||!asset.environment)
                throw new System.InvalidOperationException("Reimport the complete SUSR package including the Studio preset.");
            if(!Application.isBatchMode && !EditorUtility.DisplayDialog("SUSR","Set Studio as Graphics default and current Quality override? Existing materials need SUSR shaders. Save a copy of your scene first.","Activate","Cancel"))return;
            GraphicsSettings.defaultRenderPipeline=asset;
            QualitySettings.renderPipeline=asset;
            AssetDatabase.SaveAssets();
            Selection.activeObject=asset;
            Debug.Log("SUSR active on "+QualitySettings.names[QualitySettings.GetQualityLevel()]);
        }
        [MenuItem("Tools/SUSR/Convert materials on selected objects")]
        public static void ConvertSelection(){
            var copies=new Dictionary<Material,Material>();
            int group=Undo.GetCurrentGroup();Undo.SetCurrentGroupName("Apply SUSR copies");
            foreach(var obj in Selection.gameObjects){
                if(EditorUtility.IsPersistent(obj))continue;
                foreach(var r in obj.GetComponentsInChildren<Renderer>(true)){
                    var array=r.sharedMaterials;bool change=false;
                    for(int i=0;i<array.Length;i++){
                        var src=array[i];if(!src)continue;
                        string name=src.shader.name;
                        if(name!="Standard" && name!="Universal Render Pipeline/Lit" && name!="HDRP/Lit")continue;
                        bool alpha=src.renderQueue>2500 || (src.HasProperty("_Surface") && src.GetFloat("_Surface")>0);
                        if(!copies.TryGetValue(src,out var copy)){
                            if(!AssetDatabase.IsValidFolder("Assets/SUSR Copies"))AssetDatabase.CreateFolder("Assets","SUSR Copies");
                            copy=new Material(Shader.Find("SUSR/Meridian")){enableInstancing=true};
                            copy.SetColor("_BaseColor",src.GetColor(name=="Standard"?"_Color":"_BaseColor"));
                            if(alpha)MeridianInspector.SetBlend(copy,true);
                            copy.SetFloat("_Metallic",src.GetFloat("_Metallic"));
                            copy.SetFloat("_Smoothness",src.GetFloat(name=="Standard"?"_Glossiness":"_Smoothness"));
                            string tex=name=="Standard"?"_MainTex":name=="HDRP/Lit"?"_BaseColorMap":"_BaseMap";
                            copy.SetTexture("_BaseMap",src.GetTexture(tex));
                            copy.SetTextureScale("_BaseMap",src.GetTextureScale(tex));
                            copy.SetTextureOffset("_BaseMap",src.GetTextureOffset(tex));
                            copy.SetTexture("_Normal",src.GetTexture(name=="HDRP/Lit"?"_NormalMap":"_BumpMap"));
                            if(src.IsKeywordEnabled("_ALPHATEST_ON")){
                                copy.SetFloat("_Cutout",1);copy.EnableKeyword("_SUSR_CLIP");
                                copy.SetFloat("_Cutoff",src.GetFloat(name=="HDRP/Lit"?"_AlphaCutoff":"_Cutoff"));
                            }
                            if(name=="HDRP/Lit" && src.GetTexture("_MaskMap")){
                                copy.SetTexture("_Mask",src.GetTexture("_MaskMap"));copy.SetFloat("_UseMask",1);
                                copy.EnableKeyword("_SUSR_MASK");copy.SetFloat("_Metallic",1);copy.SetFloat("_Smoothness",1);
                            }
                            if(name=="HDRP/Lit" || src.IsKeywordEnabled("_EMISSION"))
                                copy.SetColor("_Radiance",src.GetColor(name=="HDRP/Lit"?"_EmissiveColor":"_EmissionColor"));
                            var file=string.Join("_",src.name.Split(Path.GetInvalidFileNameChars()));
                            AssetDatabase.CreateAsset(copy,AssetDatabase.GenerateUniqueAssetPath("Assets/SUSR Copies/"+file+".mat"));
                            copies.Add(src,copy);
                        }
                        array[i]=copy;change=true;
                    }
                    if(change){
                        Undo.RecordObject(r,"Apply SUSR copies");r.sharedMaterials=array;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                    }
                }
            }
            Undo.CollapseUndoOperations(group);AssetDatabase.SaveAssets();SusrPipeline.InvalidateShadows();
            Debug.Log("SUSR material copies: "+copies.Count+". Original material assets preserved.");
        }
        [MenuItem("Tools/SUSR/Refresh sun map")]
        static void Refresh(){SusrPipeline.InvalidateShadows();SceneView.RepaintAll();}
    }
}
