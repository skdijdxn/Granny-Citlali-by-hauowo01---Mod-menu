#pragma vertex vert_img
#pragma fragment frag
#pragma target 4.0
#include "UnityCG.cginc"
// Granny runs in Gamma space. Keep PrimoToon's lighting math in Linear
// without changing any other game shader, UI, or project setting.
// Set to zero only when the host already supplies Linear inputs/output.
float _GrannyGammaWorkflow;
float _GrannyBoundEnvironment;

float3 PrimoGammaToLinear(float3 rgb)
{
    rgb = max(rgb, 0.0);
    return lerp(pow((rgb + 0.055) / 1.055, 2.4), rgb / 12.92, rgb <= 0.04045);
}

float3 PrimoLinearToGamma(float3 rgb)
{
    rgb = max(rgb, 0.0);
    return lerp(1.055 * pow(rgb, 1.0 / 2.4) - 0.055, rgb * 12.92, rgb <= 0.0031308);
}

float3 PrimoColorToLinear(float3 color)
{
    return _GrannyGammaWorkflow > 0.5 ? PrimoGammaToLinear(color) : color;
}

float4 PrimoColorToLinear(float4 color)
{
    return float4(PrimoColorToLinear(color.rgb), color.a);
}

float4 PrimoColorToOutput(float4 color)
{
    return float4(_GrannyGammaWorkflow > 0.5 ? PrimoLinearToGamma(color.rgb) : color.rgb, color.a);
}

// Color textures only: data maps, normals, masks and specular ramps bypass
// this conversion. Texture alpha always retains its authored numeric value.
float4 PrimoSampleColor(Texture2D tex, SamplerState smp, float2 uv)
{
    return PrimoColorToLinear(tex.Sample(smp, uv));
}

float3 PrimoBoundEnvironment(float3 color)
{
    color = max(color, 0.0);
    // Toon albedo uses environmental tint, not unbounded HDR exposure.
    // Preserve dimming and hue while preventing any channel multiplying >1.
    float peak = max(color.r, max(color.g, color.b));
    return _GrannyBoundEnvironment > 0.5 ? color / max(1.0, peak) : color;
}


Texture2D _ProbeTex; SamplerState sampler_ProbeTex; float4 _ProbeColor;
float4 _ProbeLightPosX, _ProbeLightPosY, _ProbeLightPosZ, _ProbeAttenuation, _ProbeLightColors[4], _ProbeMainLight, _ProbeZeroSH;
// apache license: https://gitlab.com/s-ilent/filamented/-/blob/master/Filamented/SharedFilteringLib.hlsl
vector<float, 4> cubic(float v){
    vector<float, 4> n = vector<float, 4>(1.0, 2.0, 3.0, 4.0) - v;
    vector<float, 4> s = n * n * n;
    float x = s.x;
    float y = s.y - 4.0 * s.x;
    float z = s.z - 4.0 * s.y + 6.0 * s.x;
    float w = 6.0 - x - y - z;
    return vector<float, 4>(x, y, z, w);
}

vector<float, 4> SampleTexture2DBicubicFilter(Texture2D tex, SamplerState smp, vector<float, 2> coord, const vector<float, 4> texSize){
    coord = coord * texSize.xy - 0.5;
    float fx = frac(coord.x);
    float fy = frac(coord.y);
    coord.x -= fx;
    coord.y -= fy;

    vector<float, 4> xcubic = cubic(fx);
    vector<float, 4> ycubic = cubic(fy);

    vector<float, 4> c = vector<float, 4>(coord.x - 0.5, coord.x + 1.5, coord.y - 0.5, coord.y + 1.5);
    vector<float, 4> s = vector<float, 4>(xcubic.x + xcubic.y, xcubic.z + xcubic.w, ycubic.x + ycubic.y, ycubic.z + ycubic.w);
    vector<float, 4> offset = c + vector<float, 4>(xcubic.y, xcubic.w, ycubic.y, ycubic.w) / s;

    vector<float, 4> sample0 = tex.Sample(smp, vector<float, 2>(offset.x, offset.z) * texSize.zw);
    vector<float, 4> sample1 = tex.Sample(smp, vector<float, 2>(offset.y, offset.z) * texSize.zw);
    vector<float, 4> sample2 = tex.Sample(smp, vector<float, 2>(offset.x, offset.w) * texSize.zw);
    vector<float, 4> sample3 = tex.Sample(smp, vector<float, 2>(offset.y, offset.w) * texSize.zw);

    float sx = s.x / (s.x + s.y);
    float sy = s.z / (s.z + s.w);

    return lerp(
        lerp(sample3, sample2, sx),
        lerp(sample1, sample0, sx), sy);
}

float4 PrimoSampleColorBicubic(Texture2D tex, SamplerState smp, float2 uv, float4 texSize)
{
    return PrimoColorToLinear(SampleTexture2DBicubicFilter(tex, smp, uv, texSize));
}
// environment lighting function
vector<fixed, 4> calculateEnvLighting(vector<float, 3> vertexWSInput){
    // get all the point light positions
    vector<half, 3> firstPointLightPos = { _ProbeLightPosX.x, _ProbeLightPosY.x, _ProbeLightPosZ.x };
    vector<half, 3> secondPointLightPos = { _ProbeLightPosX.y, _ProbeLightPosY.y, _ProbeLightPosZ.y };
    vector<half, 3> thirdPointLightPos = { _ProbeLightPosX.z, _ProbeLightPosY.z, _ProbeLightPosZ.z };
    vector<half, 3> fourthPointLightPos = { _ProbeLightPosX.w, _ProbeLightPosY.w, _ProbeLightPosZ.w };

    // get all the point light attenuations
    float firstPointLightAtten = 2 * rsqrt(max(_ProbeAttenuation.x, 1e-6));
    float secondPointLightAtten = 2 * rsqrt(max(_ProbeAttenuation.y, 1e-6));
    float thirdPointLightAtten = 2 * rsqrt(max(_ProbeAttenuation.z, 1e-6));
    float fourthPointLightAtten = 2 * rsqrt(max(_ProbeAttenuation.w, 1e-6));

    // first, get the distance between each vertex and all of the point light positions,
    // then invert the result and apply attenuation, saturate to prevent my guy from glowing
    // lastly, multiply it to the corresponding light's color
    vector<half, 3> firstPointLight = saturate(lerp(1, 0, distance(vertexWSInput, firstPointLightPos) - 
                                      firstPointLightAtten)) * PrimoColorToLinear(_ProbeLightColors[0].rgb);
    vector<half, 3> secondPointLight = saturate(lerp(1, 0, distance(vertexWSInput, secondPointLightPos) - 
                                       secondPointLightAtten)) * PrimoColorToLinear(_ProbeLightColors[1].rgb);
    vector<half, 3> thirdPointLight = saturate(lerp(1, 0, distance(vertexWSInput, thirdPointLightPos) - 
                                      thirdPointLightAtten)) * PrimoColorToLinear(_ProbeLightColors[2].rgb);
    vector<half, 3> fourthPointLight = saturate(lerp(1, 0, distance(vertexWSInput, fourthPointLightPos) - 
                                       fourthPointLightAtten)) * PrimoColorToLinear(_ProbeLightColors[3].rgb);

    // THIS COULD USE SOME IMPROVEMENTS, I DON'T KNOW HOW TO DISABLE THIS FOR SPOT LIGHTS
    // compare with all of the other point lights
    vector<half, 3> pointLightCalc = firstPointLight;
    pointLightCalc = max(pointLightCalc, secondPointLight);
    pointLightCalc = max(pointLightCalc, thirdPointLight);
    pointLightCalc = max(pointLightCalc, fourthPointLight);

    // get the color of whichever's greater between the light direction and the strongest nearby point light
    vector<fixed, 4> environmentLighting = max(PrimoColorToLinear(_ProbeMainLight), vector<fixed, 4>(pointLightCalc, 1));
    // now get whichever's greater than the result of the first and the nearest light probe
    vector<half, 3> ShadeSH9Alternative = vector<half, 3>(_ProbeZeroSH.w, _ProbeZeroSH.w, _ProbeZeroSH.w) + 
                                          vector<half, 3>(_ProbeZeroSH.z, _ProbeZeroSH.z, _ProbeZeroSH.z) / 3.0;
    //environmentLighting = max(environmentLighting, vector<fixed, 4>(ShadeSH9(vector<half, 4>(0, 0, 0, 1)), 1));
    environmentLighting = max(environmentLighting, vector<fixed, 4>(PrimoColorToLinear(ShadeSH9Alternative), 1));

    environmentLighting.rgb = PrimoBoundEnvironment(environmentLighting.rgb);
    return environmentLighting;
}

float4 frag(v2f_img i):SV_Target {
float4 color = PrimoSampleColorBicubic(_ProbeTex,sampler_ProbeTex,float2(0.5,0.5),float4(1,1,1,1));
#if PRIMO_PROBE_MODE==1
 return PrimoColorToOutput(color);
#elif PRIMO_PROBE_MODE==2
 return PrimoColorToOutput(float4(color.rgb*0.5,color.a));
#elif PRIMO_PROBE_MODE==3
 return SampleTexture2DBicubicFilter(_ProbeTex,sampler_ProbeTex,float2(0.5,0.5),float4(1,1,1,1));
#elif PRIMO_PROBE_MODE==4
 return PrimoColorToLinear(_ProbeColor);
#elif PRIMO_PROBE_MODE==5
 return calculateEnvLighting(float3(0,0,0));
#else
 return color;
#endif
 }
