// MitToon Shader - fur (MitToon Fur), built the way lilToon builds its fur: a geometry shader stands strips ("fins")
// from the root to the tip across every triangle (through its corners, edge centres and, with 3 layers, inner points),
// and a noise texture cuts them into strands that thin toward the tip. Direction / length: _FurVector (tangent space,
// w = length in m), turned by the vector map or the vertex colour, pulled down by gravity, randomised per corner, scaled
// by the length mask. Drawn like lilToon: transparent, cutout, or two pass (a shorter cutout core under transparent fur).
// MitToon additions: root / tip colours, light wrap, wind, a draw distance. Lit by the main light (+ screen shadow),
// ambient and the point / spot lights (add pass), within MitToon's light limits.
// Based on lilToon (MIT License, lilxyzw), see ThirdPartyNotices.txt. Include after MitToonPassBIRP.hlsl.
// LUMI_FUR_PRE: the cutout core pass of the two pass mode.
#ifndef MITTOON_FUR_INCLUDED
#define MITTOON_FUR_INCLUDED

#if defined(_LUMI_LIGHTVOLUMES) && !defined(UNITY_PASS_FORWARDADD)
    #define LUMI_FUR_LV 1
#endif
// _LUMI_FUR_L3 (3 layers, set from _FurLayerNum): the 3rd layer's room is reserved only where it is used
#if defined(_LUMI_FUR_L3)
    #define LUMI_FUR_MAXV 26
    #define LUMI_FUR_LAYERS 3
#else
    #define LUMI_FUR_MAXV 14
    #define LUMI_FUR_LAYERS 2
#endif

float4 _FurVector, _FurNoiseMask_ST, _FurColor, _FurTipColor, _FurRimColor;
float  _FurRenderMode, _FurVectorScale, _VertexColor2FurVector, _FurGravity, _FurRandomize, _FurAO, _FurLayerNum;
float  _FurRootOffset, _FurCutoutLength, _FurRimFresnelPower, _FurRimAntiLight, _FurLightWrap, _FurWind, _FurLodDistance;
Texture2D _FurNoiseMask, _FurMask, _FurLengthMask, _FurVectorTex;

struct v2gFur
{
    float3 posWS : TEXCOORD0;
    float3 nWS   : TEXCOORD1;
    float3 uv0   : TEXCOORD2;   // xy uv0, z object space height (the dissolve's height mode)
    float4 fur   : TEXCOORD3;   // xyz: root to tip (world, m), w: length mask (< 0 = hidden vertex)
    uint   vid   : TEXCOORD4;
#if defined(LUMI_FUR_LV)
    float3 amb   : TEXCOORD5;   // light volumes per vertex, as the body has them
#endif
    LUMI_FOG_COORDS(6)            // per vertex: the fins are far shorter than the fog changes over
    UNITY_VERTEX_OUTPUT_STEREO
};
// kept small: the fins' cost is mostly the geometry shader's output (vertex count x size). The screen position is
// rebuilt per pixel from the world position (exact: both are linear in it)
struct g2fFur
{
    float4 pos  : SV_POSITION;
    float4 posL : TEXCOORD0;   // xyz world position, w layer (0 at the root, 1 at the tip)
    float4 nF   : TEXCOORD1;   // xyz normal, w fog factor
    float3 uv0  : TEXCOORD2;   // xy uv0, z object space height of the root
#if defined(LUMI_FUR_LV)
    float3 amb  : TEXCOORD3;
#endif
    UNITY_VERTEX_OUTPUT_STEREO
};
struct LumiFurFog { float fogFactor; };

// lilToon's normal blend (fur direction + vertex colour / vector map)
float3 LumiFurBlend(float3 a, float3 b) { return float3(a.xy + b.xy, a.z * b.z); }

v2gFur vertFur(appdata v, uint vid : SV_VertexID)
{
    v2gFur o;
    UNITY_INITIALIZE_OUTPUT(v2gFur, o);
    UNITY_SETUP_INSTANCE_ID(v);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
#if defined(LUMI_FUR_PRE)
    // the core pass draws nothing in the other modes: first of all, so that the upload removes the pass (see IdlePasses)
    if (_FurRenderMode < 1.5) { o.fur.w = -1; return o; }
#endif
    v.vertex.xyz += LumiALBounceOS(v);
    // moved like the body (FPS mode, sway), so the fur stays on it
#if defined(_LUMI_FPSMODE)
    if (_FPSTarget > 0.5) v.vertex.xyz += LumiFPSOffsetOS(v.vertex.xyz, v.normal);
#endif
    o.posWS = LumiObjectToWorld(v.vertex.xyz);
    // no fins from here: MitToon's shadow light adds no light to the fur; well past the draw distance (geomFur measures from
    // the triangle's centre, hence the margin)
    bool none = distance(o.posWS, LumiGetCameraPositionWS()) > _FurLodDistance * 1.25 + 0.5;
#if defined(UNITY_PASS_FORWARDADD)
    none = none || LumiIsKageLight();
#endif
    [branch] if (none) { o.fur.w = -1; return o; }
    if (_WobbleStrength > 0.0001)
    {
        o.posWS += LumiWobbleWS(o.posWS, v);
        v.vertex.xyz = mul(unity_WorldToObject, float4(o.posWS, 1)).xyz;
    }
    o.nWS = normalize(LumiObjectToWorldNormal(v.normal));
    o.uv0 = float3(v.uv0, v.vertex.y);
    o.vid = vid;
    LUMI_TRANSFER_FOG(o, UnityWorldToClipPos(o.posWS));

    float3 t = v.tangent.xyz;
    if (dot(t, t) < 1e-6) t = cross(v.normal, abs(v.normal.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0));   // no tangents
    float3 b = normalize(cross(v.normal, t)) * ((abs(v.tangent.w) > 0.5 ? v.tangent.w : 1.0) * length(v.normal));
    float3x3 tbn = float3x3(t, b, v.normal);
    float2 uvMain = LumiMainUV(v.uv0);
    float3 fv = _FurVector.xyz + float3(0, 0, 0.001);
    if (_VertexColor2FurVector > 0.5) fv = LumiFurBlend(fv, v.color.xyz);
    fv = LumiFurBlend(fv, LumiUnpackNormal(_FurVectorTex.SampleLevel(sampler_trilinear_repeat, uvMain, 0), _FurVectorScale));
    fv = mul(normalize(fv), tbn) * _FurVector.w;
#if defined(LUMI_FUR_PRE)
    fv *= _FurCutoutLength;
#endif
    fv = mul((float3x3)unity_ObjectToWorld, fv);
    fv.y -= _FurGravity * length(fv);
    o.fur.xyz = fv;
    o.fur.w = LumiHidden(v) ? -1 : _FurLengthMask.SampleLevel(sampler_trilinear_repeat, uvMain, 0).r;
#if defined(LUMI_FUR_LV)
    float4 p0, p1, p2;
    LumiLVVertex(o.posWS, o.nWS, p0, p1, p2);
    LumiSetupAmbient(p0, p1, p2, o.posWS, o.nWS, 0, 0, 0, false);
    o.amb = LumiSampleSH(o.nWS);
#endif
    return o;
}

// one root / tip pair at barycentric f: the strip runs through these pairs. Clip positions are linear in the world
// position, so they are mixed from the corners' (cR roots, cT tips) instead of projected again
void LumiFurAppend(inout TriangleStream<g2fFur> ts, g2fFur o, v2gFur i[3], float3 fv[3], float4 cR[3], float4 cT[3], float3 f)
{
    float3 p = i[0].posWS * f.x + i[1].posWS * f.y + i[2].posWS * f.z;
    o.nF = float4(i[0].nWS * f.x + i[1].nWS * f.y + i[2].nWS * f.z, i[0].fogFactor * f.x + i[1].fogFactor * f.y + i[2].fogFactor * f.z);
    o.uv0 = i[0].uv0 * f.x + i[1].uv0 * f.y + i[2].uv0 * f.z;
#if defined(LUMI_FUR_LV)
    o.amb = i[0].amb * f.x + i[1].amb * f.y + i[2].amb * f.z;
#endif
    [unroll] for (int k = 0; k < 2; k++)
    {
        o.posL = float4(k > 0 ? p + fv[0] * f.x + fv[1] * f.y + fv[2] * f.z : p, k);
        o.pos = k > 0 ? cT[0] * f.x + cT[1] * f.y + cT[2] * f.z : cR[0] * f.x + cR[1] * f.y + cR[2] * f.z;
#if defined(LUMI_FUR_PRE)
        // the core sits a hair behind the transparent fur drawn over it
    #if defined(UNITY_REVERSED_Z)
        o.pos.z -= k > 0 ? 1e-6 : 1e-7;
    #else
        o.pos.z += k > 0 ? 1e-6 : 1e-7;
    #endif
#endif
        ts.Append(o);
    }
}

// > 0 where the clip position is beyond the side planes (x right, x left, y top, y bottom)
float4 LumiFurOut(float4 c) { return float4(c.x > c.w, c.x < -c.w, c.y > c.w, c.y < -c.w); }

[maxvertexcount(LUMI_FUR_MAXV)]
void geomFur(triangle v2gFur i[3], inout TriangleStream<g2fFur> ts)
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i[0]);   // single pass stereo: this eye's matrices for the fins
    if (min(i[0].fur.w, min(i[1].fur.w, i[2].fur.w)) < 0) return;
    float3 c = (i[0].posWS + i[1].posWS + i[2].posWS) / 3.0;
    float dist = distance(c, LumiGetCameraPositionWS());
    if (dist > _FurLodDistance) return;   // far: the base surface alone
    int layers = clamp((int)round(_FurLayerNum * saturate(1.5 - dist / max(_FurLodDistance, 0.01))), 1, LUMI_FUR_LAYERS);   // fewer fins far away

    // per corner randomness from the triangle's vertex ids (each corner of a shared vertex differs), the length
    // mask, then the wind sway at the tips
    float3 fv[3];
    uint3 ids = uint3(i[0].vid, i[1].vid, i[2].vid);
    float t = _Time.y;
    [unroll] for (int k = 0; k < 3; k++)
    {
        uint sum = ids.x * (k == 0 ? 3u : 1u) + ids.y * (k == 1 ? 3u : 1u) + ids.z * (k == 2 ? 3u : 1u);
        uint3 h = sum * uint3(1597334677U, 3812015801U, 2912667907U);
        float3 rnd = normalize(float3(h) * (2.0 / 4294967295.0) - 1.0);
        fv[k] = (i[k].fur.xyz + rnd * (_FurVector.w * _FurRandomize)) * i[k].fur.w;
        float w = sin(t * 2.1 + dot(i[k].posWS, float3(3.1, 1.7, 2.3))) * 0.6 + sin(t * 3.7 + dot(i[k].posWS, float3(-1.3, 2.9, 0.7))) * 0.4;
        fv[k] += float3(1, 0, 0.5) * (length(fv[k]) * _FurWind * w);
    }
    if (max(dot(fv[0], fv[0]), max(dot(fv[1], fv[1]), dot(fv[2], fv[2]))) < 1e-12) return;

    // off screen: every root and tip beyond the same side of the view (the fins lie within them)
    float4 cR[3], cT[3];
    [unroll] for (int c2 = 0; c2 < 3; c2++) { cR[c2] = LumiPerspectiveRemoval(UnityWorldToClipPos(i[c2].posWS)); cT[c2] = LumiPerspectiveRemoval(UnityWorldToClipPos(i[c2].posWS + fv[c2])); }
    if (any(LumiFurOut(cR[0]) * LumiFurOut(cR[1]) * LumiFurOut(cR[2]) * LumiFurOut(cT[0]) * LumiFurOut(cT[1]) * LumiFurOut(cT[2]))) return;
    if (max(max(max(cR[0].w, cR[1].w), max(cR[2].w, cT[0].w)), max(cT[1].w, cT[2].w)) <= 0) return;   // behind the camera

    g2fFur o;
    UNITY_INITIALIZE_OUTPUT(g2fFur, o);
    UNITY_TRANSFER_VERTEX_OUTPUT_STEREO(i[0], o);
    if (layers == 1)
    {
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 0, 0));
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(0, 1, 0));
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(0, 0, 1));
    }
    else
    {
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 0, 0));
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(0, 1, 1) / 2.0);
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(0, 1, 0));
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 0, 1) / 2.0);
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(0, 0, 1));
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 1, 0) / 2.0);
    }
#if defined(_LUMI_FUR_L3)
    if (layers >= 3)
    {
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 4, 1) / 6.0);
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(0, 1, 1) / 2.0);
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 1, 4) / 6.0);
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 0, 1) / 2.0);
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(4, 1, 1) / 6.0);
        LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 1, 0) / 2.0);
    }
#endif
    LumiFurAppend(ts, o, i, fv, cR, cT, float3(1, 0, 0));
    ts.RestartStrip();
}

// albedo and alpha of a fin pixel (lilToon's fur alpha / AO): the strand's noise value against the height on the fin,
// cubed for cutout, squared for transparent; the root offset widens the root
float4 LumiFurSurface(g2fFur i, bool cut)
{
    float layer = i.posL.w;
    float sh = layer - layer * _FurRootOffset + _FurRootOffset;
    float ab = abs(sh);
    float noise = _FurNoiseMask.Sample(sampler_trilinear_repeat, i.uv0.xy * _FurNoiseMask_ST.xy + _FurNoiseMask_ST.zw).r;
    float a = cut ? saturate(noise - sh * ab * ab * ab + 0.25) : saturate(noise - sh * ab * ab);
    float2 uv = LumiMainUV(i.uv0.xy);
    float4 c = LUMI_SAMPLE(_MainTex, uv) * _Color;
    c.rgb *= lerp(_FurColor.rgb, _FurTipColor.rgb, layer);
    if (cut)
    {
        float ao = _FurAO * saturate(1.0 - fwidth(layer));
        c.rgb *= layer * ao * 2.0 + 1.0 - ao;
    }
    else c.rgb *= saturate(1.0 - noise + noise * layer) * _FurAO * 1.25 + 1.0 - _FurAO;
    c.a *= a * LUMI_SAMPLE(_FurMask, uv).r;
    if (cut)
    {
        c.a = saturate(c.a * 5.0 - 2.0);
        if (c.a <= 0) discard;
    }
    else clip(c.a - 0.001);
    return c;
}

bool LumiFurCut()
{
#if defined(LUMI_FUR_PRE)
    return true;
#else
    return abs(_FurRenderMode - 1.0) < 0.5;
#endif
}

// lilToon's fur rim: the tips catch the light at the silhouette, less where the light is already bright (anti light)
float3 LumiFurRim(float3 N, float3 V, float layer, float3 lightCol)
{
    float3 inv = saturate((1.0 - lightCol) * sqrt(lightCol));
    float f = pow(saturate(1.0 - abs(dot(N, V))), _FurRimFresnelPower);
    return layer * f * lerp(1.0, dot(inv, 1.0 / 3.0), _FurRimAntiLight) * _FurRimColor.rgb * lightCol;
}

// the body's dissolve, near dither and distance fade, so the fur goes with it
#if defined(_LUMI_DISSOLVE) || defined(_LUMI_DISTFADE)
    #define LUMI_FUR_FX 1
LumiInputData LumiFurInput(g2fFur i)
{
    LumiInputData d = (LumiInputData)0;
    d.posWS = i.posL.xyz; d.uv0 = i.uv0.xy; d.pixelPos = i.pos.xy;
    d.posOS = float3(0, i.uv0.z, 0);   // from the vertex stage (no instance id here)
    return d;
}
#endif

#if !defined(UNITY_PASS_FORWARDADD)
float4 fragFur(g2fFur i) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
#if defined(LUMI_FUR_FX)
    LumiInputData d = LumiFurInput(i);
    LumiSurface fx = (LumiSurface)0;
    LumiApplyDissolve(d, fx);
    LumiNearDither(d);
#endif
    float4 s = LumiFurSurface(i, LumiFurCut());
    float3 N = normalize(i.nF.xyz);
    float3 V = normalize(LumiGetCameraPositionWS() - i.posL.xyz);
    float3 L = normalize(_WorldSpaceLightPos0.xyz);
    float atten = 1;
#if defined(LUMI_HAS_SCREEN_SHADOW) && !defined(UNITY_PASS_FORWARDADD)
    float4 sp = ComputeScreenPos(LumiPerspectiveRemoval(UnityWorldToClipPos(i.posL.xyz)));
    atten = LumiSampleScreenShadow(sp.xy / sp.w);
#endif
    float lit = saturate((dot(N, L) + _FurLightWrap) / (1.0 + _FurLightWrap)) * atten;
#if defined(LUMI_FUR_LV)
    float3 sh = i.amb;
#else
    float3 sh = LumiSampleSH(N);
#endif
    float3 col = s.rgb * LumiLimitLight(_LightColor0.rgb * lit + sh);
    col += LumiFurRim(N, V, i.posL.w, LumiLimitLight(_LightColor0.rgb + sh));
#if defined(LUMI_FUR_FX)
    col += fx.emission;
    col = LumiDistanceFade(col, d, false);
#endif
    col = LumiFinalGrade(col, false);
    LumiFurFog fg; fg.fogFactor = i.nF.w;
    LUMI_APPLY_FOG(fg, col);
    return float4(col, LumiFurCut() ? 1.0 : s.a);
}

#else
// point / spot lights on the fur (blended One One, so transparent fur scales its light by its alpha)
float4 fragFurAdd(g2fFur i) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    if (LumiIsKageLight()) discard;   // MitToon's shadow light adds no light
#if defined(LUMI_FUR_FX)
    LumiInputData d = LumiFurInput(i);
    LumiSurface fx = (LumiSurface)0;
    LumiApplyDissolve(d, fx);
    LumiNearDither(d);
#endif
    float4 s = LumiFurSurface(i, LumiFurCut());
    float3 lc = _LightColor0.rgb * LumiAddLightFalloff(i.posL.xyz);
    if (_AddLightIgnoreDirectional > 0.5 && _WorldSpaceLightPos0.w < 0.5) lc = 0;
    float3 N = normalize(i.nF.xyz);
    float3 V = normalize(LumiGetCameraPositionWS() - i.posL.xyz);
    float3 L = normalize(_WorldSpaceLightPos0.xyz - i.posL.xyz * _WorldSpaceLightPos0.w);
    float lit = saturate((dot(N, L) + _FurLightWrap) / (1.0 + _FurLightWrap));
    float3 col = s.rgb * lc * lit + LumiFurRim(N, V, i.posL.w, lc);
#if defined(LUMI_FUR_FX)
    col = LumiDistanceFade(col, d, true);
#endif
    col = LumiFinalGrade(col, true);
    LumiFurFog fg; fg.fogFactor = i.nF.w;
    LUMI_APPLY_FOG_BLACK(fg, col);
    return float4(col * (LumiFurCut() ? 1.0 : s.a), 0);
}
#endif

#endif
