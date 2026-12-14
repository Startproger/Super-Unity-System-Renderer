Shader "SUSR/Meridian"
{
 Properties {
    _BaseColor ("Base Color",Color)=(1,1,1,1)
    _BaseMap ("Albedo",2D)="white"{}
    [HideInInspector] _DstBlend ("Destination",Float)=0
    [HideInInspector] _SrcBlend ("Source",Float)=1
    [HideInInspector] _WriteDepth ("Write Depth",Float)=1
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
   Blend [_SrcBlend] [_DstBlend]
   ZWrite [_WriteDepth]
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
   #pragma multi_compile _ LIGHTMAP_ON
   #pragma multi_compile_fragment _ SUSR_SIMPLE
   samplerCUBE _Studio;
   float4 _BaseMap_ST,_BaseColor,_Radiance;
   float _Metallic,_Smoothness;
   float4x4 _SunVP;
   float3 _SunColor,_SunDir,_Horizon;
   float4 _Air,_ShadowParams;
   float _CastSun, _SusrSpecularFilter, _WriteDepth, _ReflectionStrength;
   float2 _SusrJitter;

   struct A {float4 p:POSITION;float3 n:NORMAL;float4 t:TANGENT;float2 uv:TEXCOORD0;float2 lm:TEXCOORD1;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct B {float4 p:SV_POSITION;float2 uv:TEXCOORD0;float3 world:TEXCOORD1;float3 n:TEXCOORD2;float4 t:TEXCOORD3;float2 lm:TEXCOORD4;};
   B VS(A i){
     UNITY_SETUP_INSTANCE_ID(i);
     B o;
     o.p=UnityObjectToClipPos(i.p);
     o.p.xy+=_SusrJitter*o.p.w;
     o.world=mul(unity_ObjectToWorld,i.p).xyz;
     o.uv=TRANSFORM_TEX(i.uv,_BaseMap);
     o.lm=i.lm*unity_LightmapST.xy+unity_LightmapST.zw;
     o.n=UnityObjectToWorldNormal(i.n);
     float3 tangent=mul((float3x3)unity_ObjectToWorld,i.t.xyz);
     if(dot(tangent,tangent)<1e-8)tangent=cross(o.n,abs(o.n.y)<.98?float3(0,1,0):float3(1,0,0));
     o.t=float4(normalize(tangent),i.t.w*unity_WorldTransformParams.w);
     return o;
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
   #include "Lighting.hlsl"
   float4 PS(B i):SV_Target{
     float3 n=normalize(i.n),t=normalize(i.t.xyz);
     float3 map=UnpackNormal(tex2D(_Normal,i.uv));
     n=normalize(t*map.x+cross(n,t)*i.t.w*map.y+n*map.z);
     float3 delta=_WorldSpaceCameraPos-i.world;
     float dist=length(delta);
     float3 v=unity_OrthoParams.w>.5 ? UNITY_MATRIX_V[2].xyz : delta/max(.001,dist);
     float3 nx=ddx(n),ny=ddy(n);
     float variance=min(.025,_SusrSpecularFilter*(dot(nx,nx)+dot(ny,ny)));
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
     float rough=max(.075,1-smooth);
     float a2=min(1,rough*rough*rough*rough+variance);
     rough=sqrt(sqrt(a2));
     float3 r=reflect(-v,n);
     float3 env=texCUBElod(_Studio,float4(r,rough*(1.6-.6*rough)*_Air.z)).rgb;
     float3 fresnel=f0+(max(1-rough,f0)-f0)*fifth(1-nv);
     float3 indirect=_Air.x*lerp(float3(.052,.05,.047),float3(.34,.40,.52),saturate(.5+.5*n.y));
     env*=_Air.x;
     if(_Air.w>.5){
         float4 probe=UNITY_SAMPLE_TEXCUBE_LOD(unity_SpecCube0,r,rough*6);
         env=DecodeHDR(probe,unity_SpecCube0_HDR);
         indirect=max(0,ShadeSH9(float4(n,1)));
     }
     #ifdef LIGHTMAP_ON
         if(_ReadBake>.5)indirect=DecodeLightmap(UNITY_SAMPLE_TEX2D(unity_Lightmap,i.lm));
     #endif
     float3 c=(diff*indirect+env*fresnel/(1+a2))*occlusion;
     c+=brdf(n,v,_SunDir,diff,f0,a2,nv)*_SunColor*visibility(i.world,saturate(dot(n,_SunDir)));
     Surface s={i.world,n,v,diff,f0,a2,nv};
     c+=localLighting(s);
     c+=_Radiance.rgb;
     float a=base.a;
     if(_ReflectionStrength>0 && _WriteDepth>.5)
         a=smoothstep(.42,.86,smooth)*saturate(.16+.55*metal+.55*fifth(1-nv));
     return float4(lerp(_Horizon,c,exp2(-dist*_Air.y)),a);
   }
   ENDHLSL
  }
  Pass {
    Name "SunDepth"
    ColorMask 0
    Tags { "LightMode"="ShadowCaster" }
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
 CustomEditor "SUSR.Editor.MeridianInspector"
}
