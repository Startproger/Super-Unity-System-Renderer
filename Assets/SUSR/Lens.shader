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
    float _FilterEdges;
    float3 readColor(float2 uv){return tex2D(_MainTex,uv).rgb;}
    float luma(float3 c){return dot(c,float3(.2126,.7152,.0722));}
    float4 extract(v2f_img i):SV_Target{
        float2 d=_Pixel.xy;
        float3 c=.25*(readColor(i.uv+d)+readColor(i.uv-d)+readColor(i.uv+d*float2(1,-1))+readColor(i.uv+d*float2(-1,1)));
        c=min(c,12);
        float lum=max(.001,max(c.x,max(c.y,c.z)));
        return float4(c*saturate(1-_Lens.y/lum),1);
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
        if(_Lens.z>0)c+=tex2D(_SusrBright,uv).rgb*_Lens.z;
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
