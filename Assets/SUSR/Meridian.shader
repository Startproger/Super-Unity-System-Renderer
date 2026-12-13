Shader "SUSR/Meridian"
{
 Properties {
    _BaseColor ("Base Color",Color)=(1,1,1,1)
    _BaseMap ("Albedo",2D)="white"{}
    [Normal] _Normal ("Normal",2D)="bump"{}
    [Toggle(_SUSR_CLIP)] _Cutout ("Alpha clipping",Float)=0
    _Cutoff ("Alpha threshold",Range(0,1))=.5
    [Toggle(_SUSR_MASK)] _UseMask ("Enable mask",Float)=0
    _Mask ("Mask (R metal, G occlusion, A smoothness)",2D)="white"{}
    _Metallic ("Metallic",Range(0,1))=0
    _Smoothness ("Smoothness",Range(0,1))=.5
    [HDR] _Radiance ("Emission",Color)=(0,0,0,1)
 }
 SubShader {
  Tags { "Queue"="Geometry" "RenderType"="Opaque" }
  Pass {
   Name "Forward"
   Tags { "LightMode"="SusrLit" }
   HLSLPROGRAM
   #pragma target 4.5
   #pragma vertex VS
   #pragma fragment PS
   #pragma multi_compile_instancing
   #include "UnityCG.cginc"
   #pragma shader_feature_local_fragment _SUSR_CLIP
   #pragma shader_feature_local_fragment _SUSR_MASK
   sampler2D _BaseMap,_Normal,_Mask;
   UNITY_DECLARE_SHADOWMAP(_SunMap);
   float _Cutoff;
   float4 _Cones[8],_ConeRemap[8];
   samplerCUBE _Studio;
   float4 _BaseMap_ST,_BaseColor,_Radiance;
   float _Metallic,_Smoothness;
   float4x4 _SunVP;
   float3 _SunColor,_SunDir,_Horizon;
   float4 _Air,_ShadowParams,_Bulbs[8],_Flux[8];
   float _CastSun;
   int _BulbCount;
   struct A {float4 p:POSITION;float3 n:NORMAL;float4 t:TANGENT;float2 uv:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct B {float4 p:SV_POSITION;float2 uv:TEXCOORD0;float3 world:TEXCOORD1;float3 n:TEXCOORD2;float4 t:TEXCOORD3;};
   B VS(A i){
     UNITY_SETUP_INSTANCE_ID(i);
     B o;
     o.p=UnityObjectToClipPos(i.p);
     o.world=mul(unity_ObjectToWorld,i.p).xyz;
     o.uv=TRANSFORM_TEX(i.uv,_BaseMap);
     o.n=UnityObjectToWorldNormal(i.n);
     float3 tangent=mul((float3x3)unity_ObjectToWorld,i.t.xyz);
     if(dot(tangent,tangent)<1e-8)tangent=cross(o.n,abs(o.n.y)<.98?float3(0,1,0):float3(1,0,0));
     o.t=float4(normalize(tangent),i.t.w*unity_WorldTransformParams.w);
     return o;
   }
   float visibility(float3 world,float nl){
     if(_CastSun<.5)return 1;
     float3 q=mul(_SunVP,float4(world,1)).xyz*.5+.5;
     if(any(q<0)||any(q>1))return 1;
     q.z-=_ShadowParams.y*(1.2+2*(1-nl));
     #if defined(UNITY_REVERSED_Z)
        q.z=1-q.z;
     #endif
     float sum=0;
     if(_ShadowParams.w<.5)sum=UNITY_SAMPLE_SHADOW(_SunMap,q);
     else {
       // Four bilinear comparisons on a depth-only map replace nine color reads.
       float3 d=float3(.67,-.67,0)*_ShadowParams.x;
       sum=.25*(UNITY_SAMPLE_SHADOW(_SunMap,q+d.xxz)+UNITY_SAMPLE_SHADOW(_SunMap,q+d.xyz)
               +UNITY_SAMPLE_SHADOW(_SunMap,q+d.yxz)+UNITY_SAMPLE_SHADOW(_SunMap,q+d.yyz));
     }
     return lerp(1,sum,_ShadowParams.z);
   }
   float fifth(float x){float x2=x*x;return x2*x2*x;}
   // GGX distribution, correlated Smith visibility and Schlick Fresnel.
   float3 brdf(float3 n,float3 v,float3 l,float3 diff,float3 f0,float a2,float nv){
     float nl=saturate(dot(n,l));
     float3 h=normalize(v+l);
     float nh=saturate(dot(n,h)),lh=saturate(dot(l,h));
     float d=nh*nh*(a2-1)+1;
     float D=a2/max(1e-7,d*d);
     float V=.5/max(.0001,nl*sqrt(nv*nv*(1-a2)+a2)+nv*sqrt(nl*nl*(1-a2)+a2));
     float3 F=f0+(1-f0)*fifth(1-lh);
     // Artist light units: white Lambert at normal incidence is approximately 1.
     return ((1-F)*diff + D*V*F)*nl;
   }
   float4 PS(B i):SV_Target{
     float3 n=normalize(i.n),t=normalize(i.t.xyz);
     float3 map=UnpackNormal(tex2D(_Normal,i.uv));
     n=normalize(t*map.x+cross(n,t)*i.t.w*map.y+n*map.z);
     float3 delta=_WorldSpaceCameraPos-i.world;
     float dist=length(delta);
     float3 v=delta/max(.001,dist);
     float4 base=tex2D(_BaseMap,i.uv)*_BaseColor;
     #if defined(_SUSR_CLIP)
        clip(base.a-_Cutoff);
     #endif
     float metal=_Metallic,smooth=_Smoothness,occlusion=1;
     #if defined(_SUSR_MASK)
        float4 mask=tex2D(_Mask,i.uv);
        metal*=mask.r;occlusion=mask.g;smooth*=mask.a;
     #endif
     float3 color=base.rgb;
     float3 f0=lerp(.04,color,metal),diff=color*(1-metal);
     float nv=max(.001,saturate(dot(n,v)));
     float rough=max(.075,1-smooth),a2=rough*rough*rough*rough;
     float3 r=reflect(-v,n);
     float3 env=texCUBElod(_Studio,float4(r,rough*(1.6-.6*rough)*_Air.z)).rgb;
     float3 fresnel=f0+(max(1-rough,f0)-f0)*fifth(1-nv);
     float3 c=_Air.x*(diff*lerp(float3(.052,.05,.047),float3(.34,.40,.52),saturate(.5+.5*n.y))+env*fresnel/(1+a2));
     c*=occlusion;
     c+=brdf(n,v,_SunDir,diff,f0,a2,nv)*_SunColor*visibility(i.world,saturate(dot(n,_SunDir)));
     [loop]for(int b=0;b<_BulbCount;b++){
        float3 ray=_Bulbs[b].xyz-i.world;
        float d2=max(.02,dot(ray,ray)),q=d2*_Bulbs[b].w;
        if(q<1){
          float3 l=ray*rsqrt(d2);
          float w=(1-q*q)*saturate(dot(l,_Cones[b].xyz)*_ConeRemap[b].x+_ConeRemap[b].y);
          c+=brdf(n,v,l,diff,f0,a2,nv)*_Flux[b].rgb*(w*w/d2);
        }
     }
     c+=_Radiance.rgb;
     return float4(lerp(_Horizon,c,exp2(-dist*_Air.y)),1);
   }
   ENDHLSL
  }
  Pass {
    Name "SunDepth"
    ColorMask 0
    Tags { "LightMode"="SusrShadow" }
    HLSLPROGRAM
    #pragma target 4.5
    #pragma vertex VS
    #pragma fragment PS
    #pragma multi_compile_instancing
    #include "UnityCG.cginc"
    #pragma shader_feature_local_fragment _SUSR_CLIP
    float4x4 _SunGPU;
    sampler2D _BaseMap;float4 _BaseMap_ST,_BaseColor;float _Cutoff;
    struct A{float4 p:POSITION;float2 uv:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID};
    struct B{float4 p:SV_POSITION;float2 uv:TEXCOORD0;};
    B VS(A i){
       UNITY_SETUP_INSTANCE_ID(i);
       B o;
       float4 w=mul(unity_ObjectToWorld,i.p);
       o.p=mul(_SunGPU,w);
       // Depth is written by the rasterizer.
       o.uv=TRANSFORM_TEX(i.uv,_BaseMap);
       return o;
    }
    float PS(B i):SV_Target{
       #if defined(_SUSR_CLIP)
          clip(tex2D(_BaseMap,i.uv).a*_BaseColor.a-_Cutoff);
       #endif
       return 0;
    }
    ENDHLSL
  }
 }
}
