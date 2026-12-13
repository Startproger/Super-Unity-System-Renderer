using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SUSR
{
    public sealed class SusrPipeline : RenderPipeline
    {
        readonly SusrAsset cfg;
        readonly Material fx;
        readonly Camera sunView;
        readonly CommandBuffer cmd=new CommandBuffer{name="SUSR • Meridian"};
        readonly LightGrid grid=new LightGrid();
        readonly ShadowAtlas atlas=new ShadowAtlas();
        public static int VisibleLights {get;private set;}
        public static int ActiveLights {get;private set;}
        public static int AtlasFaces {get;private set;}
        public static int RequestedFaces {get;private set;}
        internal static void ReleaseTexture(RenderTexture texture)=>Destroy(texture);
        readonly bool oldLinear;
        static readonly int hdr=Shader.PropertyToID("_SusrHdr"), depth=Shader.PropertyToID("_SusrDepth"),
            bright=Shader.PropertyToID("_SusrBright"), blur=Shader.PropertyToID("_SusrBlur");
        static readonly ShaderTagId litTag=new ShaderTagId("SusrLit"),shadowTag=new ShaderTagId("ShadowCaster");
        RenderTexture shadow;
        Matrix4x4 lastVP;
        int lastMask;
        static uint revision;
        uint mapRevision;
        public static void InvalidateShadows(){unchecked{revision++;}}
        public SusrPipeline(SusrAsset asset)
        {
            cfg=asset;
            if(Application.isPlaying){
                foreach(var arg in System.Environment.GetCommandLineArgs()){
                    if(arg=="-uncached")cfg.cacheStaticCasters=false;
                    if(arg=="-economy"){cfg.edgeSmoothing=false;cfg.contactAO=0;cfg.softShadows=false;cfg.resolution=SusrAsset.MapSize.Medium;}
                }
            }
            oldLinear=GraphicsSettings.lightsUseLinearIntensity;
            GraphicsSettings.lightsUseLinearIntensity=true;
            fx=new Material(cfg.composite){hideFlags=HideFlags.HideAndDontSave};
            var go=new GameObject("SUSR • sun frustum"){hideFlags=HideFlags.HideAndDontSave};
            sunView=go.AddComponent<Camera>();sunView.enabled=false;sunView.orthographic=true;
            sunView.useOcclusionCulling=false;sunView.aspect=1;
        }
        static void Destroy(Object obj)
        {
            if(!obj)return;
            if(Application.isPlaying)Object.Destroy(obj);else Object.DestroyImmediate(obj);
        }
        protected override void Dispose(bool disposing)
        {
            GraphicsSettings.lightsUseLinearIntensity=oldLinear;
            if(sunView)Destroy(sunView.gameObject);
            grid.Dispose();
            atlas.Dispose();
            Destroy(shadow);Destroy(fx);cmd.Release();
            base.Dispose(disposing);
        }
        void Flush(ScriptableRenderContext ctx){ctx.ExecuteCommandBuffer(cmd);cmd.Clear();}
        void Draw(ScriptableRenderContext ctx,Camera cam,CullingResults culled,ShaderTagId tag,bool transparent=false)
        {
            var sort=new SortingSettings(cam){criteria=transparent?SortingCriteria.CommonTransparent:SortingCriteria.CommonOpaque};
            var settings=new DrawingSettings(tag,sort){enableInstancing=true,perObjectData=PerObjectData.None};
            if(tag==litTag)
            {
                if(cfg.sceneProbes)settings.perObjectData|=PerObjectData.ReflectionProbes|PerObjectData.LightProbe;
                if(cfg.bakedLighting)settings.perObjectData|=PerObjectData.Lightmaps|PerObjectData.LightProbe;
            }
            var filter=new FilteringSettings(transparent?RenderQueueRange.transparent:RenderQueueRange.opaque,cam.cullingMask);
            if(tag==shadowTag)filter.renderingLayerMask=1;
            var parameters=new RendererListParams(culled,settings,filter);
            var list=ctx.CreateRendererList(ref parameters);
            cmd.DrawRendererList(list);
        }
        bool Shadow(ScriptableRenderContext ctx,Light sun,Camera cam)
        {
            if(!sun||sun.shadows==LightShadows.None)return false;
            int res=(int)cfg.resolution;
            float radius=cfg.shadowRadius;
            sunView.transform.SetPositionAndRotation(cfg.shadowCenter-sun.transform.forward*radius*2,sun.transform.rotation);
            sunView.nearClipPlane=.01f;sunView.farClipPlane=radius*4;sunView.orthographicSize=radius;
            sunView.cullingMask=cam.cullingMask & sun.cullingMask;
            var view=sunView.worldToCameraMatrix;
            var proj=sunView.projectionMatrix;
            var vp=proj*view;
            bool fresh=!shadow || !shadow.IsCreated() || shadow.width!=res;
            if(fresh){
                Destroy(shadow);
                shadow=new RenderTexture(res,res,16,RenderTextureFormat.Shadowmap,RenderTextureReadWrite.Linear){
                    name="SUSR • directional depth",hideFlags=HideFlags.HideAndDontSave,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
                shadow.Create();
            }
            cmd.SetGlobalMatrix("_SunVP",vp);
            cmd.SetGlobalTexture("_SunMap",shadow);
            cmd.SetGlobalVector("_ShadowParams",new Vector4(1f/res,cfg.bias/(4*radius),sun.shadowStrength,cfg.softShadows?1:0));
            if(Application.isPlaying && !fresh && cfg.cacheStaticCasters && vp==lastVP && mapRevision==revision && sunView.cullingMask==lastMask)return true;
            if(!sunView.TryGetCullingParameters(out var p))return false;
            p.cullingOptions=CullingOptions.None;
            var culled=ctx.Cull(ref p);
            cmd.BeginSample("SUSR.SunDepth");
            cmd.SetGlobalMatrix("_SunGPU",GL.GetGPUProjectionMatrix(proj,true)*view);
            cmd.SetRenderTarget(shadow);
            cmd.ClearRenderTarget(true,false,Color.white);
            Draw(ctx,sunView,culled,shadowTag);
            cmd.EndSample("SUSR.SunDepth");Flush(ctx);
            lastVP=vp;lastMask=sunView.cullingMask;mapRevision=revision;
            return true;
        }
        void RenderOne(ScriptableRenderContext ctx,Camera cam)
        {
#if UNITY_EDITOR
            if(cam.cameraType==CameraType.SceneView)ScriptableRenderContext.EmitWorldGeometryForSceneView(cam);
#endif
            if(!cam.TryGetCullingParameters(out var p))return;
            p.maximumVisibleLights=1024;
            p.shadowDistance=Mathf.Min(cfg.shadowDistance,cam.farClipPlane);
            p.cullingOptions|=CullingOptions.ShadowCasters;
            var cull=ctx.Cull(ref p);
            var sun=grid.Gather(cam,cull,cfg,cmd);
            bool hasSun=sun && sun.shadows!=LightShadows.None;
            bool shadowed=atlas.Render(ctx,cmd,cull,grid,cfg,hasSun && cfg.cascades);
            if(hasSun && !cfg.cascades)shadowed=Shadow(ctx,sun,cam);
            grid.Upload(cmd,cfg.clustered,grid.Count<=8 && atlas.Used==0 && !cfg.cascades);
            VisibleLights=grid.Visible;
            ActiveLights=grid.Count;
            AtlasFaces=atlas.Used;
            RequestedFaces=atlas.Requested;
            cmd.SetGlobalMatrix("_GridVP",cam.projectionMatrix*cam.worldToCameraMatrix);
            cmd.SetGlobalTexture("_Studio",cfg.environment);
            cmd.SetGlobalVector("_Horizon",cfg.horizon.linear);
            cmd.SetGlobalVector("_Air",new Vector4(cfg.ambient,cfg.haze,cfg.environment?cfg.environment.mipmapCount-1:0,cfg.sceneProbes?1:0));
            cmd.SetGlobalFloat("_ReadBake",cfg.bakedLighting?1:0);
            ctx.SetupCameraProperties(cam);
            cmd.SetGlobalFloat("_CastSun",shadowed?1:0);
            int w=Mathf.Max(1,cam.pixelWidth),h=Mathf.Max(1,cam.pixelHeight);
            w=Mathf.Max(1,Mathf.RoundToInt(w*cfg.renderScale));
            h=Mathf.Max(1,Mathf.RoundToInt(h*cfg.renderScale));
            int qw=Mathf.Max(1,w/4),qh=Mathf.Max(1,h/4);
            var format=SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)?RenderTextureFormat.RGB111110Float:RenderTextureFormat.ARGBHalf;
            cmd.GetTemporaryRT(hdr,w,h,0,FilterMode.Bilinear,format);
            cmd.GetTemporaryRT(depth,w,h,32,FilterMode.Point,RenderTextureFormat.Depth);
            cmd.SetRenderTarget(new RenderTargetIdentifier(hdr),new RenderTargetIdentifier(depth));
            cmd.ClearRenderTarget(true,true,cam.backgroundColor.linear);
            cmd.BeginSample("SUSR.Forward");
            Draw(ctx,cam,cull,litTag);
            if(cam.clearFlags==CameraClearFlags.Skybox && RenderSettings.skybox)
            {
                var sky=ctx.CreateSkyboxRendererList(cam);
                cmd.DrawRendererList(sky);
            }
            Draw(ctx,cam,cull,litTag,true);
            cmd.DisableShaderKeyword("SUSR_SIMPLE");
            cmd.EndSample("SUSR.Forward");
            cmd.SetGlobalVector("_Lens",new Vector4(Mathf.Pow(2,cfg.exposure),cfg.threshold,cfg.bloom,cfg.contactAO));
            cmd.SetGlobalVector("_Pixel",new Vector4(1f/w,1f/h,1f/qw,1f/qh));
            cmd.BeginSample("SUSR.Lens");
            bool shafts=cfg.shaftIntensity>0 && shadowed && !cam.orthographic;
            cmd.SetGlobalFloat("_ShaftIntensity",shafts?cfg.shaftIntensity:0);
            if(shafts)
            {
                var inverse=(GL.GetGPUProjectionMatrix(cam.projectionMatrix,true)*cam.worldToCameraMatrix).inverse;
                cmd.SetGlobalMatrix("_SusrInverse",inverse);
            }
            if(cfg.bloom>0 || shafts){
                cmd.GetTemporaryRT(bright,qw,qh,0,FilterMode.Bilinear,format);
                cmd.GetTemporaryRT(blur,qw,qh,0,FilterMode.Bilinear,format);
                cmd.Blit(hdr,bright,fx,0);cmd.Blit(bright,blur,fx,1);cmd.Blit(blur,bright,fx,2);
                cmd.ReleaseTemporaryRT(blur);
            }
            RenderTargetIdentifier output=cam.targetTexture ? new RenderTargetIdentifier(cam.targetTexture) : new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
            cmd.SetGlobalFloat("_FilterEdges",cfg.edgeSmoothing?1f:0f);
            cmd.Blit(hdr,output,fx,3);
            if(cfg.bloom>0 || shafts)cmd.ReleaseTemporaryRT(bright);
            cmd.ReleaseTemporaryRT(hdr);cmd.ReleaseTemporaryRT(depth);
            cmd.EndSample("SUSR.Lens");
            Flush(ctx);
#if UNITY_EDITOR
            if(UnityEditor.Handles.ShouldRenderGizmos()){
                ctx.DrawGizmos(cam,GizmoSubset.PreImageEffects);ctx.DrawGizmos(cam,GizmoSubset.PostImageEffects);
            }
#endif
            ctx.Submit();
        }
        protected override void Render(ScriptableRenderContext ctx,List<Camera> cameras)
        {
            BeginContextRendering(ctx,cameras);
            foreach(var cam in cameras){
                BeginCameraRendering(ctx,cam);RenderOne(ctx,cam);EndCameraRendering(ctx,cam);
            }
            EndContextRendering(ctx,cameras);
        }
    }
}
