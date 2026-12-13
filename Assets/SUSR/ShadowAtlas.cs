using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace SUSR
{
    internal sealed class ShadowAtlas
    {
        const int Faces=64, Cascades=2;
        readonly Matrix4x4[] localVP=new Matrix4x4[Faces];
        readonly Matrix4x4[] sunVP=new Matrix4x4[Cascades];
        readonly Vector4[] spheres=new Vector4[Cascades];
        readonly int[] indices=new int[Faces], splits=new int[Faces];
        RenderTexture atlas, sun;
        public int Used { get; private set; }
        public int Requested { get; private set; }

        public void Dispose()
        {
            SusrPipeline.ReleaseTexture(atlas);
            SusrPipeline.ReleaseTexture(sun);
        }

        static void Ensure(ref RenderTexture target,int width,int height,string name)
        {
            if(target && target.width==width && target.height==height && target.IsCreated())return;
            SusrPipeline.ReleaseTexture(target);
            target=new RenderTexture(width,height,16,RenderTextureFormat.Shadowmap,RenderTextureReadWrite.Linear)
            {
                name=name,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp,
                hideFlags=HideFlags.HideAndDontSave
            };
            target.Create();
        }

        static LightShadowCasterCullingInfo Range(int offset,int count,BatchCullingProjectionType projection)
        {
            return new LightShadowCasterCullingInfo{splitRange=new RangeInt(offset,count),projectionType=projection};
        }

        public bool Render(ScriptableRenderContext context,CommandBuffer cmd,CullingResults cull,
            LightGrid grid,SusrAsset asset,bool directional)
        {
            Used=Requested=0;
            var visible=cull.visibleLights;
            cmd.SetGlobalFloat("_UseCascades",0);
            if(!directional && (grid.Count==0 || asset.localShadowFaces==0))return false;
            using var data=new NativeArray<ShadowSplitData>(Faces+Cascades,Allocator.Temp);
            using var ranges=new NativeArray<LightShadowCasterCullingInfo>(visible.Length,Allocator.Temp);
            var buffer=data;
            var perLight=ranges;
            int offset=0;
            int resolution=(int)asset.resolution;
            if(directional)
            {
                for(int i=0;i<Cascades;i++)
                {
                    if(!cull.ComputeDirectionalShadowMatricesAndCullingPrimitives(grid.SunIndex,i,Cascades,
                        new Vector3(.27f,0,0),resolution,.05f,out var view,out var proj,out var split))
                    {
                        directional=false;
                        break;
                    }
                    split.shadowCascadeBlendCullingFactor=.85f;
                    spheres[i]=split.cullingSphere;
                    sunVP[i]=proj*view;
                    buffer[i]=split;
                }
                if(directional)
                {
                    perLight[grid.SunIndex]=Range(0,Cascades,BatchCullingProjectionType.Orthographic);
                    offset=Cascades;
                }
            }
            for(int i=0;i<grid.Count;i++)
            {
                int index=grid.VisibleIndex(i);
                var source=visible[index];
                var light=source.light;
                if(!light || light.shadows==LightShadows.None || light.shadowStrength<=0)continue;
                int count=source.lightType==LightType.Point?6:1;
                Requested+=count;
                if(Used+count>Mathf.Min(Faces,asset.localShadowFaces))continue;
                if(!cull.GetShadowCasterBounds(index,out _))continue;
                bool valid=true;
                for(int face=0;face<count;face++)
                {
                    Matrix4x4 view,proj;
                    ShadowSplitData split;
                    if(count==1)
                        valid=cull.ComputeSpotShadowMatricesAndCullingPrimitives(index,out view,out proj,out split);
                    else
                    {
                        valid=cull.ComputePointShadowMatricesAndCullingPrimitives(index,(CubemapFace)face,1.5f,
                            out view,out proj,out split);
                        view.SetRow(1,-view.GetRow(1));
                    }
                    if(!valid)break;
                    localVP[Used+face]=proj*view;
                    buffer[offset+Used+face]=split;
                    indices[Used+face]=index;
                    splits[Used+face]=face;
                }
                if(!valid)continue;
                perLight[index]=Range(offset+Used,count,BatchCullingProjectionType.Perspective);
                grid.AssignShadow(i,Used,light.shadowStrength);
                Used+=count;
            }
            if(Used+offset==0)return false;
            context.CullShadowCasters(cull,new ShadowCastersCullingInfos{
                splitBuffer=data.GetSubArray(0,offset+Used),perLightInfos=ranges
            });
            cmd.BeginSample("SUSR.ShadowAtlas");
            if(directional)
            {
                Ensure(ref sun,2*resolution,resolution,"SUSR • cascades");
                cmd.SetRenderTarget(sun);
                cmd.ClearRenderTarget(true,false,Color.white);
                for(int i=0;i<Cascades;i++)
                    Tile(context,cmd,cull,grid.SunIndex,i,sunVP[i],new Rect(i*resolution,0,resolution,resolution));
                cmd.SetGlobalTexture("_SunMap",sun);
                cmd.SetGlobalMatrixArray("_CascadeVP",sunVP);
                cmd.SetGlobalVectorArray("_CascadeSphere",spheres);
                cmd.SetGlobalFloat("_UseCascades",1);
                cmd.SetGlobalVector("_ShadowParams",new Vector4(1f/resolution,asset.bias,
                    visible[grid.SunIndex].light.shadowStrength,asset.softShadows?1:0));
            }
            if(Used>0)
            {
                int size=(int)asset.localAtlas;
                int side=asset.localShadowFaces>16?8:4;
                int tile=size/side;
                Ensure(ref atlas,size,size,"SUSR • local shadow atlas");
                cmd.SetRenderTarget(atlas);
                cmd.ClearRenderTarget(true,false,Color.white);
                for(int i=0;i<Used;i++)
                    Tile(context,cmd,cull,indices[i],splits[i],localVP[i],new Rect(i%side*tile,i/side*tile,tile,tile));
                cmd.SetGlobalMatrixArray("_LocalVP",localVP);
                cmd.SetGlobalTexture("_LocalAtlas",atlas);
                cmd.SetGlobalVector("_LocalBias",new Vector4(asset.bias,1f/size,1f/side,side));
            }
            cmd.EndSample("SUSR.ShadowAtlas");
            context.ExecuteCommandBuffer(cmd);
            cmd.Clear();
            return directional;
        }

        static void Tile(ScriptableRenderContext context,CommandBuffer cmd,CullingResults cull,
            int light,int split,Matrix4x4 matrix,Rect viewport)
        {
            // GL.GetGPUProjectionMatrix expects a projection and applies the platform depth and Y conversion.
            var settings=new ShadowDrawingSettings(cull,light){splitIndex=split};
            var list=context.CreateShadowRendererList(ref settings);
            cmd.SetViewport(viewport);
            cmd.SetGlobalMatrix("_SunGPU",GL.GetGPUProjectionMatrix(matrix,true));
            cmd.DrawRendererList(list);
        }
    }
}
