#ifndef LOOGA_ROCK_FACE_VG_MASKED_INCLUDED
#define LOOGA_ROCK_FACE_VG_MASKED_INCLUDED

// The masked passes of the rock face on virtual geometry (VgScene.IsMasked, LoogaVgVisibility.hlsl): chunks with noise
// cut-aways or cave entrances clip the same pixels as the mesh passes (RockClipShow). The show value is the normal w of
// the rock mesh. Define LOOGA_ROCK_VG_SHADOW for the shadow caster pass, and also LOOGA_ROCK_VG_SHADOW_PAGES for the
// shadow page pass (VgShadowPagesMasked: include LoogaShadowPageWrite.hlsl first, Looga Shadows binds the pages).

struct RockMaskedVaryings
{
    float4 positionCS : SV_POSITION;
    nointerpolation uint id : TEXCOORD0;
    float3 positionWS : TEXCOORD1;
    half show : TEXCOORD2;
};

RockMaskedVaryings RockMaskedVertex(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
#if defined(LOOGA_ROCK_VG_SHADOW_PAGES)
    LoogaPageWriteSetLevel((uint)_LoogaPageWriteLevel);
#endif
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

#if defined(LOOGA_ROCK_VG_SHADOW_PAGES)
// As ShadowPageFragment of LoogaRockFaceDepth.hlsl: the bias before the clip (derivatives).
half4 RockMaskedFragment(RockMaskedVaryings input) : SV_Target
{
    LoogaPageWriteSetLevel((uint)_LoogaPageWriteLevel);
    float bias = LoogaShadowPageWriteBias(input.positionCS.z);
    RockClipShow(input.positionWS, input.show);
    LoogaShadowPageWrite(input.positionCS, bias);
    return 0;
}
#elif defined(LOOGA_ROCK_VG_SHADOW)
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
