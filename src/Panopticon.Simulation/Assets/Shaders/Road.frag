#version 450
#extension GL_GOOGLE_include_directive : enable

#include "Common.h"
#include "ForwardPass.h"

layout(set = 2, binding = 0) uniform texture2D Texture;
layout(set = 2, binding = 1) uniform sampler Sampler;

layout(set = 2, binding = 2) uniform RoadMaterialConstants
{
    vec4 ExposureMaskTransform;
} _RoadMaterialConstants;

layout(set = 2, binding = 3) uniform texture2D ExposureMask;

layout(location = 0) in vec3 in_WorldPosition;
layout(location = 1) in vec3 in_WorldNormal;
layout(location = 2) in vec2 in_UV;
layout(location = 3) in vec2 in_CloudUV;
layout(location = 4) in float in_ViewSpaceDepth;

in vec4 gl_FragCoord;

layout(location = 0) out vec4 out_Color;

void main()
{
    float nDotL = saturate(dot(in_WorldNormal, -_GlobalLightingConstantsPS.Terrain.Lights[0].Direction));
    vec3 shadowVisibility = ShadowVisibility(
        in_WorldPosition, 
        in_ViewSpaceDepth, 
        nDotL, 
        in_WorldNormal, 
        ivec2(gl_FragCoord.xy));

    vec3 diffuseColor;
    vec3 specularColor;

    DoLighting(
        _GlobalLightingConstantsPS.Terrain,
        in_WorldPosition,
        in_WorldNormal,
        vec3(1, 1, 1),
        vec3(1, 1, 1),
        vec3(0, 0, 0),
        0,
        false,
        shadowVisibility,
        diffuseColor,
        specularColor);

    vec4 textureColor = texture(sampler2D(Texture, Sampler), in_UV);

    // Terrain dirt exposure mask, addressed by world position: xy scales world metres to mask texel UV, zw offsets by the map border.
    vec2 exposureUV = in_WorldPosition.xy * _RoadMaterialConstants.ExposureMaskTransform.xy + _RoadMaterialConstants.ExposureMaskTransform.zw;
    float dirtExposure = texture(sampler2D(ExposureMask, Sampler), exposureUV).r;
    float roadVisibility = 1.0 - smoothstep(0.3, 0.7, dirtExposure);

    vec3 cloudColor = GetCloudColor(in_CloudUV);

    vec3 decalColor = GetRadiusCursorDecalColor(in_WorldPosition);

    out_Color = vec4(
        (diffuseColor * textureColor.xyz * cloudColor) + decalColor,
        textureColor.w * roadVisibility);
}