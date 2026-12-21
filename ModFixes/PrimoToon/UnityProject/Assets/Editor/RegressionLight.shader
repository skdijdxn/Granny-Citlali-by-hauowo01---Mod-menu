Shader "Hidden/PrimoToon/RegressionLight" { SubShader { Pass { ZTest Always ZWrite Off Cull Off HLSLPROGRAM
#pragma vertex vert_img
#pragma fragment frag
#pragma target 4.0
#include "UnityCG.cginc"
float4 _ProbeLight; float4 _ProbeVertex;
/* helper functions */

// Shared inline states keep native spotlight/cube shadow variants below the
// D3D11 limit of sixteen samplers. Data map payloads stay unconverted.
SamplerState primo_trilinear_repeat_sampler;
SamplerState primo_linear_clamp_sampler;

// Unity supplies a direction for directional lights (w=0), but a world
// position for point/spot lights (w=1). Keep this calculation in float:
// subtracting two distant world positions in half precision loses detail.
float3 safeNormalize3(float3 value, float3 fallbackDirection){
    float lengthSquared = dot(value, value);
    return lengthSquared > 1e-8 ? value * rsqrt(lengthSquared) : fallbackDirection;
}

float3 getlightDir(float3 vertexWS){
    float3 lightDir = _ProbeLight.xyz - vertexWS * _ProbeLight.w;
    return safeNormalize3(lightDir, float3(0.70710678, 0.70710678, 0.0));
}

float4 frag(v2f_img i):SV_Target { return float4(getlightDir(_ProbeVertex.xyz),1); }
ENDHLSL } } }