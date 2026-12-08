#version 450

layout(set = 2, binding = 0) uniform texture2D Texture;
layout(set = 2, binding = 1) uniform sampler Sampler;

layout(location = 2) in vec2 in_UV;
layout(location = 0) out vec4 out_Color;

void main()
{
    out_Color = vec4(0.0, 0.0, 0.0, texture(sampler2D(Texture, Sampler), in_UV).a);
}
