#version 450
#extension GL_GOOGLE_include_directive : enable

#include "Common.h"
#include "ForwardPass.h"

layout(location = 0) in vec3 in_Position;
layout(location = 1) in vec3 in_Normal;
layout(location = 2) in vec2 in_UV;

layout(location = 0) out vec3 out_WorldPosition;
layout(location = 1) out vec3 out_WorldNormal;
layout(location = 2) out vec2 out_UV;
layout(location = 3) out vec2 out_CloudUV;
layout(location = 4) out float out_ViewSpaceDepth;

const float OverlayDepthBiasEpsilons = 64.0;

void main()
{
    DO_CLIPPING(in_Position)

    vec3 worldPosition = in_Position;

    gl_Position = _GlobalConstants.ViewProjection * vec4(worldPosition, 1);
    float ndcZ = gl_Position.z / gl_Position.w;
    // The overlay shares the terrain plane but is rasterised from different vertices, so its
    // interpolated depth differs slightly. OverlayDepthBiasEpsilons is in units of 2^-23 of ndcZ.
    // 2 left ragged holes at oblique and close views (WP1249); 64 closes them on all judged shots.
    ndcZ -= OverlayDepthBiasEpsilons * abs(ndcZ) * 1.1920928955078125e-7;
    gl_Position.z = ndcZ * gl_Position.w;
    out_WorldPosition = worldPosition;

    out_WorldNormal = in_Normal;

    out_UV = in_UV;

    out_CloudUV = GetCloudUV(out_WorldPosition);

    out_ViewSpaceDepth = gl_Position.z;
}