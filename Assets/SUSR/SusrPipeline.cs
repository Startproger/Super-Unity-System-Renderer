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
        readonly Vector4[] positions=new Vector4[8], colors=new Vector4[8];
        readonly float[] importance=new float[8];
        readonly Vector4[] cones=new Vector4[8], coneRemap=new Vector4[8];
        readonly bool oldLinear;
        static readonly int hdr=Shader.PropertyToID("_SusrHdr"), depth=Shader.PropertyToID("_SusrDepth"),
            bright=Shader.PropertyToID("_SusrBright"), blur=Shader.PropertyToID("_SusrBlur");
        static readonly ShaderTagId litTag=new ShaderTagId("SusrLit"),shadowTag=new ShaderTagId("SusrShadow");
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
            Destroy(shadow);Destroy(fx);cmd.Release();
            base.Dispose(disposing);
        }
        void Flush(ScriptableRenderContext ctx){ctx.ExecuteCommandBuffer(cmd);cmd.Clear();}
        void Draw(ScriptableRenderContext ctx,Camera cam,CullingResults culled,ShaderTagId tag,bool transparent=false)
        {
            var sort=new SortingSettings(cam){criteria=transparent?SortingCriteria.CommonTransparent:SortingCriteria.CommonOpaque};
            var settings=new DrawingSettings(tag,sort){enableInstancing=true,perObjectData=PerObjectData.None};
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
        Light Lighting(Camera cam,CullingResults cull)
        {
            int count=0;
            Light sun=null;Color direct=Color.black;
            var origin=cam.transform.position;
            // Keep a bounded set of lights. Visible Lights intensity is already linear.
            foreach(var l in cull.visibleLights){
                if(l.lightType==LightType.Directional){
                    if(!sun || l.light==RenderSettings.sun){sun=l.light;direct=l.finalColor;}
                }
                bool spot=l.lightType==LightType.Spot;
                if((!spot&&l.lightType!=LightType.Point)||cfg.pointBudget<1)continue;
                Vector3 pos=l.localToWorldMatrix.GetColumn(3);
                float weight=l.finalColor.maxColorComponent*l.range*l.range/(1+(pos-origin).sqrMagnitude);
                int i=count;
                while(i>0 && importance[i-1]<weight){
                    if(i<cfg.pointBudget){
                        importance[i]=importance[i-1];positions[i]=positions[i-1];colors[i]=colors[i-1];
                        cones[i]=cones[i-1];coneRemap[i]=coneRemap[i-1];
                    }
                    i--;
                }
                if(i>=cfg.pointBudget)continue;
                importance[i]=weight;
                positions[i]=new Vector4(pos.x,pos.y,pos.z,1/Mathf.Max(.01f,l.range*l.range));
                cones[i]=Vector4.zero;coneRemap[i]=new Vector4(0,1,0,0);
                if(spot){
                    cones[i]=-l.localToWorldMatrix.GetColumn(2);
                    float lo=Mathf.Cos(.5f*l.spotAngle*Mathf.Deg2Rad);
                    float hi=Mathf.Cos(.5f*l.light.innerSpotAngle*Mathf.Deg2Rad);
                    float scale=1/Mathf.Max(.0001f,hi-lo);
                    coneRemap[i]=new Vector4(scale,-lo*scale,0,0);
                }
                colors[i]=l.finalColor;count=Mathf.Min(count+1,cfg.pointBudget);
            }
            cmd.SetGlobalVectorArray("_Bulbs",positions);cmd.SetGlobalVectorArray("_Flux",colors);
            cmd.SetGlobalVectorArray("_Cones",cones);cmd.SetGlobalVectorArray("_ConeRemap",coneRemap);
            cmd.SetGlobalInt("_BulbCount",count);
            cmd.SetGlobalVector("_SunDir",sun?-sun.transform.forward:Vector3.up);
            cmd.SetGlobalVector("_SunColor",direct);
            cmd.SetGlobalTexture("_Studio",cfg.environment);
            cmd.SetGlobalVector("_Horizon",cfg.horizon.linear);
            cmd.SetGlobalVector("_Air",new Vector4(cfg.ambient,cfg.haze,cfg.environment?cfg.environment.mipmapCount-1:0,0));
            return sun;
        }
        void RenderOne(ScriptableRenderContext ctx,Camera cam)
        {
#if UNITY_EDITOR
            if(cam.cameraType==CameraType.SceneView)ScriptableRenderContext.EmitWorldGeometryForSceneView(cam);
#endif
            if(!cam.TryGetCullingParameters(out var p))return;
            var cull=ctx.Cull(ref p);
            var sun=Lighting(cam,cull);
            bool shadowed=Shadow(ctx,sun,cam);
            ctx.SetupCameraProperties(cam);
            cmd.SetGlobalFloat("_CastSun",shadowed?1:0);
            int w=Mathf.Max(1,cam.pixelWidth),h=Mathf.Max(1,cam.pixelHeight);
            int qw=Mathf.Max(1,w/4),qh=Mathf.Max(1,h/4);
            var format=SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)?RenderTextureFormat.RGB111110Float:RenderTextureFormat.ARGBHalf;
            cmd.GetTemporaryRT(hdr,w,h,0,FilterMode.Bilinear,format);
            cmd.GetTemporaryRT(depth,w,h,32,FilterMode.Point,RenderTextureFormat.Depth);
            cmd.SetRenderTarget(new RenderTargetIdentifier(hdr),new RenderTargetIdentifier(depth));
            cmd.ClearRenderTarget(true,true,cam.backgroundColor.linear);
            cmd.BeginSample("SUSR.Forward");
            Draw(ctx,cam,cull,litTag);
            Draw(ctx,cam,cull,litTag,true);
            cmd.EndSample("SUSR.Forward");
            cmd.SetGlobalVector("_Lens",new Vector4(Mathf.Pow(2,cfg.exposure),cfg.threshold,cfg.bloom,cfg.contactAO));
            cmd.SetGlobalVector("_Pixel",new Vector4(1f/w,1f/h,1f/qw,1f/qh));
            cmd.BeginSample("SUSR.Lens");
            if(cfg.bloom>0){
                cmd.GetTemporaryRT(bright,qw,qh,0,FilterMode.Bilinear,format);
                cmd.GetTemporaryRT(blur,qw,qh,0,FilterMode.Bilinear,format);
                cmd.Blit(hdr,bright,fx,0);cmd.Blit(bright,blur,fx,1);cmd.Blit(blur,bright,fx,2);
                cmd.ReleaseTemporaryRT(blur);
            }
            RenderTargetIdentifier output=cam.targetTexture ? new RenderTargetIdentifier(cam.targetTexture) : new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
            cmd.SetGlobalFloat("_FilterEdges",cfg.edgeSmoothing?1f:0f);
            cmd.Blit(hdr,output,fx,3);
            if(cfg.bloom>0)cmd.ReleaseTemporaryRT(bright);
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
