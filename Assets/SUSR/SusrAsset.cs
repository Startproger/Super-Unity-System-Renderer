using UnityEngine;
using UnityEngine.Rendering;
namespace SUSR
{
    [CreateAssetMenu(menuName="Rendering/SUSR Pipeline")]
    public sealed class SusrAsset : RenderPipelineAsset<SusrPipeline>
    {
        public Shader composite;
        public Material fallback;
        public override Shader defaultShader => fallback ? fallback.shader : Shader.Find("SUSR/Meridian");
        public override Material defaultMaterial => fallback;
        public Cubemap environment;
        [Header("Sun вЂў orthographic shadow volume")]
        public Vector3 shadowCenter = new Vector3(0,3,3);
        [Range(4,120)] public float shadowRadius = 20;
        public enum MapSize { Low=512, Medium=1024, High=2048, Ultra=4096 }
        public MapSize resolution = MapSize.High;
        [Range(0,0.15f)]public float bias=.028f;
        [Tooltip("Only if all casters are stationary, or call SusrPipeline.InvalidateShadows when a caster changes.")]
        public bool cacheStaticCasters;
        public bool softShadows=true;
        [Header("Lighting")]
        [Range(0,512)] public int pointBudget=512;
        public bool clustered=true;
        [Range(0,64)] public int localShadowFaces=16;
        public MapSize localAtlas=MapSize.High;
        [Range(5,250)] public float shadowDistance=65;
        [Tooltip("Use two camera-relative cascades instead of the fixed static sun volume.")]
        public bool cascades=true;
        public bool sceneProbes;
        public bool bakedLighting;
        [Range(.5f,1)] public float renderScale=1;
        [Range(0,1)] public float shaftIntensity;
        [Range(0,2)]public float ambient=.48f;
        [Range(0,.1f)]public float haze=.007f;
        public Color horizon=new Color(.5f,.65f,.8f);
        [Header("Lens")]
        [Range(-4,4)]public float exposure=0;
        [Range(0,1)]public float bloom=.21f;
        [Range(.2f,5)]public float threshold=1;
        [Range(0,1)]public float contactAO=.54f;
        [Tooltip("Zero selects the inexpensive contact filter. Positive values specify the SSAO radius in scene units.")]
        [Range(0,3)] public float occlusionRadius;
        [Range(0,2)] public float saturation=.96f;
        [Range(.5f,1.5f)] public float contrast=1;
        [Range(0,1)] public float vignette;
        [Header("Anti-aliasing")]
        [Tooltip("Master switch for smoothing. Turn off for a raw comparison.")]
        public bool edgeSmoothing=true;
        public enum Sampling { Spatial=1, MSAA2x=2, MSAA4x=4, Temporal=8 }
        [Tooltip("MSAA requires Allow MSAA on the camera. Unsupported targets fall back to spatial filtering.")]
        public Sampling sampling=Sampling.MSAA4x;
        [Tooltip("Reduce sparkling highlights on fine surface details.")]
        [Range(0,.5f)] public float specularFilter=.12f;
        [Range(0,.95f)] public float temporalWeight=.83f;
        [Header("Screen space reflections")]
        [Range(0,1)] public float reflections;
        [Range(6,48)] public int reflectionSteps=20;
        [Range(2,60)] public float reflectionRange=16;
        [Header("Local lights")]
        public bool filterLocalShadows;
        protected override RenderPipeline CreatePipeline(){
            if(!composite)composite=Shader.Find("Hidden/SUSR/Lens");
            return new SusrPipeline(this);
        }
#if UNITY_EDITOR
        protected override void OnValidate(){
            SusrPipeline.InvalidateShadows();base.OnValidate();
        }
#endif
    }
}
