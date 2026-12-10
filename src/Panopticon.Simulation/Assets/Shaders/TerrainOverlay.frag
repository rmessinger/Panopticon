#version 450
#extension GL_GOOGLE_include_directive : enable

#include "Common.h"
#include "ForwardPass.h"
#include "TerrainLighting.h"

layout(set = 2, binding = 0) uniform texture2DArray Textures;
layout(set = 2, binding = 1) uniform texture2D MacroTexture;
layout(set = 2, binding = 2) uniform sampler Sampler;
layout(set = 2, binding = 3) uniform TerrainOverlayConstants
{
    vec2 MapBorderWidth;
    vec2 MapSize;
    ivec4 Overlay; // x: texture array layer, y: shader CellSize, z: macro texture stretched, w: unused
} _TerrainOverlayConstants;

layout(location = 0) in vec3 in_WorldPosition;
layout(location = 1) in vec3 in_WorldNormal;
layout(location = 2) in vec2 in_UV;
layout(location = 3) in vec2 in_CloudUV;
layout(location = 4) in float in_ViewSpaceDepth;

layout(location = 0) out vec4 out_Color;

vec2 GetMacroTextureUV(vec3 worldPosition)
{
    if (_TerrainOverlayConstants.Overlay.z != 0)
    {
        return
            (worldPosition.xy + _TerrainOverlayConstants.MapBorderWidth) /
            vec2(_TerrainOverlayConstants.MapSize.x, -_TerrainOverlayConstants.MapSize.y);
    }
    else
    {
        float macroTextureScale = 1 / 660.0f;
        return worldPosition.xy * vec2(macroTextureScale, -macroTextureScale);
    }
}

void main()
{
    vec3 diffuseColor = GetTerrainDiffuseLighting(in_WorldPosition, in_WorldNormal,
        in_ViewSpaceDepth, ivec2(gl_FragCoord.xy));

    float cellSize = float(_TerrainOverlayConstants.Overlay.y);
    vec3 textureColor = texture(
        sampler2DArray(Textures, Sampler),
        vec3(in_UV / cellSize, float(_TerrainOverlayConstants.Overlay.x))).xyz;

    vec3 cloudColor = GetCloudColor(in_CloudUV);

    vec3 macroTextureColor = texture(
        sampler2D(MacroTexture, Sampler),
        GetMacroTextureUV(in_WorldPosition)).xyz;

    out_Color = vec4(diffuseColor * textureColor * cloudColor * macroTextureColor, 1);
}
