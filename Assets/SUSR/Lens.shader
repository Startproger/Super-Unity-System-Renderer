Shader "Hidden/SUSR/Lens"
{
 Properties { _MainTex ("Source", 2D) = "white" {} }
 SubShader {
    Cull Off ZWrite Off ZTest Always
    HLSLINCLUDE
    #include "UnityCG.cginc"
    sampler2D _MainTex,_SusrBright;
    UNITY_DECLARE_DEPTH_TEXTURE(_SusrDepth);
    float4 _Pixel,_Lens;
    float _FilterEdges, _ShaftIntensity, _UseCascades;
    float4x4 _SusrInverse,_SunVP,_CascadeVP[2];
    float4 _CascadeSphere[2];
    float3 _SunColor,_SunDir;
    UNITY_DECLARE_SHADOWMAP(_SunMap);
    float illumination(float3 pos)
    {
        float4 p=float4(pos,1);
        float3 uv;
        if(_UseCascades>.5)
        {
            int level=distance(pos,_CascadeSphere[0].xyz)>_CascadeSphere[0].w?1:0;
            uv=mul(_CascadeVP[level],p).xyz*.5+.5;
            if(any(uv<0)||any(uv>1))return 1;
            uv.x=(level+uv.x)*.5;
        }
        else
        {
            uv=mul(_SunVP,p).xyz*.5+.5;
            if(any(uv<0)||any(uv>1))return 1;
        }
        #if defined(UNITY_REVERSED_Z)
            uv.z=1-uv.z;
        #endif
        return UNITY_SAMPLE_SHADOW(_SunMap,uv);
    }
    float3 scatter(float2 uv)
    {
        float z=SAMPLE_DEPTH_TEXTURE(_SusrDepth,uv);
        float2 ndc=uv*2-1;
        #if UNITY_UV_STARTS_AT_TOP
            ndc.y=-ndc.y;
        #endif
        #if !defined(UNITY_REVERSED_Z)
            z=lerp(UNITY_NEAR_CLIP_VALUE,1,z);
        #endif
        float4 endPos=mul(_SusrInverse,float4(ndc,z,1));
        float3 ray=endPos.xyz/max(.00001,endPos.w)-_WorldSpaceCameraPos;
        float len=min(65,length(ray));
        float3 dir=normalize(ray);
        float phase=.17+.83*pow(saturate(dot(dir,_SunDir)),6);
        float jitter=frac(52.982*frac(dot(floor(uv/_Pixel.zw),float2(.06711,.00584))));
        float energy=0;
        [loop] for(int i=0;i<16;i++)
        {
            float along=len*((i+jitter)/16);
            energy+=illumination(_WorldSpaceCameraPos+dir*along)*exp2(-.03*along);
        }
        return _SunColor*(_ShaftIntensity*phase*energy*len/480);
    }
    float3 readColor(float2 uv){return tex2D(_MainTex,uv).rgb;}
    float luma(float3 c){return dot(c,float3(.2126,.7152,.0722));}
    float4 extract(v2f_img i):SV_Target{
        float2 d=_Pixel.xy;
        float3 c=.25*(readColor(i.uv+d)+readColor(i.uv-d)+readColor(i.uv+d*float2(1,-1))+readColor(i.uv+d*float2(-1,1)));
        c=min(c,12);
        float lum=max(.001,max(c.x,max(c.y,c.z)));
        float3 glow=c*saturate(1-_Lens.y/lum)*_Lens.z;
        if(_ShaftIntensity>0)glow+=scatter(i.uv);
        return float4(glow,1);
    }
    float4 gaussian(float2 uv,float2 x){
        float3 c=readColor(uv)*.227027;
        c+=(readColor(uv+x*1.384615)+readColor(uv-x*1.384615))*.316216;
        c+=(readColor(uv+x*3.230769)+readColor(uv-x*3.230769))*.070270;
        return float4(c,1);
    }
    float4 horizontal(v2f_img i):SV_Target{return gaussian(i.uv,float2(_Pixel.z,0));}
    float4 vertical(v2f_img i):SV_Target{return gaussian(i.uv,float2(0,_Pixel.w));}
    float eye(float2 uv){return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_SusrDepth,uv));}
    // Paired samples suppress flat slopes. This is local contact shading, not ray tracing.
    float contact(float2 uv,float2 stepSize,float z){
        float2 dz=z-float2(eye(uv+stepSize),eye(uv-stepSize));
        float2 w=saturate((dz-.007)*26)*saturate(1-abs(dz)*2);
        return (w.x+w.y)*saturate((dz.x+dz.y)*16);
    }
    float4 finish(v2f_img i):SV_Target{
        float2 uv=i.uv;
        float3 c=readColor(uv);
        if(_FilterEdges>.5){
            // Estimate the edge direction from four bilinear taps in HDR.
            float2 d=.6*_Pixel.xy;
            float a=luma(readColor(uv+d)),b=luma(readColor(uv-d));
            d.y=-d.y;
            float e=luma(readColor(uv+d)),f=luma(readColor(uv-d));
            float hi=max(max(a,b),max(e,f)),lo=min(min(a,b),min(e,f));
            float2 slope=float2(a-b-e+f,b-a-e+f);
            float2 offset=slope*_Pixel.xy*(.49/max(.0001,max(abs(slope.x),abs(slope.y))));
            float3 filtered=.5*(readColor(uv-offset)+readColor(uv+offset));
            c=lerp(c,filtered,smoothstep(.09,.5,(hi-lo)/(.04+hi))*.76);
        }
        if(_Lens.w>0){
            float z=eye(uv);
            float2 s=_Pixel.xy*clamp(64/max(1,z),2,13);
            float ao=contact(uv,s*float2(1,0),z)+contact(uv,s*float2(0,1),z)+contact(uv,s*.49,z)+contact(uv,s*float2(.49,-.49),z);
            c*=1-saturate(ao*.25)*_Lens.w;
        }
        if(_Lens.z>0 || _ShaftIntensity>0)c+=tex2D(_SusrBright,uv).rgb;
        c*=_Lens.x;
        // Filmic shoulder with a softer response in the first stop.
        c*=.60;
        c=saturate((c*(2.51*c+.021))/(c*(2.43*c+.59)+.14));
        c=lerp(luma(c).xxx,c,.96);
        return float4(c,1);
    }

    ENDHLSL
    Pass {
        HLSLPROGRAM
        #pragma target 4.5
        #pragma vertex vert_img
        #pragma fragment extract
        ENDHLSL
    }
    Pass {
        HLSLPROGRAM
        #pragma target 4.5
        #pragma vertex vert_img
        #pragma fragment horizontal
        ENDHLSL
    }
    Pass {
        HLSLPROGRAM
        #pragma target 4.5
        #pragma vertex vert_img
        #pragma fragment vertical
        ENDHLSL
    }
    Pass {
        HLSLPROGRAM
        #pragma target 4.5
        #pragma vertex vert_img
        #pragma fragment finish
        ENDHLSL
    }

 }
}
