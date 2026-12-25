#ifndef LOOGA_WATER_INPUT_INCLUDED
#define LOOGA_WATER_INPUT_INCLUDED

// What the water shader receives: the textures and the material properties (the UnityPerMaterial
// buffer, in the order of LoogaWater.shader), the global values that scripts set (ocean waves, weld field,
// screen-space reflection, clock), fixed settings (static const), and the vertex and fragment data structures.
// Change a material property here AND in LoogaWater.shader (Properties block) AND in LoogaWaterShaderGUI.

TEXTURE2D(_NormalMap);
SAMPLER(sampler_NormalMap);
TEXTURE2D(_FoamMap);
SAMPLER(sampler_FoamMap);
TEXTURE2D(_FoamDetailMap);
SAMPLER(sampler_FoamDetailMap);
TEXTURE2D(_ShoreMap);
SAMPLER(sampler_ShoreMap);
TEXTURE2D(_OceanCoverageMap);
SAMPLER(sampler_OceanCoverageMap);
TEXTURE2D(_FoamSim);
SAMPLER(sampler_FoamSim);
TEXTURE2D(_ShoreWaveMap);
// Read with sampler_ShoreMap (the same grid): the ocean variant uses all 16 sampler slots.
TEXTURE2D(_PlungeWaveMap);
TEXTURE2D(_PlungeAlongMap);
TEXTURE2D(_ShoreFineMap);
SAMPLER(sampler_ShoreFineMap);
SAMPLER(sampler_ShoreWaveMap);
// Set by LoogaOceanWaves: one layer for each cascade. Displacement xyz in meters, w = Jacobian.
// Derivatives xy = height slope along x and z (damped by the horizontal compression), zw = horizontal
// stretch along x and z. Foam r = whitecap foam from 0 to 1.
TEXTURE2D_ARRAY(_LoogaOceanDisplacement);
SAMPLER(sampler_LoogaOceanDisplacement);
TEXTURE2D_ARRAY(_LoogaOceanDerivatives);
SAMPLER(sampler_LoogaOceanDerivatives);
TEXTURE2D_ARRAY(_LoogaOceanFoam);
SAMPLER(sampler_LoogaOceanFoam);
// x = cascade count (0 = no ocean waves), y = texels along each side of a cascade tile, z = 1 to break the tile repeat.
float4 _LoogaOceanParams;
// For each cascade: x = 1 / tile size, y = displacement scale, z = normal scale, w = tile size in meters.
float4 _LoogaOceanCascades[4];
// For each cascade: xy = cosine and sine of the turn of the tile in world XZ, zw = tile offset of the second sample.
float4 _LoogaOceanCascadeTurn[4];
// xy = wind direction (unit vector in world XZ), zw = total wind drift of the foam in world XZ, in meters.
float4 _LoogaOceanWind;
// _LoogaOceanGrid (LoogaShoreSwash.hlsl): inside its radius the near grid draws the water and the surface
// mesh does not.
// 1 on the near grid draw (material property block), 0 on the surface mesh.
float _OceanGridMesh;
// Width of the dry ground next to the water where the near grid also draws, in meters.
static const float GridDryMargin = LOOGA_SWASH_DRY_MARGIN;
// In the dry margin the near grid draws only over ground that is at most this far below the water, in
// metres. Past a crest or a cliff edge the ground falls away and cannot hide the grid.
static const float GridDryDrop = 3.0;
// Flow speeds where the ocean foam detail starts to move with a current and moves fully with it, in meters
// per second.
static const float FoamFlowStart = 0.4;
static const float FoamFlowFull = 1.2;
// Size of the current foam detail, as a share of the foam detail size.
static const float CurrentFoamScale = 0.45;
// Contrast of the clumps in the current foam detail, from 0 (flat) to 1.
static const float CurrentFoamClumps = 0.3;
// Hex tiling: cells per texture tile (1 = a triangle side of about a third of a tile) and the power that
// sharpens the blend between the cells.
static const float HexFoamCells = 0.6;
static const float HexFoamSharpness = 4.0;
// Far flow layer: its size doubles each time the view distance doubles past this distance, in meters.
static const float FarFlowDistance = 150.0;
// The far flow pattern moves this share of its size in each flow cycle, within these cycle limits in seconds. A short
// cycle on a large pattern faded it in place before it had moved, so far water looked still.
static const float FarFlowTravel = 0.3;
static const float2 FarFlowCycle = float2(2.0, 40.0);
// Cell size of the noise that shifts the flow phase over the surface, in meters.
static const float FlowJitterSize = 48.0;
// Flow cycle of the current foam detail in seconds, and the contrast of the detail.
static const float CurrentFoamCycle = 1.5;
static const float CurrentFoamContrast = 1.15;
// Height range of the noise that breaks up the water edge in the swash band, in meters. On a gentle beach
// a few centimeters move the edge by tens of centimeters.
static const float EdgeBreakupHeight = 0.06;

CBUFFER_START(UnityPerMaterial)
    float _WaveScale;
    float4 _WaveA;
    float4 _WaveC;
    float4 _WaveD;
    float _OceanCrestHeight;
    float _OceanNormalFalloff;
    float _OceanSlopeVariance;
    float _ShoreWaveHeight;
    float _ShoreWavePeriod;
    float _PlungeWaveHeight;
    float _PlungeWavePeriod;
    float _SwashHeight;
    float _FlowCycle;
    float _FastSpeed;
    float _FastFoam;
    float _FastFoamStart;
    float _WaveCalmStart;
    float _WaveCalmSpeed;
    float _Turbulence;
    float _RegimeWhiteWater;
    float _DetailStrengthA;
    float _DetailStrengthB;
    float4 _DetailVariance;
    float4 _DetailDrift;
    float _MacroStrength;
    float _SwellStrength;
    float _DetailFadeDistance;
    float _FarDetail;
    float _FarFlow;
    float _FarFlowSpeed;
    float _SlickStrength;
    float _FarWaveNormal;
    float4 _Absorption;
    float _AbsorptionScale;
    half4 _DeepColor;
    float _RefractionStrength;
    float _Smoothness;
    float _ScreenReflection;
    float _FresnelPower;
    float _FresnelMax;
    float _NormalAA;
    float _NormalAALimit;
    float _ScreenReflectionDistortion;
    float _ReflectionLimit;
    half4 _SSSColor;
    float _SSSStrength;
    half4 _FoamColor;
    float _FoamDetailSize;
    float _ShoreFoamWidth;
    float _ShoreFoam;
    float _ShoreFoamPulse;
    float _ContactFoamDepth;
    float _ContactFoam;
    float _SurfaceFoam;
    float _CrestFoam;
    float _SubFoam;
    float4 _ShoreMapRect;
    float4 _OceanCoverageRect;
    float _OceanCoverageOpen;
    float4 _ShoreFineRect;
    float4 _FoamSimRect;
    float4 _FoamSimFade;
    // Time since the last foam simulation step, in seconds.
    float _FoamSimAge;
    float _EdgeFade;
    float _DepthOffset;
    float _WaterZWrite;
    float _WaterColorMask;
    // Set by the Looga water body for each renderer: the weld line where a fall sheet starts (WaterWeldField).
    // xy = world XZ origin, zw = 1 / size. Zero = no weld. Params: x = distance from the weld line to the brink,
    // y = calm distance before the weld line, z = share of the ripples at the brink, all in meters.
    float4 _WaterWeldRect;
    float4 _WaterWeldParams;

    // Fall mode (_WATER_FALL). The fall properties of a fall material are copied onto the material of the water
    // that feeds the fall, so all other values are the same on both sides of the weld.
    float _FallNormalStrength;
    float _FallEndPin;
    float _FallSeaBoil;
    float _FallAirStart;
    float _FallAirOnset;
    float _FallMaxAir;
    float _FallPoolFoamSoftness;
    float _FallPoolRaftCover;
    float _FallPoolLength;
    float _FallPoolFoamReach;
    float _FallPoolAeration;
    half4 _FallAeratedColor;
    float _FallPoolOpenStart;
    float _FallPoolWarp;
    float _FallFoamShadow;
    half4 _FallTranslucencyColor;
    float4 _FallClearHandoff;
    float _FallEndFade;
    float _FallDepthEnd;
    float _FallDepthPushBack;
    float _FallPoolDepthBias;
    // Variation along the lip and break-up of the curtain (0 = an even sheet).
    float _FallJetVariation;
    float _FallJetBulge;
    float _FallGapShare;
    float _FallGapSpray;
    float _FallStrandFray;
    float _FallCometStrength;
CBUFFER_END

// Fixed settings. They were material properties, but every Kubera water material used the same value, so
// they are constants now. Change a value here to change it for all water. Grouped by topic.
// Wind waves and wave warp.
static const float4 WaveB = float4(0.8, -0.6, 0.15, 13);  // Wave B (Dir XZ, Steepness, Length)
static const float DetailSizeA = 6;  // Detail A Size (Meters)
static const float DetailSizeB = 2.7;  // Detail B Size (Meters)
static const float MacroSize = 40;  // Macro Size (Meters)
static const float SwellSize = 160;  // Swell Size (Meters)
static const float FarDetailScale = 4;  // Far Detail Scale
static const float SlickSize = 260;  // Wind Slick Size (Meters)
static const float WaveWarpStrength = 0.6;  // Wave Warp (Wavelengths)
static const float WaveWarpSize = 420;  // Wave Warp Size (Meters)
// Ocean waves (FFT), shore and plunge waves.
static const float OceanHeight = 1;  // Ocean Wave Height
static const float OceanShoreDepth = 4;  // Ocean Full Wave Depth (Meters)
static const float OceanRippleDepth = 0.4;  // Ocean Full Ripple Depth (Meters)
static const float OceanNormalStrength = 1;  // Ocean Normal Strength
static const float OceanFoam = 1;  // Ocean Whitecap Foam
static const float OceanFoamFalloff = 0.0075;  // Ocean Foam Distance Falloff
static const float ShoreWaveReach = 250;  // Shore Wave Reach (Meters)
static const float ShoreWaveSteepness = 0.35;  // Shore Wave Steepness
static const float SurfFoam = 1;  // Surf Foam
static const float SurfFoamTime = 1.5;  // Surf Foam Time (Seconds)
static const float PlungeWaveReach = 160;  // Plunge Wave Reach (Meters)
static const float PlungeFoam = 1.6;  // Plunge Foam
static const float PlungeFoamTime = 1.5;  // Plunge Foam Time (Seconds)
// Flow.
static const float FastNormal = 1.6;  // Fast Water Normal Strength
static const float FlowWaveDamping = 0.8;  // Fast Water Wave Damping
static const float TurbulenceStart = 2;  // Turbulence Start (m/s)
static const float TurbulenceFull = 7;  // Turbulence Full (m/s)
static const float RegimeTurbulence = 1;  // Regime Turbulence
static const float RegimeBoils = 0.15;  // Regime Boils Height (m)
// Light and reflection.
static const float MaxPath = 60;  // Max Path Through Water (Meters)
static const float FarSmoothness = 0.8;  // Far Smoothness
static const float ReflectionStrength = 1;  // Environment Reflection
static const float SunStrength = 1;  // Sun Highlight
static const float FresnelNormalFlatten = 0.5;  // Fresnel Normal Flatten
static const float SSSPower = 4;  // Crest Light Focus
static const float SSSDistortion = 0.4;  // Crest Light Normal Distortion
// Foam.
static const float ShoreFoamDepth = 0.8;  // Shore Foam Depth Without Shore Map (Meters)
static const float CrestFoamStart = 0.55;  // Crest Foam Start
static const float FoamSoftness = 0.15;  // Foam Edge Softness
static const float FoamTranslucency = 0.4;  // Foam Translucency
static const float FoamOcclusion = 0.35;  // Foam Occlusion
static const float SubFoamDepth = 0.25;  // Under-Water Foam Depth (Meters)
static const float FoamFadeDistance = 150;  // Foam Detail Fade Distance (Meters)
// Waterfall sheet.
static const float FallStreakWidth = 2.5;  // Streak Width (Meters)
static const float FallBulgeHeight = 0.35;  // Drop Bulge Height
static const float FallBoilHeight = 0.45;  // Plunge Boil Height
static const float FallEndSink = 0;  // End Sink (Meters)
static const float FallShellBulge = 1;  // Shell Bulge Scale
static const float FallShellCoverage = 0.55;  // Shell Coverage
static const float FallShellSoftness = 0.4;  // Shell Softness
static const float FallFoamNormal = 0.45;  // Foam Normal Strength
static const float FallClumpSize = 5;  // Clump Size (Meters)
static const float FallClumpPeriod = 0.35;  // Clump Length (Seconds)
static const float FallClumpHeight = 0.7;  // Clump Height (Meters)
static const float FallShellClump = 1.8;  // Shell Clump Scale
static const float FallClumpShadow = 0.5;  // Clump Hollow Shadow
static const float FallClumpNormal = 1;  // Clump Normal Strength
static const float FallJetSize = 24;  // Jet Size (Meters)
static const float FallBreakup = 0.15;  // Breakup Progress
static const float FallCometSize = 6;  // Cluster Size (Meters)
static const float FallCometLength = 0.25;  // Cluster Length (Seconds)
static const float FallFoamRim = 0.6;  // Edge Glow
static const float FallStartAir = 0.6;  // Start Air
static const float FallFullAirProgress = 0.3;  // Full Air Progress
static const float FallAirSoftness = 0.3;  // Air Edge Softness
static const float FallWallFoam = 0.5;  // Wall Foam
static const float FallWallFoamWidth = 2.5;  // Wall Foam Width (Meters)
static const float FallPoolFoamSize = 11;  // Pool Foam Size (Meters)
static const float FallPoolBoilLength = 8;  // Plunge Boil Length (Meters)
static const float FallPoolStreakWidth = 2.5;  // Pool Streak Width (Meters)
static const float FallPoolStreakLength = 14;  // Pool Streak Length (Meters)
static const float FallPoolBasinAeration = 0.75;  // Pool Basin Aeration
static const float FallPoolMilkyReach = 18;  // Pool Milky Reach (Meters)
static const float FallPoolBasinCover = 0.85;  // Pool Basin Cover
static const float FallPoolMinPath = 30;  // Pool Basin Min Path (Meters)
static const float FallPoolOpenFade = 30;  // Pool Open Fade (Meters)
static const float FallPoolTileSpeed = 5;  // Pool Foam Tile Speed (m/s)
static const float FallPoolSpread = 0.6;  // Pool Foam Spread
static const half4 FallFoamColor = half4(0.94, 0.96, 0.96999997, 1);  // Foam Color
static const float FallFoamWrap = 0.8;  // Foam Light Wrap
static const float FallTranslucency = 1.2;  // Backlight Strength
static const float FallMinPath = 6;  // Min Path Through Water (Meters)
static const float FallRefraction = 0.05;  // Refraction Strength
static const float FallStartFade = 0.5;  // Start Fade (Meters)

// The opaque depth, when LoogaWaterReflectionFeature puts the water surfaces into the camera depth texture for
// the transparent objects after the water (for example a height fog overlay). The water itself reads the depth of
// the opaque objects. Read with loads: the ocean variant has no free sampler slot.
TEXTURE2D_X_FLOAT(_LoogaOpaqueDepth);
float _LoogaOpaqueDepthOn;

// Read with the shared linear clamp sampler: the ocean variant has no free sampler slot.
TEXTURE2D(_WaterWeldMap);

// Span value of the weld field at an end of the weld line. Past the end it falls to 0 (WaterWeldField).
static const float WeldEndSpan = 0.45;
// Past an end of the weld line the distance to the brink grows by up to about this distance, in meters, so the calm
// and the rushing water fade out beside the end of the fall.
static const float WeldEndReach = 30.0;

// Rushing water at the brink: the height of its boils in meters, its white water, and how fast its bubbles hide the
// scene behind it (cloud = rush times this, up to 1).
static const float WeldRushBoils = 0.35;
static const float WeldRushWhiteWater = 0.25;
static const float WeldRushCloud = 3.0;

// Within this distance before the weld line the near ocean grid draws the water even where the coarse shore map
// has no water, so the body reaches the weld line exactly.
static const float WeldGridReach = 24.0;
// Shore data of open water near a weld line: the distance to the water edge and the water depth, in meters.
static const float WeldOpenShoreDistance = 100.0;
static const float WeldOpenDepth = 10.0;

// Width of the fade at the edge of the foam simulation window, in metres. WaterFoamSimulation.EdgeFade is the same.
static const float FoamSimEdgeFade = 24.0;
// Boils of fast water (LoogaBoils in LoogaWaterFoam.hlsl). The mesh moves with the boils where its vertices
// are closer than the first spacing and not past the second. The boils have their full height in water of
// the full depth, in meters. The light of the boils fades out between two view distances in meters.
static const float BoilMeshSpacing = 0.6;
static const float BoilMeshSpacingEnd = 1.6;
static const float BoilFullDepth = 2.0;
static const float BoilFadeStart = 80.0;
static const float BoilFadeEnd = 250.0;
// Blur radius of the simulated foam per metre of view distance, and the largest radius, in metres.
static const float FoamSimBlur = 0.04;
static const float FoamSimMaximumBlur = 12.0;
// Share of the fast speed where the simulated foam starts to replace the shader foam away from a shore,
// and where it replaces it fully. A sea drift is below the start, a river is above it.
static const float FoamSimFastStart = 0.2;
static const float FoamSimFastFull = 0.4;

// Set by LoogaWaterReflectionFeature for the current camera: the screen-space reflection of a flat mirror at each
// water texel (half resolution, with mip levels). rgb = reflected color x hit weight, a = hit weight.
TEXTURE2D(_LoogaWaterSsr);
// x: mip level count. y: 1 = the texture is valid for this camera. zw: size of level 0 in texels.
float4 _LoogaWaterSsrParams;
// z: 1 = the reflected colors are the final color of the previous frame, with the fog of the fog pass in them.
float4 _LoogaWaterReflectionColorParams;
// 1 while LoogaWaterReflectionFeature draws the water depth for the reflection trace.
float _LoogaWaterReflectionDepthPass;
// 1 while LoogaWaterReflectionFeature draws one water depth for both: the surface depth into the depth target and the
// calm depth of the reflection trace into the color target (red).
float _LoogaWaterMergedDepthPass;

// Set by LoogaPlanarReflection for the current camera. x: plane height in meters. y: weight, 0 = off.
// z: mip count. w: distortion by the surface normals, as a share of the screen.
TEXTURE2D(_LoogaPlanarReflection);
float4 _LoogaPlanarReflectionParams;
// 1 while the planar reflection camera renders.
float _LoogaWaterPlanarPass;
// Water within this height of the reflection plane uses the planar reflection, in meters.
static const float PlanarHeightTolerance = 0.25;

// Largest change of the screen-space reflection move from one pixel to the next, in pixels per pixel, for each wave.
// Above 1 the moved image folds over itself (see AddWarpedWave).
static const float ReflectionFoldLimit = 0.5;
// Below this visible share of the reflection, the water does not read the screen-space reflection.
static const float MinimumScreenReflection = 0.04;
// The water edge and the foam bands spread over at least this many pixels. A narrower band keeps its mean strength over
// the wider width, so it does not flicker with the sub-pixel jitter of TAA.
static const float EdgeFilterPixels = 2;

struct Attributes
{
    float4 positionOS : POSITION;
    // xy: world XZ flow in meters per second. z: surface alpha. w: mesh vertex spacing in meters.
    float4 flow : TEXCOORD0;
    #if defined(_WATER_FALL)
    // x: turbulence, y: aeration of the flow regime, 0 to 1, of the water at the weld. z: the pattern shift of the
    // grid, so the distance along the lip is sheet.x - z.
    float4 regime : TEXCOORD1;
    #else
    // x: turbulence, y: aeration of the flow regime, 0 to 1. Zero without a water network.
    float2 regime : TEXCOORD1;
    #endif
    #if defined(_WATER_FALL)
    // The sheet frame: the tangent points across the sheet and the flow runs down the bitangent.
    float3 normalOS : NORMAL;
    float4 tangentOS : TANGENT;
    // x = streak texture tiles per second of travel time (one value per sheet), y = flow speed, z = distance along
    // the surface past the brink
    // (negative before it), w = travel time of the water from the sheet start (seconds).
    float4 fallFlow : TEXCOORD2;
    // x = distance across the sheet, y = texture tiles along the flow from the start, z = progress (below 0 before
    // the brink, 0 to 1 on the drop, 1 to 2 over the pool), w = distance from the sheet start.
    float4 sheet : TEXCOORD3;
    // x = distance to the nearest wall or pier wake, y = water thickness, z = distance to the sheet end, w = 1 on a
    // foam shell over the jet. Distances in sheet units (meters times the frame scale).
    float4 extra : TEXCOORD4;
    #endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    // xy: world XZ before the waves move the vertex. The detail textures stay on the wave. z: crest
    // height from -1 to 1 (on a fall sheet: the distance along the lip). w: fog factor.
    float4 surface : TEXCOORD2;
    // xy: world XZ flow in meters per second. z: surface alpha. w: surface height before the waves.
    float4 flow : TEXCOORD3;
    // x: turbulence, y: aeration of the flow regime, 0 to 1.
    float2 regime : TEXCOORD4;
    #if defined(_WATER_FALL)
    float4 tangentWS : TEXCOORD5;
    float4 sheet : TEXCOORD6;
    float4 extra : TEXCOORD7;
    // x = tiles per second, y = speed, z = distance past the brink, w = travel time.
    float4 fallFlow : TEXCOORD8;
    #endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

// Set by LoogaWaterFall: the water clock as whole 1024 s periods (x) and the seconds in the period (y), and 1 while
// it is set (z). _Time.y is a float: after hours of editor time the fall textures moved in uneven steps.
float4 _LoogaWaterClock;

// Pixel sizes on the water (metres) between which the plunge whitecaps widen and fade. A whitecap band is about 1.5 m
// wide.
static const float PlungeFoamNearPixel = 0.04;
static const float PlungeFoamFarPixel = 0.25;

// The plunge chop: wave trains that run out from the plunge at these angles to the outward direction (radians),
// with these shares of the period and these heights. Their sum has short crests that cross, rise and fade.
static const float4 PlungeChopAngles = float4(-0.62, -0.21, 0.27, 0.71);
static const float4 PlungeChopPeriods = float4(1.0, 0.78, 1.21, 0.64);
static const float4 PlungeChopHeights = float4(1.0, 0.8, 0.7, 0.55);
static const float4 PlungeChopPhases = float4(0.13, 0.57, 0.31, 0.89);

// Share of the near grid radius over which the waves calm at the handover, on each side of the radius.
static const float GridHandoverBand = 0.15;

#endif
