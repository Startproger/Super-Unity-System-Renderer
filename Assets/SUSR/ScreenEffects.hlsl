#ifndef SUSR_SCREEN_EFFECTS
#define SUSR_SCREEN_EFFECTS
sampler2D _SusrHistory, _SusrReflection;
float4x4 _SusrPrevious, _SusrCurrent;
float _SusrWeight, _ReflectionStrength, _ReflectionRange;
float2 _SusrJitter;
int _ReflectionSteps;
float4 _SusrGrade;
float _OcclusionRadius;

float3 worldAt(float2 uv)
{
    float depth=SAMPLE_DEPTH_TEXTURE_LOD(_SusrDepth,float4(uv,0,0));
    float2 clip=uv*2-1;
    #if UNITY_UV_STARTS_AT_TOP
        clip.y=-clip.y;
    #endif
    #if !defined(UNITY_REVERSED_Z)
        depth=lerp(UNITY_NEAR_CLIP_VALUE,1,depth);
    #endif
    float4 world=mul(_SusrInverse,float4(clip,depth,1));
    return world.xyz/max(1e-6,world.w);
}
float2 screenAt(float4 clip)
{
    float2 p=clip.xy/max(.00001,clip.w);
    #if UNITY_UV_STARTS_AT_TOP
        p.y=-p.y;
    #endif
    return .5+.5*p;
}

// World-space radius, using the shorter neighbour on each axis at depth edges.
float obscurance(float2 uv)
{
    float2 dx=float2(_Pixel.x,0),dy=float2(0,_Pixel.y);
    float3 p=worldAt(uv);
    float3 a=worldAt(uv+dx)-p,b=p-worldAt(uv-dx);
    float3 c=worldAt(uv+dy)-p,d=p-worldAt(uv-dy);
    float3 x=dot(a,a)<dot(b,b)?a:b;
    float3 y=dot(c,c)<dot(d,d)?c:d;
    float3 n=cross(x,y);
    n*=rsqrt(max(1e-18,dot(n,n)));
    if(dot(n,_WorldSpaceCameraPos-p)<0)n=-n;
    float radius=clamp(_OcclusionRadius/max(.0001,min(length(x),length(y))),2,64);
    float2 axis=float2(.8,.6);
    float value=0;
    [unroll] for(int j=0;j<12;j++)
    {
        float2 offset=axis*_Pixel.xy*(1+radius*(j+.5)/12);
        float3 v=worldAt(saturate(uv+offset))-p;
        float r2=max(1e-8,dot(v,v));
        value+=saturate(dot(n,v)*rsqrt(r2)-.09)*saturate(1-r2/(_OcclusionRadius*_OcclusionRadius));
        axis=mul(float2x2(-.73737,-.67549,.67549,-.73737),axis);
    }
    return saturate(value*.19);
}
float4 temporal(v2f_img i):SV_Target
{
    // Reconstruct the sample at the unjittered pixel centre. History is always
    // stored on this fixed grid, even when the raster sample moves.
    float2 shift=.5*_SusrJitter;
    #if UNITY_UV_STARTS_AT_TOP
        shift.y=-shift.y;
    #endif
    float2 uv=i.uv+shift;
    float3 current=readColor(uv);
    float z=eye(uv);
    float4 fresh=float4(current,min(z,65000));
    if(_SusrWeight<=0 || z>=_ProjectionParams.z*.999)return fresh;
    float4 clip=mul(_SusrPrevious,float4(worldAt(uv),1));
    float2 last=screenAt(clip);
    if(clip.w<=0 || any(last<0) || any(last>1))return fresh;
    float4 history=tex2Dlod(_SusrHistory,float4(last,0,0));
    float error=abs(history.a-clip.w)/max(.05,clip.w);
    float trust=1-smoothstep(.007,.05,error);
    float3 lo=current,hi=current;
    // Restrict old light and moving silhouettes to the current neighbourhood.
    [unroll] for(int y=-1;y<=1;y++)
    [unroll] for(int x=-1;x<=1;x++)
    {
        float3 c=tex2Dlod(_MainTex,float4(uv+float2(x,y)*_Pixel.xy,0,0)).rgb;
        lo=min(lo,c);
        hi=max(hi,c);
    }
    float3 prior=clamp(history.rgb,lo,hi);
    float motion=length((i.uv-last)/_Pixel.xy);
    float change=abs(luma(current)-luma(prior));
    float weight=_SusrWeight*trust*lerp(1,.56,saturate(motion*.08))*(1-.68*change);
    return float4(lerp(current,prior,weight),fresh.a);
}
float4 present(v2f_img i):SV_Target
{
    float2 dx=float2(_Pixel.x,0),dy=float2(0,_Pixel.y);
    float3 c=readColor(i.uv);
    float3 mean=.25*(readColor(i.uv+dx)+readColor(i.uv-dx)+readColor(i.uv+dy)+readColor(i.uv-dy));
    return float4(saturate(c+clamp(.22*(c-mean),-.018,.018)),1);
}

float rayError(float3 p,out float2 uv)
{
    float4 clip=mul(_SusrCurrent,float4(p,1));
    uv=screenAt(clip);
    if(clip.w<_ProjectionParams.y || any(uv<=0) || any(uv>=1))return 1e6;
    float d=SAMPLE_DEPTH_TEXTURE_LOD(_SusrDepth,float4(uv,0,0));
    return clip.w-LinearEyeDepth(d);
}

// Half-resolution screen-space ray march with refinement at the first crossing.
float4 reflections(v2f_img i):SV_Target
{
    float2 uv=i.uv;
    float mask=tex2D(_MainTex,uv).a;
    float3 origin=worldAt(uv);
    float3 dx=ddx(origin),dy=ddy(origin);
    float3 n=cross(dx,dy);
    float z=eye(uv);
    if(mask<.01 || z>_ProjectionParams.z*.995 || dot(n,n)<1e-16 ||
       max(length(dx),length(dy))>z*.03)return 0;
    n=normalize(n);
    float3 view=normalize(origin-_WorldSpaceCameraPos);
    float3 dir=reflect(view,n);
    float last=.045;
    float2 hit=0;
    [loop] for(int j=1;j<=_ReflectionSteps;j++)
    {
        float f=(float)j/_ReflectionSteps;
        float t=.055+_ReflectionRange*f*f;
        float gap=rayError(origin+dir*t,hit);
        if(gap>1e5)break;
        if(gap>0)
        {
            float start=last,end=t;
            [unroll] for(int k=0;k<4;k++)
            {
                float middle=.5*(start+end);
                if(rayError(origin+dir*middle,hit)>0)end=middle;
                else start=middle;
            }
            gap=rayError(origin+dir*end,hit);
            float2 border=min(hit,1-hit);
            float fade=saturate(min(border.x,border.y)*10)*(1-f*f);
            float valid=1-smoothstep(.04,.12+.006*z,abs(gap));
            float2 radius=_Pixel.xy*min(3,.6+end*.4);
            float2 side=float2(radius.x,-radius.y);
            float3 light=.25*(tex2Dlod(_MainTex,float4(hit+radius,0,0)).rgb+
                tex2Dlod(_MainTex,float4(hit-radius,0,0)).rgb+
                tex2Dlod(_MainTex,float4(hit+side,0,0)).rgb+
                tex2Dlod(_MainTex,float4(hit-side,0,0)).rgb);
            return float4(min(light,6)*fade*valid*mask,z);
        }
        last=t;
    }
    return 0;
}
#endif
