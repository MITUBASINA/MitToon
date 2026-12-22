// MitToon Shader - per pixel screen space effects using the camera depth texture (no post process needed)
// Requires: LumiSampleSceneEyeDepth, LumiDepthTextureAvailable, LumiWorldToClip, LumiComputeScreenPos (Platform file)
#ifndef MITTOON_SCREENSPACE_INCLUDED
#define MITTOON_SCREENSPACE_INCLUDED

#include "MitToonCommon.hlsl"

// ---- Sample rotation (2x2 quad) ---------------------------------------------------------------------------------
// The screen space effects take few samples per pixel. The 4 pixels of each 2x2 quad turn their samples by 4 evenly
// spaced amounts and the results are averaged over the quad through the fine screen derivatives: 4 times the samples
// for free, and no random dots (the same pattern everywhere, a continuous result). Neighbours at another depth are left
// out (no halo). The Blur setting smooths the rest. (posWS / radiusM / seed: kept for the call sites, unused.)
float LumiSSNoise(float2 pixel, float3 posWS, float radiusM, float seed)
{
    float2 p = fmod(floor(pixel), 2.0);
    return frac(0.5 + p.x * 0.25 + p.y * 0.5);
}
#if defined(SHADER_API_D3D11) || defined(SHADER_API_VULKAN) || defined(SHADER_API_METAL) || defined(SHADER_API_GLCORE)
    #define LUMI_DDX(v) ddx_fine(v)
    #define LUMI_DDY(v) ddy_fine(v)
#else
    #define LUMI_DDX(v) ddx(v)
    #define LUMI_DDY(v) ddy(v)
#endif
// call in uniform control flow (not inside a per pixel branch)
float4 LumiQuadSmooth(float4 v, float z, float2 pixel)
{
    float2 sg = 1.0 - 2.0 * fmod(floor(pixel), 2.0);   // +1: the quad neighbour is right / below, -1: left / above
    float tol = 0.004 + z * 0.015;
    float4 vx = v + LUMI_DDX(v) * sg.x;
    float wx = saturate(1.0 - abs(LUMI_DDX(z)) / tol);
    float4 h = (v + vx * wx) / (1.0 + wx);
    float4 hy = h + LUMI_DDY(h) * sg.y;
    float wy = saturate(1.0 - abs(LUMI_DDY(z)) / tol);
    float4 a = (h + hy * wy) / (1.0 + wy);
    return a;
}

// 1 when a depth texture is bound. The depth of this very pixel is NOT compared with our own depth: in the VRChat
// main view and in mirrors the depth texture can be rendered at another resolution / with another camera setup, so
// such a check switched the effects off there although the depth was usable.
// 1 when the depth texture really belongs to this camera: it must hold our own surface at our pixel.
// Cameras that do not make one (VRChat avatar previews, some mirrors / stream cameras) can still see the depth texture
// of another camera; reading it would put rims, AO and contact shadows in random places (white wash, colored fringes).
float LumiDepthValidity(float2 screenUV, float eyeDepth)
{
    if (!LumiDepthTextureAvailable()) return 0;
    float tol = 0.03 * lumiAvatarScale + eyeDepth * 0.03;
    return 1.0 - smoothstep(tol, tol * 2.0, abs(LumiSampleSceneEyeDepth(screenUV) - eyeDepth));
}

// Eye depth our own flat surface (normal nV, view space) would have at another screen UV: exact ray / plane
// intersection, so slopes are not mistaken for depth jumps. Works with asymmetric (VR) and oblique (mirror) frustums.
float LumiPlaneDepth(float3 nV, float2 uv0, float D0, float2 uvS)
{
    float4x4 P = UNITY_MATRIX_P;
    if (P._m33 != 0.0) return D0;   // orthographic
    float2 n0 = float2(uv0.x * 2.0 - 1.0, (uv0.y * 2.0 - 1.0) * _ProjectionParams.x);
    float2 nS = float2(uvS.x * 2.0 - 1.0, (uvS.y * 2.0 - 1.0) * _ProjectionParams.x);
    float3 P0 = float3((n0.x + P._m02) / P._m00, (n0.y + P._m12) / P._m11, -1.0) * D0;
    float3 dir = float3((nS.x + P._m02) / P._m00, (nS.y + P._m12) / P._m11, -1.0);
    float den = dot(nV, dir);
    if (abs(den) < 0.05) return D0;
    float D = dot(nV, P0) / den;
    return D > 0.0 ? D : D0;
}

// The plane the depth tests compare with: the triangle's own plane (screen derivatives of the position, set per pixel
// in LumiBuildInput), which is what the depth texture holds. The vertex normal can lean far from it (normals split at
// UV seams, custom normals): its plane then misses the real surface and the tests saw steps that are not there (offset
// rim / AO lines along UV seams).
static float3 lumiGeoN = float3(0, 0, 1);
static bool lumiGeoNSet = false;
float3 LumiPlaneNormalVS(float3 N) { return normalize(LumiWorldToViewDir(lumiGeoNSet ? lumiGeoN : N)); }

float2 LumiWorldToScreenUV(float3 posWS, out float eyeDepth)
{
    float4 cs = LumiWorldToClip(posWS);
    float4 sp = LumiComputeScreenPos(cs);
    eyeDepth = cs.w;
    return sp.xy / sp.w;
}

// Normal oriented hemisphere SSAO. returns visibility (1 = unoccluded)
// returns visibility (1 = unoccluded). mask = SSAO mask value (1 = full effect).
// With the default settings this is exactly the original hemisphere SSAO; every extra setting is neutral at its default.
float LumiSSAOPass(float3 posWS, float3 N, float3 t, float3 b, float2 uv0, float3 nV, float eyeDepth,
                   float R, float noise, int n, float softD, float softH, float pixPerM)
{
    float fall = 1.0 / max(1.0 - _SSAOFalloff, 1e-3);
    float occ = 0, cnt = 0;
    float2 sc0; sincos(noise * 6.2831853, sc0.y, sc0.x);   // the angle steps by the golden angle: no sin / cos per sample
    [loop] for (int i = 0; i < n; i++)
    {
        float fi = (i + 0.5) / n;
        float r = sqrt(fi);
        float h = sqrt(1.0 - fi);
        float c = sc0.x, s = sc0.y;
        sc0 = float2(c * -0.73736888 - s * 0.67549029, c * 0.67549029 + s * -0.73736888);
        float len = frac(fi * 7.31 + noise);
        len = lerp(0.1, 1.0, len * len);
        float o;
        [branch] if (_SSAOMethod < 0.5)
        {
            // horizon: scene depth against our own tangent plane, height over screen distance = horizon slope
            float rp = max(len * R * 0.6 * pixPerM, 1.0);
            float2 uvS = uv0 + float2(c, s) * rp / _ScreenParams.xy;
            if (any(uvS < 0) || any(uvS > 1)) continue;   // off screen: unknown, left out
            float hh = LumiPlaneDepth(nV, uv0, eyeDepth, uvS) - LumiSampleSceneEyeDepth(uvS) - _SSAOBias;
            o = smoothstep(0.1, softH, hh * pixPerM / rp) * saturate((2.0 * R * _SSAOThickness - hh) / R);
        }
        else
        {
            float3 dir = t * (c * r) + b * (s * r) + N * h;
            float3 p = posWS + N * _SSAOBias + dir * (R * len);
            float sDepth;
            float2 uv = LumiWorldToScreenUV(p, sDepth);
            if (any(uv < 0) || any(uv > 1)) continue;
            float scene = LumiSampleSceneEyeDepth(uv);
            float diff = sDepth - scene;
            float range = saturate(R * _SSAOThickness / max(abs(eyeDepth - scene), 1e-4));
            o = smoothstep(0.002, 0.002 + softD, diff) * range;
        }
        occ += o * (1.0 - saturate((len - _SSAOFalloff) * fall));   // falloff 1 = no falloff
        cnt += 1.0;
    }
    return occ / max(cnt, n * 0.5);   // (near the border: the samples on screen, at least half the weight)
}

// Smooth: a fixed spiral rotated across the 2x2 quad. LumiQuadSmooth combines
// the visibility values across pixels of similar depth. No separate depth pretest.
float LumiSmoothAO(float2 uv, float3 normal, float2 ray, float depth, float2 uvPerM,
                   float radius, float2 turn, int count)
{
    float invN = rcp((float)count);
    float invR = rcp(max(radius, 1e-5));
    float bias = _SSAOBias * lumiAvatarScale * invR;
    float invThickness = rcp(max(_SSAOThickness, 0.1));
    float fade = rcp(max(1.0 - _SSAOFalloff, 1e-3));
    float occ = 0;
    [loop] for (int i = 0; i < count; ++i)
    {
        float r = (i + 0.5) * invN;
        float2 offset = turn * (r * (0.62 + 0.24 * r));
        float2 sampleUV = uv + offset * (radius * uvPerM);
        // Rotate by 123.75 degrees, distinct from the quarter turns within the quad.
        turn = float2(-0.55557023 * turn.x - 0.83146961 * turn.y, 0.83146961 * turn.x - 0.55557023 * turn.y);
        float scene = LumiSampleSceneEyeDepth(saturate(sampleUV));
        float dz = (scene - depth) * invR;
        // Vector from the surface to the sampled point, in view space and units of radius.
        float2 xy = offset * (UNITY_MATRIX_P._m33 != 0.0 ? 1.0 : scene / max(depth, 0.05)) + ray * dz;
        float h = dot(normal, float3(xy, -dz)) - bias;
        float length2 = dot(xy, xy) + dz * dz;
        float cosine = saturate(h * rsqrt(max(length2, 1e-6)));
        cosine *= 1.35 - 0.35 * cosine;
        // A soft depth tail avoids cutting a white band into a nearby contact.
        // Suppress unrelated foreground silhouettes beyond the local thickness.
        float dz2 = dz * dz * invThickness * invThickness;
        float weight = saturate(1.0 - dz2 * 0.029) / (1.0 + dz2 * lerp(0.32, 0.075, _SSAOSoftness));
        weight *= 1.0 - r * r * (0.7 + 0.3 * _SSAOSoftness);
        weight *= 1.0 - saturate((r - _SSAOFalloff) * fade);
        if (all(sampleUV >= 0.0) && all(sampleUV <= 1.0)) occ += cosine * weight;
    }
    return occ * (2.45 * invN);
}

// the horizon / hemisphere methods against our own surface plane: how much is covered (0 = nothing).
// A function of its own, so that its [branch]es are not inside the [branch] on the method: with the settings as
// constants (upload) the compiler drops that one and hands its attribute to them ("duplicate attribute branch")
float LumiPlaneAO(float3 posWS, float3 N, float2 uv0, float eyeDepth, float R, float noise, int n, bool mid, bool multi)
{
    float3 pV = LumiPlaneNormalVS(N);
    float pixPerM = _ScreenParams.y * 0.5 * LumiProjScaleY() / max(eyeDepth, 0.05);
    {
        // early out: 4 depth reads around the pixel. When nothing there is in front of our own surface plane
        // (open, flat areas: most of the screen) no sample can be occluded either.
        float rPix = R * max(multi ? max(_SSAOFarScale, 1.0) : 1.0, mid ? max(_SSAOMidScale, 1.0) : 1.0) * 0.6 * pixPerM;
        float2 px = max(rPix, 1.0) / _ScreenParams.xy;
        const float2 offs[4] = { float2(1, 0.7), float2(-1, -0.7), float2(-0.7, 1), float2(0.7, -1) };
        float occl = 0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float2 uvS = saturate(uv0 + px * offs[k]);
            occl = max(occl, LumiPlaneDepth(pV, uv0, eyeDepth, uvS) - LumiSampleSceneEyeDepth(uvS));
        }
        [branch] if (occl < 0.004 * lumiAvatarScale) return 0;
    }
    float3 t = normalize(cross(N, abs(N.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0)));
    float3 b = cross(N, t);
    float softD = max(0.01 * _SSAOSoftness / 0.35, 0.001) * lumiAvatarScale;   // 0.35 = 1 cm, the original range
    float softH = 0.1 + lerp(0.1, 1.5, _SSAOSoftness);
    // multi scale: near (the base radius), mid and far passes, each weighted; the wider ones only cost when used
    float o = _SSAONearWeight * LumiSSAOPass(posWS, N, t, b, uv0, pV, eyeDepth, R, noise, n, softD, softH, pixPerM);
    [branch] if (mid)
        o += _SSAOMidWeight * LumiSSAOPass(posWS, N, t, b, uv0, pV, eyeDepth, R * _SSAOMidScale, frac(noise + 0.25), n, softD, softH, pixPerM);
    [branch] if (multi)
        o += _SSAOFarWeight * LumiSSAOPass(posWS, N, t, b, uv0, pV, eyeDepth, R * _SSAOFarScale, frac(noise + 0.5), n, softD, softH, pixPerM);
    return o;
}

float LumiSSAO(float3 posWS, float3 N, float eyeDepth, float2 pixel, float validity, float mask)
{
#if defined(_LUMI_SSAO)
    float fade = 1.0 - LumiRemap(eyeDepth, _SSAOMaxDistance * min(_SSAOFadeStart, 0.999), _SSAOMaxDistance);
    float amount = validity * saturate(fade) * lerp(1.0, mask, _SSAOMaskStrength);
    if (amount <= 0.001 || _SSAOStrength <= 0.0) return 1;

    float R = _SSAORadius * lumiAvatarScale * lerp(1.0, max(eyeDepth, 0.25), _SSAODistanceScale);
    bool multi = _SSAOFarWeight > 0.001;
    bool mid = _SSAOMidWeight > 0.001;
    float d0;
    float2 uv0 = LumiWorldToScreenUV(posWS, d0);
    float3 nV = normalize(LumiWorldToViewDir(N));
    float noise = lerp(0.5, LumiSSNoise(pixel, posWS, R, 0), _SSAOJitter);
    int n = (int)clamp(_SSAOSamples, 4, 8);   // capped: every sample is a depth read per pixel
    float o = 0;
    [branch] if (_SSAOMethod > 1.5)
    {
        float4x4 P = UNITY_MATRIX_P;
        float2 projection = float2(P._m00, P._m11 * _ProjectionParams.x);
        float2 ray = ((uv0 * 2.0 - 1.0) + float2(P._m02, P._m12 * _ProjectionParams.x)) / projection;
        if (P._m33 != 0.0) ray = 0;
        float2 uvPerM = 0.5 * projection / (P._m33 != 0.0 ? 1.0 : max(eyeDepth, 0.05));
        float2 turn;
        // Offset the spiral from the axes. A fixed orientation avoids stipple and temporal shimmer.
        sincos(noise * 6.2831853 + 0.19, turn.y, turn.x);
        if (_SSAONearWeight > 0.0) o = _SSAONearWeight * LumiSmoothAO(uv0, nV, ray, eyeDepth, uvPerM, R, turn, n);
        if (mid) o += _SSAOMidWeight * LumiSmoothAO(uv0, nV, ray, eyeDepth, uvPerM, R * _SSAOMidScale, float2(-turn.y, turn.x), n);
        if (multi) o += _SSAOFarWeight * LumiSmoothAO(uv0, nV, ray, eyeDepth, uvPerM, R * _SSAOFarScale, -turn, n);
    }
    else o = LumiPlaneAO(posWS, N, uv0, eyeDepth, R, noise, n, mid, multi);
    // view angle correction: surfaces seen edge on catch their own neighbours as occluders and turn too dark
    o *= lerp(1.0, smoothstep(0.0, 0.45, saturate(nV.z)), _SSAOViewFix);

    // shaping: neutral at the defaults (power 1, contrast 1, minimum 0)
    float vis = saturate(1.0 - o * _SSAOStrength * amount);
    vis = pow(vis, _SSAOPower);
    float va = pow(vis, _SSAOContrast), vb = pow(1.0 - vis, _SSAOContrast);
    vis = va / max(va + vb, 1e-5);   // S curve, 0 and 1 stay fixed
    return lerp(_SSAOMin * amount, 1.0, vis);
#else
    return 1;
#endif
}

// Short screen space ray toward the light (hair onto face, collar onto neck ...). returns visibility
// mask = receive mask value (1 = full effect). With the default settings this is exactly the original contact shadow.
float LumiContactShadow(float3 posWS, float3 N, float3 L, float eyeDepth, float2 pixel, float validity, float mask)
{
#if defined(_LUMI_CONTACTSHADOW)
    float amount = validity * lerp(1.0, mask, _ContactShadowMaskStrength);
    if (_ContactShadowMaxDistance > 0.01)
        amount *= 1.0 - LumiRemap(eyeDepth, _ContactShadowMaxDistance * 0.7, _ContactShadowMaxDistance);
    if (amount <= 0.001) return 1;
    float scale = lerp(1.0, max(eyeDepth, 0.25), _ContactShadowDistanceScale) * lumiAvatarScale;
    float len = _ContactShadowLength * scale, thick = _ContactShadowThickness * scale;
    int steps = (int)clamp(_ContactShadowSteps, 4, 8);
    float jitter = lerp(0.5, LumiSSNoise(pixel, posWS, len, 17), _ContactShadowJitter);
    float3 start = posWS + N * (_ContactShadowBias * lumiAvatarScale);
    float minD = _ContactShadowMinDelta * lumiAvatarScale, soft = _ContactShadowSoftness * lumiAvatarScale;
    float occ = 0;
    // screen position (homogeneous) along the ray: linear in t, no matrix per step
    float4 c0 = LumiComputeScreenPos(LumiWorldToClip(start));
    float4 cd = LumiComputeScreenPos(LumiWorldToClip(start + L * len)) - c0;
    [loop] for (int i = 0; i < steps; i++)
    {
        float t = (i + jitter) / steps;
        float4 cp = c0 + cd * t;
        float rayDepth = cp.w;
        float2 uv = cp.xy / cp.w;
        if (any(uv < 0) || any(uv > 1)) break;
        float delta = rayDepth - LumiSampleSceneEyeDepth(uv);
        if (delta > minD && delta < thick)
        {
            float w = _ContactShadowSoftness > 0.0001 ? smoothstep(minD, minD + soft, delta) : 1.0;
            occ = w * lerp(1.0, 1.0 - t * t, _ContactShadowEndFade);   // soften toward the end of the ray
            break;
        }
    }
    return 1.0 - occ * _ContactShadowStrength * amount;
#else
    return 1;
#endif
}

// Screen space depth rim (game style): constant width rim where the depth behind the silhouette jumps
float LumiDepthRim(float3 N, float2 screenUV, float eyeDepth, float widthCm, float threshold)
{
    float3 nV = LumiWorldToViewDir(N);
    float2 dir = nV.xy;
    dir = dot(dir, dir) > 1e-6 ? normalize(dir) : float2(0, 1);
    float k = widthCm * 0.01 * lumiAvatarScale * 0.5 * LumiProjScaleY() / max(eyeDepth, 0.05);
    float2 offs = dir * k * float2(_ScreenParams.y / _ScreenParams.x, 1.0);
    float2 uv = saturate(screenUV + offs);
    float scene = LumiSampleSceneEyeDepth(uv);
    threshold *= lumiAvatarScale;
    return smoothstep(threshold * 0.5, threshold, scene - eyeDepth);
}

// offset rim: shift the screen UV toward a direction (normal / light / vector) and light the pixel
// when the depth behind that offset jumps away. Falls back to a directional fresnel rim without a depth texture.
// 1 where the background lies far behind just outside this pixel (the real silhouette), 0 on inner edges
// (a muzzle side, a cheek over the neck ...). Used by the toon mode of the ambient rim.
float LumiSilhouetteMask(float3 N, float2 screenUV, float eyeDepth, float validity)
{
    if (validity <= 0.001) return 0;
    float3 nV = LumiWorldToViewDir(N);
    float2 dn = dot(nV.xy, nV.xy) > 1e-6 ? normalize(nV.xy) : float2(0, 1);
    float px = clamp(0.006 * lumiAvatarScale * 0.5 * LumiProjScaleY() / max(eyeDepth, 0.05) * _ScreenParams.y, 1.0, 12.0);
    float2 uv = saturate(screenUV + dn * px / _ScreenParams.xy);
    float diff = LumiSampleSceneEyeDepth(uv) - LumiPlaneDepth(LumiPlaneNormalVS(N), screenUV, eyeDepth, uv);
    return smoothstep(0.1, 0.25, diff / lumiAvatarScale) * validity;
}

float LumiOffsetRim(float3 N, float3 L, float2 screenUV, float eyeDepth, float NoV, float validity)
{
    float3 nV = LumiWorldToViewDir(N);
    float3 lV = LumiWorldToViewDir(L);
    float2 dn = dot(nV.xy, nV.xy) > 1e-6 ? normalize(nV.xy) : float2(0, 1);
    float2 dl = dot(lV.xy, lV.xy) > 1e-6 ? normalize(lV.xy) : float2(0, 1);
    float2 dv = dot(_OffsetRimVector.xy, _OffsetRimVector.xy) > 1e-6 ? normalize(_OffsetRimVector.xy) : float2(0, 1);
    float2 dir; float facing;
    if (_OffsetRim2D > 0.5 || (_OffsetRimDirMode > 0.5 && _OffsetRimDirMode < 1.5)) { dir = dl; facing = 1; }   // 2D: always toward the light
    else if (_OffsetRimDirMode < 0.5) { dir = dn; facing = 1; }
    else if (_OffsetRimDirMode < 2.5) { dir = dv; facing = 1; }
    else                              { dir = dn; facing = saturate(dot(dn, dl) * 0.75 + 0.5); }

    float r;
    if (validity > 0.5)
    {
        float px = _OffsetRimWidth * 0.01 * lumiAvatarScale * 0.5 * LumiProjScaleY() / max(eyeDepth, 0.05) * _ScreenParams.y;
        px = min(px, _OffsetRimMaxPx);
        float2 uv = saturate(screenUV + dir * px / _ScreenParams.xy);
        float diff = LumiSampleSceneEyeDepth(uv) - LumiPlaneDepth(LumiPlaneNormalVS(N), screenUV, eyeDepth, uv);
        float th = _OffsetRimThreshold * lumiAvatarScale;
        r = smoothstep(th * (1.0 - _OffsetRimSoftness * 0.9), th, diff);
    }
    else
    {
        float fr = saturate(1.0 - NoV);
        r = smoothstep(0.55, 0.85, fr) * saturate(dot(dn, dir) * 2.0) * _OffsetRimFallback;
    }
    return r * facing;
}

// depth texture shadow: step toward the light in screen space; if something is clearly in front of
// us there (hair over the face, collar over the neck) this pixel is shadowed. Gives the 2D "hair shadow" look.
float LumiDepthTexShadow(float3 L, float2 screenUV, float eyeDepth, float validity)
{
#if defined(_LUMI_DEPTHSHADOW)
    if (validity <= 0.5) return 1;
    float3 lV = LumiWorldToViewDir(L);
    float2 dir = dot(lV.xy, lV.xy) > 1e-6 ? normalize(lV.xy) : float2(0, 1);
    float px = _DepthShadowWidth * 0.01 * lumiAvatarScale * 0.5 * LumiProjScaleY() / max(eyeDepth, 0.05) * _ScreenParams.y;
    px = min(px, _DepthShadowMaxPx);
    float2 uv = saturate(screenUV + dir * px / _ScreenParams.xy);
    float diff = eyeDepth - LumiSampleSceneEyeDepth(uv);
    float th = _DepthShadowThreshold * lumiAvatarScale;
    float sh = smoothstep(th * (1.0 - _DepthShadowSoftness * 0.9), th, diff);
    sh *= saturate(1.0 - diff / (0.5 * lumiAvatarScale));   // ignore far occluders (other objects)
    return 1.0 - sh * _DepthShadowStrength;
#else
    return 1;
#endif
}

// ---- Screen grab (clean blur) ----
#if defined(LUMI_FX_READ)
    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
        Texture2DArray _MitToonFXGrab;
        #define LUMI_GRAB_SAMPLE(uv) _MitToonFXGrab.SampleLevel(sampler_MitToonFXGrab, float3((uv), unity_StereoEyeIndex), 0).rgb
        #define LUMI_GRAB_SAMPLE4(uv) _MitToonFXGrab.SampleLevel(sampler_MitToonFXGrab, float3((uv), unity_StereoEyeIndex), 0)
        #define LUMI_GRAB_SAMPLE_LIN(uv) _MitToonFXGrab.SampleLevel(sampler_linear_clamp, float3((uv), unity_StereoEyeIndex), 0)
    #else
        Texture2D _MitToonFXGrab;
        #define LUMI_GRAB_SAMPLE(uv) _MitToonFXGrab.SampleLevel(sampler_MitToonFXGrab, (uv), 0).rgb
        #define LUMI_GRAB_SAMPLE4(uv) _MitToonFXGrab.SampleLevel(sampler_MitToonFXGrab, (uv), 0)
        #define LUMI_GRAB_SAMPLE_LIN(uv) _MitToonFXGrab.SampleLevel(sampler_linear_clamp, (uv), 0)   // always bilinear
    #endif
    SamplerState sampler_MitToonFXGrab;
    // the grabbed image is stored top down: flip when the screen UV runs bottom up
    float2 LumiGrabUV(float2 uv)
    {
    #if UNITY_UV_STARTS_AT_TOP
        if (_ProjectionParams.x > 0) uv.y = 1.0 - uv.y;
    #endif
        return uv;
    }
#endif

// ---- Screen refraction (MitToon Gem: its own GrabPass of the scene behind) ------------------------------------
#if defined(LUMI_REFRACT_GRAB)
    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
        Texture2DArray _MitToonRefrGrab;
        #define LUMI_REFR_SAMPLE(uv) _MitToonRefrGrab.SampleLevel(sampler_linear_clamp, float3((uv), unity_StereoEyeIndex), 0).rgb
    #else
        Texture2D _MitToonRefrGrab;
        #define LUMI_REFR_SAMPLE(uv) _MitToonRefrGrab.SampleLevel(sampler_linear_clamp, (uv), 0).rgb
    #endif
// the screen UV where the ray bent by the surface (IOR ior) comes out after "thickness" metres
float2 LumiRefrUV(float3 N, float3 V, float ior, float2 screenUV, float eyeDepth, float thick)
{
    float3 vd = LumiWorldToViewDir(refract(-V, N, 1.0 / ior) + V);   // the bend only (0 = straight through)
    float2 off = float2(vd.x * UNITY_MATRIX_P._m00, vd.y * UNITY_MATRIX_P._m11) * (0.5 * thick / max(eyeDepth, 0.05));
#if defined(UNITY_SINGLE_PASS_STEREO)
    off.x *= 0.5;   // one eye is half of the double wide target
#endif
    float2 uv = saturate(screenUV + off);
#if UNITY_UV_STARTS_AT_TOP
    if (_ProjectionParams.x > 0) uv.y = 1.0 - uv.y;
#endif
    return uv;
}
// cut facets: the flat triangle normal (each face bends the view its own way, like a cut gem)
float3 LumiGemNormal(float3 N, float3 V)
{
    float3 fn = lumiGeoNSet ? (dot(lumiGeoN, V) < 0 ? -lumiGeoN : lumiGeoN) : N;
    return normalize(lerp(N, fn, _RefractFacet));
}
// the scene behind the surface (N: LumiGemNormal), bent (per colour channel with dispersion), optionally blurred (frosted)
float3 LumiGrabRefraction(float3 N, float3 V, float2 screenUV, float eyeDepth)
{
    float thick = _RefractThickness * 0.01 * lumiAvatarScale;
    float2 uvG = LumiRefrUV(N, V, _RefractIOR, screenUV, eyeDepth, thick);
    float3 c;
    [branch] if (_RefractDispersion > 0.001)
    {
        c.r = LUMI_REFR_SAMPLE(LumiRefrUV(N, V, max(_RefractIOR - _RefractDispersion, 1.0), screenUV, eyeDepth, thick)).r;
        c.g = LUMI_REFR_SAMPLE(uvG).g;
        c.b = LUMI_REFR_SAMPLE(LumiRefrUV(N, V, _RefractIOR + _RefractDispersion, screenUV, eyeDepth, thick)).b;
    }
    else c = LUMI_REFR_SAMPLE(uvG);
    [branch] if (_RefractRoughness > 0.001)
    {
        // frosted: 8 taps on a ring around the bent point, radius up to 1/40 of the screen height
        float2 r = _RefractRoughness * 0.025 * float2(_ScreenParams.y / _ScreenParams.x, 1);
        float3 sum = c;
        [unroll] for (int k = 0; k < 8; k++)
        {
            float a = k * 0.7853982 + 0.39;
            sum += LUMI_REFR_SAMPLE(saturate(uvG + float2(cos(a), sin(a)) * r * (k % 2 ? 1.0 : 0.5)));
        }
        c = sum / 9.0;
    }
    return c;
}
// scenery seen in the gem: contrast (lilToon's gem contrast: steeper and greyer as it rises) and colour
float3 LumiGemScenery(float3 c)
{
    [branch] if (abs(_GemEnvContrast - 1.0) > 0.001)
    {
        c = pow(saturate(c), _GemEnvContrast) * _GemEnvContrast;
        c = lerp(dot(c, 1.0 / 3.0).xxx, c, saturate(1.0 / _GemEnvContrast));
    }
    return c * _GemEnvColor.rgb;
}
// sparkle: lilToon's gem particles, the facet normal against the head's view (and two turns of it) cut into bands;
// where all three bands are lit a speck flashes. The head's view keeps both eyes on the same specks
float LumiGemSparkle(float3 N, float3 hV)
{
    float3 nv = abs(float3(dot(N, hV), dot(N, hV.yzx), dot(N, hV.zxy))) * _GemParticleLoop + _Time.y * _GemSparkleSpeed;
    float3 p = step(1.0 - _GemSparkleAmount, frac(nv));
    return p.x * p.y * p.z;
}
#endif

// ---- Clean blur (FX pass + GrabPass) ------------------------------------------------------------------------------
// The FX pass draws the surface with the noisy terms instead of the colour (AO, contact shadow, cast
// shadow; alpha = a mark), the grab copies them and the main pass reads them back blurred over a disk of _NoiseBlur
// pixels with gaussian weights. Taps on other objects (no mark, or another depth) are left out, so nothing bleeds
// across silhouettes. The main pass then skips computing those terms itself.
static float4 lumiFX = float4(1, 1, 1, 0);   // x = AO, y = contact shadow, z = cast shadow
static float3 lumiFXOut = 1;                  // this pixel's terms (FX pass)
static bool lumiFXUse = false;               // the main pass uses lumiFX instead of computing the terms
#define LUMI_FX_MARK 0.5019608               // 128 / 255: exact in 8 bit and half float targets
bool LumiFXActive()
{
#if defined(_LUMI_COMPAT) || defined(_ALPHABLEND_ON) || defined(_ALPHAPREMULTIPLY_ON)
    return false;   // lilToon mode / see through: no blur pass
#else
    if (_NoiseBlur < 0.5) return false;
    // far away (the whole object, so every pass and both eyes agree): the terms are computed unblurred in the main
    // pass and the FX pass is not drawn
    return _NoiseBlurDistance < 0.01 || distance(unity_ObjectToWorld._m03_m13_m23, LumiGetCameraPositionWS()) < _NoiseBlurDistance;
#endif
}
#if defined(LUMI_FX_READ)
// N taps on a golden angle disk (N a literal: the loop unrolls to constant offsets), turned by the quad rotation qr
void LumiFXTaps(const int N, float2 screenUV, float2 qr, float R, float2 px, bool depthOK, float eyeDepth, float tol,
                inout float3 sum, inout float wsum)
{
    [unroll] for (int k = 0; k < N; k++)
    {
        float f = (k + 0.5) / N;
        float2 b = sqrt(f) * float2(cos(k * 2.3999632), sin(k * 2.3999632));   // constant (unrolled)
        float2 o = float2(b.x * qr.x - b.y * qr.y, b.x * qr.y + b.y * qr.x) * R;
        float2 uv = screenUV + o * px;
        float4 g = LUMI_GRAB_SAMPLE4(LumiGrabUV(uv));
        float w = exp(-2.0 * f) * step(abs(g.a - LUMI_FX_MARK), 0.02);
        if (depthOK) w *= saturate(1.0 - abs(LumiSampleSceneEyeDepth(uv) - eyeDepth) / tol);
        sum += g.rgb * w; wsum += w;
    }
}
void LumiFXRead(float2 screenUV, float eyeDepth, float2 pixel)
{
    float R = _NoiseBlur;
    float2 px = 1.0 / _ScreenParams.xy;
    bool depthOK = LumiDepthTextureAvailable();
    float tol = 0.02 + eyeDepth * 0.02;
    // the 4 pixels of a quad take the disk turned by a quarter each; their average (below) = 4 x the taps
    float2 p = fmod(floor(pixel), 2.0);
    float2 qr; sincos((p.x * 0.25 + p.y * 0.5) * 6.2831853, qr.y, qr.x);
    float4 g0 = LUMI_GRAB_SAMPLE4(LumiGrabUV(screenUV));
    float w0 = step(abs(g0.a - LUMI_FX_MARK), 0.02);
    // our own pixel must hold the FX pass's terms (it drew this very surface just before the grab). Without them the
    // grab does not have this view (a VR eye whose grab slice was not filled: the shadows vanished in that eye only):
    // compute the terms here instead of reading "no shadow" from it
    lumiFXUse = w0 > 0.5;   // (no early return: the quad smoothing below needs every pixel of the quad)
    float3 sum = g0.rgb * w0; float wsum = w0;
    // light: 8 taps (x 4 by the quad average = 32), default 16 (= 64)
    [branch] if (_NoiseBlurSamples > 0.5 && _NoiseBlurSamples < 12) LumiFXTaps(8, screenUV, qr, R, px, depthOK, eyeDepth, tol, sum, wsum);
    else LumiFXTaps(16, screenUV, qr, R, px, depthOK, eyeDepth, tol, sum, wsum);
    float3 v = wsum > 1e-3 ? sum / wsum : 1.0;
    lumiFX = float4(LumiQuadSmooth(float4(v, 0), eyeDepth, pixel).xyz, 1);
}
#endif

// Depth aware poisson blur of the screen space directional shadow mask = soft shadows without the shadow map stair steps
#if defined(LUMI_HAS_SCREEN_SHADOW)
float LumiSoftScreenShadow(float3 posWS, float3 N, float3 L, float2 screenUV, float eyeDepth, float2 pixel)
{
    float sum = LumiSampleScreenShadow(screenUV);
#if defined(_LUMI_SOFTSHADOW)
    float wsum = 1;
    float pixelsPerMeter = _ScreenParams.y * 0.5 * abs(UNITY_MATRIX_P._m11) / max(eyeDepth, 0.01);
    float rPix = clamp(_SoftShadowRadius * pixelsPerMeter, 0, 48);
    float2 texel = 1.0 / _ScreenParams.xy;
    bool edge;
    // early out: the blur only matters near a shadow edge. 4 reads at the full radius; when they and the centre
    // agree (fully lit / fully shadowed, most of the screen) the blur would return the same value.
    {
        float2 r = rPix * texel;
        float4 q = float4(LumiSampleScreenShadow(screenUV + float2(r.x, 0)), LumiSampleScreenShadow(screenUV - float2(r.x, 0)),
                          LumiSampleScreenShadow(screenUV + float2(0, r.y)), LumiSampleScreenShadow(screenUV - float2(0, r.y)));
        float lo = min(min(min(q.x, q.y), min(q.z, q.w)), sum), hi = max(max(max(q.x, q.y), max(q.z, q.w)), sum);
        edge = hi - lo >= 0.01;
    }
    [branch] if (edge)
    {
        #if defined(_LUMI_COMPAT)
    float rot = LumiIGN(pixel) * 6.2831853;   // lilToon mode: no quad average of the cast shadow (see fragBase)
#else
    float rot = LumiSSNoise(pixel, posWS, _SoftShadowRadius, 0) * 6.2831853;
#endif
        int n = (int)clamp(_SoftShadowSamples, 4, 8);   // capped: 2 reads per sample per pixel
        bool depthOK = LumiDepthValidity(screenUV, eyeDepth) > 0.5;
        float2 cs; sincos(rot, cs.y, cs.x);   // the angle steps by the golden angle: no sin / cos per sample
        [loop] for (int i = 0; i < n; i++)
        {
            float fi = (i + 0.5) / n;
            float2 uv = screenUV + cs * (sqrt(fi) * rPix) * texel;
            cs = float2(cs.x * -0.73736888 - cs.y * 0.67549029, cs.x * 0.67549029 + cs.y * -0.73736888);
            float sh = LumiSampleScreenShadow(uv);
            float w = 1;
            if (depthOK)
            {
                float d = LumiSampleSceneEyeDepth(uv);
                w = saturate(1.0 - abs(d - eyeDepth) / (0.03 + eyeDepth * 0.03));
            }
            sum += sh * w;
            wsum += w;
        }
        sum /= wsum;
    }
#endif
    return sum;
}
#endif

// ---- VR: one screen space result for both eyes -------------------------------------------------------------------
// Each eye reads its own depth texture, so contact shadows, AO, depth shadows and the depth rims
// land a little differently per eye (from 6 cm apart an occluder hides other points) and the two pictures do not fuse:
// the shading flickers. With single pass instanced / multiview stereo both eyes' depth textures are bound (one array),
// so each eye also runs the effect for the other eye's view of the same point and both use the average, weighted by
// whether each eye sees the point. The effects cost twice in VR only. VR Parallax 1 = each eye its own result.
#if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
    #define LUMI_SS_STEREO 1
#endif
static bool lumiSSBoth = false;   // the other eye sees this point too: average with its result
static uint lumiSSOwn = 0, lumiSSOther = 1;
static float2 lumiSSOUV = 0, lumiSSOPixel = 0;   // the other eye's screen UV / pixel of this point
static float lumiSSODepth = 1, lumiSSOValid = 0;
static float2 lumiDbgCS = float2(1, -1);   // contact shadow per eye, for the debug view

// call once per pixel, before the effects. allowed: the conditions that are the same for both eyes (distance, blending);
// this eye's own depth validity is not one of them: where this eye cannot read the depth (the outer edge of its view,
// see LumiStereoOutside) the other eye's result is used, so the effect does not vanish in one eye only.
void LumiSSStereoSetup(float3 posWS, bool allowed)
{
#if defined(LUMI_SS_STEREO)
    lumiSSBoth = false;
    if (_VRParallax >= 0.999 || !allowed) return;
    lumiSSOwn = unity_StereoEyeIndex; lumiSSOther = 1u - lumiSSOwn;
    unity_StereoEyeIndex = lumiSSOther;   // (the matrices, camera position and depth slice follow the eye index)
    float dep;
    float2 uv = LumiWorldToScreenUV(posWS, dep);
    lumiSSOUV = uv; lumiSSODepth = dep; lumiSSOPixel = uv * _ScreenParams.xy;
    lumiSSOValid = (all(uv >= 0) && all(uv <= 1) && dep > 0) ? LumiDepthValidity(uv, dep) : 0;
    unity_StereoEyeIndex = lumiSSOwn;
    lumiSSBoth = lumiSSOValid > 0.001;
#endif
}
float LumiSSMix(float own, float wOwn, float other)
{
    float w = wOwn + lumiSSOValid;
    float both = w > 1e-3 ? (own * wOwn + other * lumiSSOValid) / w : own;
    return lerp(both, own, _VRParallax);
}
#if defined(LUMI_SS_STEREO)
    #define LUMI_SS_OTHER_EYE(r, wOwn, CALL) [branch] if (lumiSSBoth) { unity_StereoEyeIndex = lumiSSOther; float o_ = CALL; unity_StereoEyeIndex = lumiSSOwn; r = LumiSSMix(r, wOwn, o_); }
#else
    #define LUMI_SS_OTHER_EYE(r, wOwn, CALL)
#endif

float LumiSSAOVR(float3 posWS, float3 N, float eyeDepth, float2 pixel, float validity, float mask)
{
    float r = LumiSSAO(posWS, N, eyeDepth, pixel, validity, mask);
    LUMI_SS_OTHER_EYE(r, validity, LumiSSAO(posWS, N, lumiSSODepth, lumiSSOPixel, lumiSSOValid, mask))
    return r;
}
float LumiContactShadowVR(float3 posWS, float3 N, float3 L, float eyeDepth, float2 pixel, float validity, float mask)
{
    float r = LumiContactShadow(posWS, N, L, eyeDepth, pixel, validity, mask);
    lumiDbgCS = float2(r, -1);   // (debug view: this eye's own result, the other eye's; -1 = not computed)
    LUMI_SS_OTHER_EYE(r, validity, (lumiDbgCS.y = LumiContactShadow(posWS, N, L, lumiSSODepth, lumiSSOPixel, lumiSSOValid, mask)))
    return r;
}
float LumiDepthTexShadowVR(float3 L, float2 screenUV, float eyeDepth, float validity)
{
    float r = LumiDepthTexShadow(L, screenUV, eyeDepth, validity);
    LUMI_SS_OTHER_EYE(r, validity, LumiDepthTexShadow(L, lumiSSOUV, lumiSSODepth, lumiSSOValid))
    return r;
}
float LumiDepthRimVR(float3 N, float2 screenUV, float eyeDepth, float widthCm, float threshold, float validity)
{
    float r = LumiDepthRim(N, screenUV, eyeDepth, widthCm, threshold);
    LUMI_SS_OTHER_EYE(r, validity, LumiDepthRim(N, lumiSSOUV, lumiSSODepth, widthCm, threshold))
    return r;
}
float LumiSilhouetteMaskVR(float3 N, float2 screenUV, float eyeDepth, float validity)
{
    float r = LumiSilhouetteMask(N, screenUV, eyeDepth, validity);
    LUMI_SS_OTHER_EYE(r, validity, LumiSilhouetteMask(N, lumiSSOUV, lumiSSODepth, lumiSSOValid))
    return r;
}
float LumiOffsetRimVR(float3 N, float3 L, float2 screenUV, float eyeDepth, float NoV, float validity)
{
    float r = LumiOffsetRim(N, L, screenUV, eyeDepth, NoV, validity);
    LUMI_SS_OTHER_EYE(r, validity, LumiOffsetRim(N, L, lumiSSOUV, lumiSSODepth, NoV, lumiSSOValid))
    return r;
}

#endif

