#ifndef SUSR_LIGHTING_INCLUDED
#define SUSR_LIGHTING_INCLUDED
struct LocalLight
{
    float4 position;
    float4 color;
    float4 axis;
    float4 cone;
};
float4 _SmallLights[32];
StructuredBuffer<LocalLight> _SusrLights;
StructuredBuffer<uint> _SusrCells;
float4 _Grid, _LocalBias, _CascadeSphere[2];
float4x4 _GridVP, _LocalVP[64], _CascadeVP[2];
float _UseCascades, _ReadBake, _FilterLocal;
UNITY_DECLARE_SHADOWMAP(_LocalAtlas);

float shadowDepth(float value)
{
    #if defined(UNITY_REVERSED_Z)
        return 1-value;
    #else
        return value;
    #endif
}
int cubeSide(float3 direction)
{
    float3 a=abs(direction);
    if(a.x>=max(a.y,a.z))return direction.x>=0?0:1;
    if(a.y>=a.z)return direction.y>=0?2:3;
    return direction.z>=0?4:5;
}
float localShadow(LocalLight light,float3 world,float3 towardLight,float nl)
{
    int index=(int)light.cone.z-1;
    if(index<0)return 1;
    if(light.cone.x==0)index+=cubeSide(-towardLight);
    float4 clipPos=mul(_LocalVP[index],float4(world+towardLight*_LocalBias.x*(1.4-nl),1));
    if(clipPos.w<=0)return 1;
    float3 uv=clipPos.xyz/clipPos.w*.5+.5;
    if(any(uv<0)||any(uv>1))return 1;
    float guard=_LocalBias.y*_LocalBias.w*(_FilterLocal>.5?1.35:.53);
    float row=floor(index*_LocalBias.z);
    uv.xy=(clamp(uv.xy,guard,1-guard)+float2(index-row*_LocalBias.w,row))*_LocalBias.z;
    uv.z=shadowDepth(uv.z);
    if(_FilterLocal<.5)return lerp(1,UNITY_SAMPLE_SHADOW(_LocalAtlas,uv),light.cone.w);
    float3 d=float3(_LocalBias.yy*.75,0);
    float3 other=float3(d.x,-d.y,0);
    float visibility=.25*(UNITY_SAMPLE_SHADOW(_LocalAtlas,uv+d)+UNITY_SAMPLE_SHADOW(_LocalAtlas,uv-d)
        +UNITY_SAMPLE_SHADOW(_LocalAtlas,uv+other)+UNITY_SAMPLE_SHADOW(_LocalAtlas,uv-other));
    return lerp(1,visibility,light.cone.w);
}
float sampleSun(float3 q,float2 texel)
{
    if(any(q<0)||any(q>1))return 1;
    q.z=shadowDepth(q.z);
    if(_ShadowParams.w<.5)return UNITY_SAMPLE_SHADOW(_SunMap,q);
    float3 d=float3(texel*.67,0);
    return .25*(UNITY_SAMPLE_SHADOW(_SunMap,q+d)+UNITY_SAMPLE_SHADOW(_SunMap,q-d)
        +UNITY_SAMPLE_SHADOW(_SunMap,q+float3(d.x,-d.y,0))+UNITY_SAMPLE_SHADOW(_SunMap,q+float3(-d.x,d.y,0)));
}
float cascadeShadow(int index,float3 world,float nl)
{
    float3 offset=_SunDir*_ShadowParams.y*(1.4+2*(1-nl));
    float3 q=mul(_CascadeVP[index],float4(world+offset,1)).xyz*.5+.5;
    if(any(q<0)||any(q>1))return 1;
    q.x=(index+clamp(q.x,1.25*_ShadowParams.x,1-1.25*_ShadowParams.x))*.5;
    return sampleSun(q,_ShadowParams.x*float2(.5,1));
}
float visibility(float3 world,float nl)
{
    if(_CastSun<.5)return 1;
    float value;
    #if !defined(SUSR_SIMPLE)
    if(_UseCascades>.5)
    {
        float nearRatio=distance(world,_CascadeSphere[0].xyz)/max(.001,_CascadeSphere[0].w);
        float farRatio=distance(world,_CascadeSphere[1].xyz)/max(.001,_CascadeSphere[1].w);
        if(nearRatio<.9)value=cascadeShadow(0,world,nl);
        else
        {
            value=lerp(cascadeShadow(1,world,nl),1,smoothstep(.92,1,farRatio));
            if(nearRatio<1)value=lerp(cascadeShadow(0,world,nl),value,smoothstep(.9,1,nearRatio));
        }
    }
    else
    #endif
    {
        float3 q=mul(_SunVP,float4(world,1)).xyz*.5+.5;
        q.z-=_ShadowParams.y*(1.2+2*(1-nl));
        value=sampleSun(q,_ShadowParams.xx);
    }
    return lerp(1,value,_ShadowParams.z);
}
struct Surface
{
    float3 world,n,v,diff,f0;
    float a2,nv;
};
float3 illuminate(Surface s,uint index)
{
    #if defined(SUSR_SIMPLE)
        LocalLight light={_SmallLights[index*4],_SmallLights[index*4+1],_SmallLights[index*4+2],_SmallLights[index*4+3]};
    #else
        LocalLight light=_SusrLights[index];
    #endif
    float3 ray=light.position.xyz-s.world;
    float d2=max(.0001,dot(ray,ray));
    float q=d2*light.position.w;
    if(q>=1 || dot(s.n,ray)<=0)return 0;
    float3 l=ray*rsqrt(d2);
    float weight=(1-q*q)*saturate(dot(l,light.axis.xyz)*light.cone.x+light.cone.y);
    if(weight<=0)return 0;
    float shadow=1;
    #if !defined(SUSR_SIMPLE)
        shadow=localShadow(light,s.world,l,saturate(dot(s.n,l)));
    #endif
    return brdf(s.n,s.v,l,s.diff,s.f0,s.a2,s.nv)*light.color.rgb*(weight*weight*shadow/max(.02,d2));
}
float3 localLighting(Surface s)
{
    uint words=(uint)_Grid.x;
    float3 result=0;
    #if !defined(SUSR_SIMPLE)
    if(words>0)
    {
        float4 p=mul(_GridVP,float4(s.world,1));
        uint2 tile=(uint2)clamp((p.xy/p.w*.5+.5)*float2(32,18),0,float2(31,17));
        uint slice=(uint)clamp(log2(max(.0001,p.w))*_Grid.y+_Grid.z,0,63);
        uint tileStart=(tile.y*32+tile.x)*words;
        uint depthStart=(32*18+slice)*words;
        [loop] for(uint word=0;word<words;word++)
        {
            uint bits=_SusrCells[tileStart+word]&_SusrCells[depthStart+word];
            [loop] while(bits!=0)
            {
                uint bit=firstbitlow(bits);
                result+=illuminate(s,word*32+bit);
                bits&=bits-1;
            }
        }
    }
    else
    #endif
    {
        [loop] for(uint i=0;i<(uint)_Grid.w;i++)result+=illuminate(s,i);
    }
    return result;
}
#endif
