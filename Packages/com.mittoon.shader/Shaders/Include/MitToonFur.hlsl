// MitToon Shader - fur shells (MitToon Fur). A geometry shader repeats each triangle as layers pushed out along the
// normal (drooping with gravity, swaying in the wind); procedural strands are cut out of every layer, thinner toward
// the tip, so no fur texture is needed. Lit like the base: main light (+ screen shadow), ambient, MitToon's light limits.
// Include after MitToonPassBIRP.hlsl.
#ifndef MITTOON_FUR_INCLUDED
#define MITTOON_FUR_INCLUDED

float  _FurLength, _FurLayers, _FurDensity, _FurThickness, _FurRandom, _FurRootDark, _FurLightWrap, _FurRim;
float  _FurGravity, _FurWind, _FurLodDistance;
float4 _FurColor, _FurTipColor, _FurMask_ST;
Texture2D _FurMask;

struct v2gFur
{
    float3 posWS : TEXCOORD0;
    float3 nWS   : TEXCOORD1;
    float2 uv0   : TEXCOORD2;
    float  len   : TEXCOORD3;   // strand length here (m); < 0 = hidden vertex
    UNITY_VERTEX_OUTPUT_STEREO
};
struct g2fFur
{
    float4 pos       : SV_POSITION;
    float3 posWS     : TEXCOORD0;
    float3 nWS       : TEXCOORD1;
    float2 uv0       : TEXCOORD2;
    float  layer     : TEXCOORD3;   // 0 at the skin, 1 at the tips
    float4 screenPos : TEXCOORD4;
    UNITY_VERTEX_OUTPUT_STEREO
};

v2gFur vertFur(appdata v)
{
    v2gFur o;
    UNITY_INITIALIZE_OUTPUT(v2gFur, o);
    UNITY_SETUP_INSTANCE_ID(v);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    v.vertex.xyz += LumiALBounceOS(v);
    o.posWS = LumiObjectToWorld(v.vertex.xyz);
    o.nWS = normalize(LumiObjectToWorldNormal(v.normal));
    o.uv0 = v.uv0;
    float m = _FurMask.SampleLevel(sampler_linear_clamp, LUMI_TF(_FurMask, v.uv0), 0).r;
    o.len = LumiHidden(v) ? -1 : _FurLength * 0.01 * m;
    return o;
}

[maxvertexcount(48)]
void geomFur(triangle v2gFur i[3], inout TriangleStream<g2fFur> ts)
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i[0]);   // single pass stereo: this eye's matrices for the shells
    if (min(i[0].len, min(i[1].len, i[2].len)) < 0 || max(i[0].len, max(i[1].len, i[2].len)) <= 1e-5) return;
    float3 c = (i[0].posWS + i[1].posWS + i[2].posWS) / 3.0;
    float dist = distance(c, LumiGetCameraPositionWS());
    if (dist > _FurLodDistance) return;   // far: the base surface alone (no shells)
    // fewer layers with distance (the strands are sub pixel there anyway)
    int n = clamp((int)round(_FurLayers * saturate(1.5 - dist / max(_FurLodDistance, 0.01))), 2, 16);
    float t = _Time.y;
    [loop] for (int l = 1; l <= n; l++)
    {
        float h = l / (float)n;
        [unroll] for (int k = 0; k < 3; k++)
        {
            g2fFur o;
            UNITY_INITIALIZE_OUTPUT(g2fFur, o);
            UNITY_TRANSFER_VERTEX_OUTPUT_STEREO(i[k], o);
            float len = i[k].len;
            float3 p = i[k].posWS + i[k].nWS * (len * h);
            float bend = len * h * h;   // the tips bend most
            p += float3(0, -1, 0) * (bend * _FurGravity);
            float w = sin(t * 2.1 + dot(i[k].posWS, float3(3.1, 1.7, 2.3))) * 0.6 + sin(t * 3.7 + dot(i[k].posWS, float3(-1.3, 2.9, 0.7))) * 0.4;
            p += float3(1, 0, 0.5) * (bend * _FurWind * w);
            o.posWS = p;
            o.nWS = i[k].nWS;
            o.uv0 = i[k].uv0;
            o.layer = h;
            o.pos = UnityWorldToClipPos(p);
            o.screenPos = ComputeScreenPos(o.pos);
            ts.Append(o);
        }
        ts.RestartStrip();
    }
}

float4 fragFur(g2fFur i) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    // strands: one per cell of the UV grid, its centre and height jittered; round, thinner toward its tip
    float2 g = i.uv0 * _FurDensity;
    float2 cell = floor(g);
    float2 f = frac(g) - 0.5 - (float2(LumiHash12(cell), LumiHash12(cell + 17.31)) - 0.5) * (_FurRandom * 0.5);
    float hgt = lerp(1.0, 0.35 + 0.65 * LumiHash12(cell + 41.7), _FurRandom);
    float r = _FurThickness * 0.5 * (1.0 - i.layer / hgt);
    clip(r - length(f));

    float2 uv = TRANSFORM_TEX(i.uv0, _MainTex);
    float3 albedo = LUMI_SAMPLE(_MainTex, uv).rgb * _Color.rgb;
    albedo *= lerp(_FurColor.rgb, _FurTipColor.rgb, i.layer);
    float occ = lerp(1.0 - _FurRootDark, 1.0, i.layer);

    float3 N = normalize(i.nWS);
    float3 V = normalize(LumiGetCameraPositionWS() - i.posWS);
    float3 L = normalize(_WorldSpaceLightPos0.xyz);
    float atten = 1;
#if defined(LUMI_HAS_SCREEN_SHADOW)
    atten = LumiSampleScreenShadow(i.screenPos.xy / i.screenPos.w);
#endif
    float lit = saturate((dot(N, L) + _FurLightWrap) / (1.0 + _FurLightWrap)) * atten;
    float3 light = LumiLimitLight(_LightColor0.rgb * lit + LumiSampleSH(N));
    float3 col = albedo * occ * light;
    col += light * (pow(1.0 - saturate(dot(N, V)), 3.0) * _FurRim * i.layer);   // the tips catch the light at the silhouette
    col = LumiFinalGrade(col, false);
    return float4(col, 1);
}

#endif
