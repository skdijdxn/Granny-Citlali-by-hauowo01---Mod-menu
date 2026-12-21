Shader "MiSide/WhiteHologram"
{
    Properties
    {
        _MainTex ("Main Texture", 2D) = "white" {}
        _Color ("Tint Color", Color) = (0.96, 0.98, 1.0, 0.72)
        _RimColor ("Rim Glow Color", Color) = (1.0, 1.0, 1.0, 1.0)
        _RimPower ("Fresnel Power", Range(0.5, 6.0)) = 2.1
        _RimStrength ("Rim Strength", Range(0.0, 3.0)) = 1.45
        _BaseAlpha ("Core Alpha", Range(0.05, 0.9)) = 0.24
        _ScanFreq ("Scanline Frequency", Float) = 38.0
        _ScanSpeed ("Scanline Scroll Speed", Float) = 2.6
        _ScanStrength ("Scanline Contrast", Range(0.0, 0.8)) = 0.26
        _DetailBlend ("Texture Detail Blend", Range(0.0, 1.0)) = 0.55
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        LOD 200

        // Pass 1: Depth-only prepass so interior body/clothing layers never bleed through in messy X-ray overlap
        Pass
        {
            Name "HologramDepthPrepass"
            ZWrite On
            ColorMask 0
            Cull Back

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
            };

            v2f vertDepth(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                return o;
            }

            fixed4 fragDepth(v2f i) : SV_Target
            {
                return 0;
            }
            ENDCG
        }

        // Pass 2: Luminous pure-white Fresnel + animated scanline holographic pass
        Pass
        {
            Name "WhiteHologramForward"
            Tags { "LightMode"="Always" }
            ZWrite Off
            ZTest LEqual
            Cull Back
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            fixed4 _RimColor;
            float _RimPower;
            float _RimStrength;
            float _BaseAlpha;
            float _ScanFreq;
            float _ScanSpeed;
            float _ScanStrength;
            float _DetailBlend;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
            };

            v2f vert(appdata v)
            {
                v2f o;
                float4 wp = mul(unity_ObjectToWorld, v.vertex);
                // Subtle holographic micro-glitch horizontal drift band
                float band = sin(wp.y * 10.0 - _Time.y * 5.0);
                float glitch = step(0.985, sin(_Time.y * 17.3 + wp.y * 3.1)) * band * 0.012;
                wp.x += glitch;
                o.worldPos = wp.xyz;
                o.pos = mul(UNITY_MATRIX_VP, wp);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 N = normalize(i.worldNormal);
                float3 V = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float ndotv = saturate(abs(dot(N, V)));
                float fresnel = pow(1.0 - ndotv, _RimPower);

                // Preserve subtle monochrome luminance detail from Ororon's texture so face/hair/outfit read cleanly
                fixed4 texCol = tex2D(_MainTex, i.uv);
                float luma = dot(texCol.rgb, float3(0.299, 0.587, 0.114));
                float detail = lerp(1.0, lerp(0.58, 1.08, luma), _DetailBlend);

                // Smooth animated horizontal scanlines + subtle high-frequency flicker
                float scanWave = 0.5 + 0.5 * sin(i.worldPos.y * _ScanFreq - _Time.y * _ScanSpeed);
                float scanFine = 0.5 + 0.5 * sin(i.worldPos.y * (_ScanFreq * 3.0) + _Time.y * 6.0);
                float scan = lerp(1.0 - _ScanStrength, 1.0, scanWave * 0.75 + scanFine * 0.25);
                float flicker = 0.94 + 0.06 * sin(_Time.y * 11.7) * sin(_Time.y * 4.3);

                // Pure white holographic emission + strong white rim glow
                float3 baseRgb = _Color.rgb * detail * scan * flicker;
                float3 rimRgb = _RimColor.rgb * (fresnel * _RimStrength);
                float3 rgb = saturate(baseRgb + rimRgb);

                // Respect _Color.a so Granny's native Slendrina crib fade-out works seamlessly
                float holoAlpha = saturate((_BaseAlpha + fresnel * 0.76) * scan * flicker);
                float finalAlpha = saturate(holoAlpha * _Color.a * texCol.a);
                return fixed4(rgb, finalAlpha);
            }
            ENDCG
        }
    }
    FallBack Off
}
