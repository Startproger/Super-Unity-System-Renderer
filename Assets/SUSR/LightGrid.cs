using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SUSR
{
    // A cell's list is the intersection of its tile and depth masks.
    // A word describes 32 lights. The shader iterates only the set bits.
    internal sealed class LightGrid : IDisposable
    {
        const int Columns=32, Rows=18, Slices=64, MaxLights=512;
        const int Words=MaxLights/32;
        internal struct Entry
        {
            public Vector4 position, color, axis, cone;
        }
        struct Candidate : IComparable<Candidate>
        {
            public float priority;
            public int index;
            public int CompareTo(Candidate other)
            {
                int order=other.priority.CompareTo(priority);
                return order!=0 ? order : index.CompareTo(other.index);
            }
        }
        readonly List<Candidate> candidates=new List<Candidate>(1024);
        readonly Entry[] entries=new Entry[MaxLights];
        readonly Vector4[] small=new Vector4[32];
        readonly uint[] masks=new uint[(Columns*Rows+Slices)*Words];
        readonly ComputeBuffer lights=new ComputeBuffer(MaxLights,64);
        readonly ComputeBuffer cells=new ComputeBuffer((Columns*Rows+Slices)*Words,4);
        public int Count { get; private set; }
        public int Visible => candidates.Count;
        public int SunIndex { get; private set; }
        public int VisibleIndex(int slot)=>candidates[slot].index;
        public void Dispose(){lights.Dispose();cells.Dispose();}

        public void AssignShadow(int slot,int firstFace,float strength)
        {
            entries[slot].cone.z=firstFace+1;
            entries[slot].cone.w=strength;
        }

        public Light Gather(Camera camera,CullingResults culling,SusrAsset asset,CommandBuffer cmd)
        {
            var visible=culling.visibleLights;
            var origin=camera.transform.position;
            var preferred=RenderSettings.sun;
            SunIndex=-1;
            candidates.Clear();
            for(int i=0;i<visible.Length;i++)
            {
                var source=visible[i];
                if(source.lightType==LightType.Directional)
                {
                    if(SunIndex<0 || source.light==preferred)SunIndex=i;
                    continue;
                }
                if(source.lightType!=LightType.Point && source.lightType!=LightType.Spot)continue;
                Vector3 center=source.localToWorldMatrix.GetColumn(3);
                float brightness=source.finalColor.maxColorComponent;
                float score=brightness*source.range*source.range/(1+(center-origin).sqrMagnitude);
                candidates.Add(new Candidate{priority=score,index=i});
            }
            if(candidates.Count>1)candidates.Sort();
            Count=Mathf.Min(candidates.Count,Mathf.Clamp(asset.pointBudget,0,MaxLights));
            int words=(Count+31)/32;
            bool useGrid=asset.clustered && Count>8 && !camera.orthographic;
            Matrix4x4 view=camera.worldToCameraMatrix;
            Matrix4x4 projection=camera.projectionMatrix;
            float near=camera.nearClipPlane;
            float scale=Slices/Mathf.Log(camera.farClipPlane/near,2);
            float shift=-Mathf.Log(near,2)*scale;
            if(useGrid)Array.Clear(masks,0,(Columns*Rows+Slices)*words);
            for(int slot=0;slot<Count;slot++)
            {
                var source=visible[VisibleIndex(slot)];
                Vector3 center=source.localToWorldMatrix.GetColumn(3);
                float radius=source.range;
                Entry e=default;
                e.position=new Vector4(center.x,center.y,center.z,1/Mathf.Max(.0001f,radius*radius));
                e.color=source.finalColor;
                e.cone.y=1;
                if(source.lightType==LightType.Spot)
                {
                    e.axis=-source.localToWorldMatrix.GetColumn(2);
                    float outer=Mathf.Cos(.5f*source.spotAngle*Mathf.Deg2Rad);
                    float inner=Mathf.Cos(.5f*source.light.innerSpotAngle*Mathf.Deg2Rad);
                    e.cone.x=1/Mathf.Max(.0001f,inner-outer);
                    e.cone.y=-outer*e.cone.x;
                }
                entries[slot]=e;
                if(useGrid)Cover(slot,words,view.MultiplyPoint3x4(center),radius,projection,near,scale,shift);
            }
            cmd.SetGlobalVector("_Grid",new Vector4(useGrid?words:0,scale,shift,Count));
            Light sun=SunIndex>=0?visible[SunIndex].light:null;
            cmd.SetGlobalVector("_SunDir",sun?-sun.transform.forward:Vector3.up);
            cmd.SetGlobalVector("_SunColor",sun?visible[SunIndex].finalColor:Color.black);
            return sun;
        }

        // Project the enclosing box conservatively, including lights intersecting the near plane.
        static void Extent(float center,float r,float z0,float z1,float focal,float offset,int size,out int low,out int high)
        {
            float left=(center-r)*focal/(center<r?z0:z1)-offset;
            float right=(center+r)*focal/(center>-r?z0:z1)-offset;
            low=Mathf.Clamp(Mathf.FloorToInt((left+1)*size*.5f-.001f),0,size-1);
            high=Mathf.Clamp(Mathf.FloorToInt((right+1)*size*.5f+.001f),0,size-1);
        }

        void Cover(int slot,int words,Vector3 p,float radius,Matrix4x4 projection,float near,float scale,float shift)
        {
            float z0=Mathf.Max(near,-p.z-radius), z1=Mathf.Max(near,-p.z+radius);
            Extent(p.x,radius,z0,z1,projection.m00,projection.m02,Columns,out int x0,out int x1);
            Extent(p.y,radius,z0,z1,projection.m11,projection.m12,Rows,out int y0,out int y1);
            int slice0=Mathf.Clamp(Mathf.FloorToInt(Mathf.Log(z0,2)*scale+shift-.001f),0,Slices-1);
            int slice1=Mathf.Clamp(Mathf.FloorToInt(Mathf.Log(z1,2)*scale+shift+.001f),0,Slices-1);
            int word=slot>>5;
            uint bit=1u<<(slot&31);
            for(int y=y0;y<=y1;y++)
                for(int x=x0;x<=x1;x++)masks[(y*Columns+x)*words+word]|=bit;
            for(int z=slice0;z<=slice1;z++)masks[(Columns*Rows+z)*words+word]|=bit;
        }

        public void Upload(CommandBuffer cmd,bool clustered,bool simple)
        {
            if(simple)
            {
                for(int i=0;i<Count;i++)
                {
                    small[4*i]=entries[i].position;
                    small[4*i+1]=entries[i].color;
                    small[4*i+2]=entries[i].axis;
                    small[4*i+3]=entries[i].cone;
                }
                cmd.SetGlobalVectorArray("_SmallLights",small);
                cmd.EnableShaderKeyword("SUSR_SIMPLE");
                return;
            }
            cmd.DisableShaderKeyword("SUSR_SIMPLE");
            if(Count>0)cmd.SetBufferData(lights,entries,0,0,Count);
            if(clustered && Count>8)cmd.SetBufferData(cells,masks,0,0,(Columns*Rows+Slices)*((Count+31)/32));
            cmd.SetGlobalBuffer("_SusrLights",lights);
            cmd.SetGlobalBuffer("_SusrCells",cells);
        }
    }
}
