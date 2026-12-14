using UnityEngine;
using UnityEngine.Rendering;

namespace SUSR
{
    // Per-camera colour and eye-space depth. Never share a previous frame across views.
    internal sealed class TemporalHistory
    {
        static readonly Vector2[] pattern = {
            new Vector2(0,-.167f), new Vector2(-.25f,.167f),
            new Vector2(.25f,-.389f), new Vector2(-.375f,-.056f),
            new Vector2(.125f,.278f), new Vector2(-.125f,-.278f),
            new Vector2(.375f,.056f), new Vector2(-.4375f,.389f)
        };

        RenderTexture read, write;
        RenderTexture target;
        Matrix4x4 previous;
        Vector3 position, direction;
        float fov;
        int phase;
        public int LastFrame {get; private set;} = -1;
        public bool Valid {get; private set;}
        public Vector2 Jitter {get; private set;}

        static RenderTexture Allocate(int width,int height)
        {
            var texture=new RenderTexture(width,height,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
            {
                name="SUSR temporal history", filterMode=FilterMode.Bilinear,
                wrapMode=TextureWrapMode.Clamp, hideFlags=HideFlags.HideAndDontSave
            };
            texture.Create();
            return texture;
        }

        public bool Prepare(Camera camera,int width,int height)
        {
            if(!read || read.width!=width || read.height!=height || !read.IsCreated() || !write || !write.IsCreated())
            {
                Dispose();
                read=Allocate(width,height);
                write=Allocate(width,height);
                if(!read.IsCreated() || !write.IsCreated())return false;
            }
            Valid=LastFrame>=0 && Time.frameCount-LastFrame<=1 && target==camera.targetTexture
                && (position-camera.transform.position).sqrMagnitude<4
                && Vector3.Dot(direction,camera.transform.forward)>.94f
                && Mathf.Abs(fov-camera.fieldOfView)<2;
            if(!Valid)phase=0;
            Vector2 offset=pattern[phase++ % pattern.Length];
            Jitter=new Vector2(2*offset.x/width,2*offset.y/height);
            return true;
        }

        public void Resolve(CommandBuffer cmd,Camera camera,Material material,Matrix4x4 current,
                            int source,RenderTargetIdentifier output,float weight)
        {
            cmd.SetGlobalTexture("_SusrHistory",read);
            cmd.SetGlobalMatrix("_SusrPrevious",previous);
            cmd.SetGlobalFloat("_SusrWeight",Valid ? weight : 0);
            cmd.Blit(source,write,material,6);
            cmd.Blit(write,output,material,7);
            (read,write)=(write,read);
            previous=current;
            previous.SetRow(0,current.GetRow(0)-Jitter.x*current.GetRow(3));
            previous.SetRow(1,current.GetRow(1)-Jitter.y*current.GetRow(3));
            target=camera.targetTexture;
            position=camera.transform.position;
            direction=camera.transform.forward;
            fov=camera.fieldOfView;
            LastFrame=Time.frameCount;
        }

        public void Dispose()
        {
            SusrPipeline.ReleaseTexture(read);
            SusrPipeline.ReleaseTexture(write);
            read=write=null;
            target=null;
            LastFrame=-1;
        }
    }
}
