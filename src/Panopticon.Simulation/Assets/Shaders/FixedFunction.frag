#version 450
#extension GL_GOOGLE_include_directive : enable

#include "Common.h"
#include "ForwardPass.h"
#include "Mesh.h"

#define TEXTURE_MAPPING_UV                 0
#define TEXTURE_MAPPING_ENVIRONMENT        1
#define TEXTURE_MAPPING_LINEAR_OFFSET      2
#define TEXTURE_MAPPING_ROTATE             3
#define TEXTURE_MAPPING_SINE_LINEAR_OFFSET 4
#define TEXTURE_MAPPING_STEP_LINEAR_OFFSET 5
#define TEXTURE_MAPPING_SCREEN             6
#define TEXTURE_MAPPING_SCALE              7
#define TEXTURE_MAPPING_GRID               8
#define TEXTURE_MAPPING_RANDOM             9
#define TEXTURE_MAPPING_BUMP_ENV           10
#define TEXTURE_MAPPING_WS_ENVIRONMENT     11

struct TextureMapping
{
    int MappingType;

    float Speed;
    float Fps;
    int Log2Width;

    vec2 UVPerSec;
    vec2 UVScale;
    vec2 UVCenter;
    vec2 UVAmplitude;
    vec2 UVFrequency;
    vec2 UVPhase;
    
    vec2 UVStep;
    float StepsPerSecond;

    float _Padding;
};

struct VertexMaterial
{
    vec3 Ambient;

    float _Padding1;

    vec3 Diffuse;

    float _Padding2;

    vec3 Specular;
    float Shininess;
    vec3 Emissive;
    float Opacity;

    TextureMapping TextureMappingStage0;
    TextureMapping TextureMappingStage1;
};

#define DIFFUSE_LIGHTING_DISABLE             0
#define DIFFUSE_LIGHTING_MODULATE            1
#define DIFFUSE_LIGHTING_ADD                 2
#define DIFFUSE_LIGHTING_BUMP_ENV_MAP        3

#define SECONDARY_TEXTURE_BLEND_DISABLE      0
#define SECONDARY_TEXTURE_BLEND_DETAIL       1
#define SECONDARY_TEXTURE_BLEND_SCALE        2
#define SECONDARY_TEXTURE_BLEND_INV_SCALE    3
#define SECONDARY_TEXTURE_BLEND_DETAIL_BLEND 4
#define SECONDARY_TEXTURE_BLEND_ADD          5

struct ShadingConfiguration
{
    int DiffuseLightingType;
    bool SpecularEnabled;
    bool TexturingEnabled;
    int SecondaryTextureColorBlend;
    int SecondaryTextureAlphaBlend;
    bool AlphaTest;
    bool AlphaTestCoverage;

    vec2 _Padding;
};

layout(set = MATERIAL_CONSTANTS_RESOURCE_SET, binding = 0) uniform MaterialConstants
{
    vec3 _Padding;

    int NumTextureStages;

    VertexMaterial Material;
    ShadingConfiguration Shading;
} _MaterialConstants;

layout(set = MATERIAL_CONSTANTS_RESOURCE_SET, binding = 1) uniform texture2D Texture0;
layout(set = MATERIAL_CONSTANTS_RESOURCE_SET, binding = 2) uniform texture2D Texture1;
layout(set = MATERIAL_CONSTANTS_RESOURCE_SET, binding = 3) uniform sampler Sampler;

layout(location = 0) in vec3 in_WorldPosition;
layout(location = 1) in vec3 in_WorldNormal;
layout(location = 2) in vec2 in_UV0;
layout(location = 3) in vec2 in_UV1;
layout(location = 6) in float in_TextureScrollScale;
layout(location = 4) in vec2 in_CloudUV;
layout(location = 5) in float in_ViewSpaceDepth;

in vec4 gl_FragCoord;

layout(location = 0) out vec4 out_Color;

vec4 SampleTexture(
    vec3 worldNormal, vec2 uv, vec2 screenPosition,
    TextureMapping textureMapping,
    texture2D diffuseTexture,
    vec3 viewVector)
{
    const float twoPi = 2 * 3.1415926535f;

    float t = _GlobalConstants.TimeInSeconds;

    switch (textureMapping.MappingType)
    {
        case TEXTURE_MAPPING_UV:
        {
            uv = vec2(uv.x, 1 - uv.y);
            break;
        }

        case TEXTURE_MAPPING_ENVIRONMENT:
        {
            uv = (reflect(viewVector, worldNormal).xy / 2.0) + vec2(0.5f, 0.5f);
            break;
        }

        case TEXTURE_MAPPING_LINEAR_OFFSET:
        {
            vec2 offset = textureMapping.UVPerSec * t * in_TextureScrollScale;
            uv = vec2(uv.x, 1 - uv.y) - offset;
            uv *= textureMapping.UVScale;
            break;
        }

        case TEXTURE_MAPPING_ROTATE:
        {
            float angle = textureMapping.Speed * t * twoPi;
            float s = sin(angle);
            float c = cos(angle);

            uv -= textureMapping.UVCenter;

            vec2 rotatedPoint = vec2(
                uv.x * c - uv.y * s,
                uv.x * s + uv.y * c);

            uv = rotatedPoint + textureMapping.UVCenter;

            uv *= textureMapping.UVScale;

            break;
        }

        case TEXTURE_MAPPING_SINE_LINEAR_OFFSET:
        {
            uv.x += textureMapping.UVAmplitude.x * sin(textureMapping.UVFrequency.x * t * twoPi - textureMapping.UVPhase.x * twoPi);
            uv.y += textureMapping.UVAmplitude.y * cos(textureMapping.UVFrequency.y * t * twoPi - textureMapping.UVPhase.y * twoPi);
            break;
        }

        case TEXTURE_MAPPING_STEP_LINEAR_OFFSET:
        {
            float steps = textureMapping.StepsPerSecond * t;
            int integralSteps = int(floor(steps));
            vec2 offset = textureMapping.UVStep * integralSteps;
            uv = vec2(uv.x, 1 - uv.y) + offset;
            break;
        }

        case TEXTURE_MAPPING_SCREEN:
        {
            uv = (screenPosition / _GlobalConstants.ViewportSize) * textureMapping.UVScale;
            break;
        }

        case TEXTURE_MAPPING_SCALE:
        {
            uv *= textureMapping.UVScale;
            break;
        }

        case TEXTURE_MAPPING_GRID:
        {
            uv = vec2(uv.x, 1 - uv.y);
            int numFramesPerSide = int(pow(2, textureMapping.Log2Width));
            int numFrames = numFramesPerSide * numFramesPerSide;
            int currentFrame = int(mod(t * textureMapping.Fps, numFrames));
            int currentFrameU = int(mod(currentFrame, numFramesPerSide));
            int currentFrameV = currentFrame / numFramesPerSide;
            uv.x += currentFrameU / numFramesPerSide;
            uv.y += currentFrameV / numFramesPerSide;
            break;
        }

        case TEXTURE_MAPPING_RANDOM:
        {
            // TODO: Haven't seen any non-zero values to test this with yet.
            break;
        }

        case TEXTURE_MAPPING_WS_ENVIRONMENT:
        {
            // TODO: this is just a copy of ENVIRONMENT
            uv = (reflect(viewVector, worldNormal).xy / 2.0) + vec2(0.5f, 0.5f);
            break;
        }

        case TEXTURE_MAPPING_BUMP_ENV:
        {
            // TODO: this is just a copy of ENVIRONMENT
            uv = (reflect(viewVector, worldNormal).xy / 2.0) + vec2(0.5f, 0.5f);
            break;
        }
    }

    return texture(sampler2D(diffuseTexture, Sampler), uv);
}

const uint MATERIAL_OVERRIDE_ALPHA = 16u;
const uint MATERIAL_OVERRIDE_UV_TRANSLATE = 32u;
const uint MATERIAL_OVERRIDE_UV_SCALE = 64u;
const uint MATERIAL_OVERRIDE_UV_ROTATE = 128u;

// WP1161: when set, UV1.x of each vertex carries its section's damage level (0 intact, 1 weakened, 2 near failure). Only
// generated building segments set this bit; their vertices are not shared across sections, so each triangle has one level.
const uint MATERIAL_OVERRIDE_STRUCTURAL_DAMAGE = 256u;

// Weakened warms the colour toward a scorched grey-brown. Near failure adds a strong red cast and near-black crack lines on
// a diagonal lattice in world metres.
vec3 ApplyStructuralDamage(vec3 color, uint level, vec3 worldPosition)
{
    if (level == 0u)
    {
        return color;
    }

    if (level == 1u)
    {
        return mix(color, vec3(0.55, 0.42, 0.30), 0.5);
    }

    float latticeA = abs(fract((worldPosition.x + (worldPosition.y * 0.6) + (worldPosition.z * 0.35)) * 0.35) - 0.5);
    float latticeB = abs(fract((worldPosition.y - (worldPosition.x * 0.5) + (worldPosition.z * 0.45)) * 0.3) - 0.5);
    if (min(latticeA, latticeB) < 0.06)
    {
        return vec3(0.02, 0.01, 0.01);
    }

    return mix(color, vec3(0.6, 0.12, 0.06), 0.7);
}

vec2 ApplyUvOverride(vec2 uv)
{
    if ((_RenderItemConstantsPS.OverrideFlags & MATERIAL_OVERRIDE_UV_TRANSLATE) != 0u)
    {
        uv += _RenderItemConstantsPS.UvTranslate.xy;
    }

    if ((_RenderItemConstantsPS.OverrideFlags & MATERIAL_OVERRIDE_UV_SCALE) != 0u)
    {
        uv = (uv - vec2(0.5, 0.5)) * _RenderItemConstantsPS.UvScale.xy + vec2(0.5, 0.5);
    }

    if ((_RenderItemConstantsPS.OverrideFlags & MATERIAL_OVERRIDE_UV_ROTATE) != 0u)
    {
        float s = sin(_RenderItemConstantsPS.UvRotate.x);
        float c = cos(_RenderItemConstantsPS.UvRotate.x);
        vec2 d = uv - vec2(0.5, 0.5);
        uv = vec2(c * d.x - s * d.y, s * d.x + c * d.y) + vec2(0.5, 0.5);
    }

    return uv;
}

void main()
{
    float nDotL = saturate(dot(in_WorldNormal, -_GlobalLightingConstantsPS.Object.Lights[0].Direction));
    vec3 shadowVisibility = ShadowVisibility(
        in_WorldPosition, 
        in_ViewSpaceDepth, 
        nDotL, 
        in_WorldNormal, 
        ivec2(gl_FragCoord.xy));

    vec3 materialAmbientColor = _MaterialConstants.Material.Ambient;
    vec3 materialDiffuseColor = _MaterialConstants.Material.Diffuse;
    vec3 materialSpecularColor = _MaterialConstants.Material.Specular;
    vec3 materialEmissiveColor = _MaterialConstants.Material.Emissive;
    if (_MeshConstants.HasHouseColor)
    {
        materialAmbientColor = _RenderItemConstantsPS.HouseColor;
        materialDiffuseColor = _RenderItemConstantsPS.HouseColor;
    }

    if (_RenderItemConstantsPS.AmbientOverride.w > 0.0)
    {
        materialAmbientColor = _RenderItemConstantsPS.AmbientOverride.xyz;
    }

    if (_RenderItemConstantsPS.DiffuseOverride.w > 0.0)
    {
        materialDiffuseColor = _RenderItemConstantsPS.DiffuseOverride.xyz;
    }

    if (_RenderItemConstantsPS.SpecularOverride.w > 0.0)
    {
        materialSpecularColor = _RenderItemConstantsPS.SpecularOverride.xyz;
    }

    if (_RenderItemConstantsPS.EmissiveOverride.w > 0.0)
    {
        materialEmissiveColor = _RenderItemConstantsPS.EmissiveOverride.xyz;
    }

    vec3 diffuseColor;
    vec3 specularColor;

    DoLighting(
        _GlobalLightingConstantsPS.Object,
        in_WorldPosition,
        in_WorldNormal,
        materialAmbientColor,
        materialDiffuseColor,
        materialSpecularColor,
        _MaterialConstants.Material.Shininess,
        true,
        shadowVisibility,
        diffuseColor,
        specularColor);

    vec4 diffuseTextureColor;
    if (_MaterialConstants.Shading.TexturingEnabled)
    {
        vec3 v = CalculateViewVector(in_WorldPosition);

        diffuseTextureColor = SampleTexture(
            in_WorldNormal, ApplyUvOverride(in_UV0), gl_FragCoord.xy,
            _MaterialConstants.Material.TextureMappingStage0,
            Texture0,
            v);

        if (_MaterialConstants.NumTextureStages > 1)
        {
            vec4 secondaryTextureColor = SampleTexture(
                in_WorldNormal, in_UV1, gl_FragCoord.xy,
                _MaterialConstants.Material.TextureMappingStage1,
                Texture1,
                v);

            switch (_MaterialConstants.Shading.SecondaryTextureColorBlend)
            {
                case SECONDARY_TEXTURE_BLEND_DETAIL:
                    diffuseTextureColor = vec4(
                        secondaryTextureColor.xyz,
                        diffuseTextureColor.w);
                    break;

                case SECONDARY_TEXTURE_BLEND_SCALE:
                    diffuseTextureColor = vec4(
                        diffuseTextureColor.xyz * secondaryTextureColor.xyz,
                        diffuseTextureColor.w);
                    break;

                case SECONDARY_TEXTURE_BLEND_INV_SCALE:
                    diffuseTextureColor = vec4(
                        (vec3(1, 1, 1) - diffuseTextureColor.xyz) * secondaryTextureColor.xyz,
                        diffuseTextureColor.w);
                    break;

                case SECONDARY_TEXTURE_BLEND_DETAIL_BLEND:
                    // (otherAlpha)*local + (~otherAlpha)*other
                    diffuseTextureColor = vec4(
                        (secondaryTextureColor.x * diffuseTextureColor.xyz) + ((1 - secondaryTextureColor.x) * secondaryTextureColor.xyz),
                        diffuseTextureColor.w);
                    break;

                case SECONDARY_TEXTURE_BLEND_ADD:
                    diffuseTextureColor = vec4(
                        diffuseTextureColor.xyz + secondaryTextureColor.xyz,
                        diffuseTextureColor.w);
                    break;
            }

            switch (_MaterialConstants.Shading.SecondaryTextureAlphaBlend)
            {
                case SECONDARY_TEXTURE_BLEND_DETAIL:
                    diffuseTextureColor.w = secondaryTextureColor.w;
                    break;

                case SECONDARY_TEXTURE_BLEND_SCALE:
                    diffuseTextureColor.w *= secondaryTextureColor.w;
                    break;

                case SECONDARY_TEXTURE_BLEND_INV_SCALE:
                    diffuseTextureColor.w += (1 - diffuseTextureColor.w) * secondaryTextureColor.w;
                    break;
            }
        }

        if (_MaterialConstants.Shading.AlphaTest)
        {
            // Coverage mode (WI-G5-02): the cutout is baked into the mip alpha and
            // alpha-to-coverage drives MSAA sample masking, so only fully
            // transparent samples are rejected outright.
            if (_MaterialConstants.Shading.AlphaTestCoverage)
            {
                if (diffuseTextureColor.w <= 0.0)
                {
                    discard;
                }
            }
            else if (FailsAlphaTest(diffuseTextureColor.w))
            {
                discard;
            }
        }
    }
    else
    {
        diffuseTextureColor = vec4(1, 1, 1, 1);
    }
    
    vec3 totalObjectLighting = saturate(diffuseColor + materialEmissiveColor);

    vec3 objectColor = diffuseTextureColor.xyz;

    switch (_MaterialConstants.Shading.DiffuseLightingType)
    {
        case DIFFUSE_LIGHTING_MODULATE:
            objectColor *= totalObjectLighting;
            break;

        case DIFFUSE_LIGHTING_ADD:
            objectColor += totalObjectLighting;
            break;

        case DIFFUSE_LIGHTING_BUMP_ENV_MAP:
            // TODO
            break;
    }

    if ((_RenderItemConstantsPS.OverrideFlags & MATERIAL_OVERRIDE_STRUCTURAL_DAMAGE) != 0u)
    {
        objectColor = ApplyStructuralDamage(objectColor, uint(round(in_UV1.x)), in_WorldPosition);
    }

    if (_MaterialConstants.Shading.SpecularEnabled)
    {
        objectColor += specularColor;
    }

    vec3 cloudColor = GetCloudColor(in_CloudUV);

    float materialOpacity = _MaterialConstants.Material.Opacity;
    if ((_RenderItemConstantsPS.OverrideFlags & MATERIAL_OVERRIDE_ALPHA) != 0u)
    {
        materialOpacity = _RenderItemConstantsPS.MaterialOpacity;
    }

    out_Color = vec4(
        objectColor * cloudColor * _RenderItemConstantsPS.TintColor,
        materialOpacity * diffuseTextureColor.w * _RenderItemConstantsPS.Opacity);
}