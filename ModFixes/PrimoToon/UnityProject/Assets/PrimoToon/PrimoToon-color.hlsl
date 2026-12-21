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

