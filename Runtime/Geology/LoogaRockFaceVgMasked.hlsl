#ifndef LOOGA_ROCK_FACE_VG_MASKED_INCLUDED
#define LOOGA_ROCK_FACE_VG_MASKED_INCLUDED

// The masked passes of the rock face on virtual geometry (VgScene.IsMasked, LoogaVgVisibility.hlsl): chunks with noise
// cut-aways or cave entrances clip the same pixels as the mesh passes (RockClipShow). The show value is the normal w of
// the rock mesh. Define LOOGA_ROCK_VG_SHADOW for the shadow caster pass.

struct RockMaskedVaryings
{
    float4 positionCS : SV_POSITION;
    nointerpolation uint id : TEXCOORD0;
    float3 positionWS : TEXCOORD1;
    half show : TEXCOORD2;
};

RockMaskedVaryings RockMaskedVertex(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
#if defined(LOOGA_ROCK_VG_SHADOW)
    VgMaskedCorner c = VgLoadMaskedShadowCorner(vertexId, instanceId);
#else
    VgMaskedCorner c = VgLoadMaskedCorner(vertexId, instanceId);
#endif
    RockMaskedVaryings output;
    output.positionCS = c.positionCS;
    output.id = c.id;
    output.positionWS = c.positionWS;
    output.show = (half)VgMaskedVertexInput(c, VG_CHANNEL_NORMAL_W).x;
    return output;
}

#if defined(LOOGA_ROCK_VG_SHADOW)
half4 RockMaskedFragment(RockMaskedVaryings input) : SV_Target
{
    RockClipShow(input.positionWS, input.show);
    return 0;
}
#else
uint2 RockMaskedFragment(RockMaskedVaryings input) : SV_Target
{
    RockClipShow(input.positionWS, input.show);
    return VgMaskedVisibilityOutput(input.id, input.positionCS);
}
#endif

#endif
