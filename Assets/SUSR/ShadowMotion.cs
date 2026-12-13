using UnityEngine;
namespace SUSR
{
    // Optional helper for a moving assembly in a predominantly static scene.
    [ExecuteAlways,DisallowMultipleComponent]
    public sealed class ShadowMotion : MonoBehaviour
    {
        public bool animatedMesh;
        Matrix4x4 previous;
        void OnEnable(){SusrPipeline.InvalidateShadows();}
        void OnDisable(){SusrPipeline.InvalidateShadows();}
        void LateUpdate(){
            Matrix4x4 current=transform.localToWorldMatrix;
            if(animatedMesh||current!=previous){previous=current;SusrPipeline.InvalidateShadows();}
        }
    }
}
