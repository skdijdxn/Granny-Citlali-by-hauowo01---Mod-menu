Shader "Hidden/PrimoToon/RegressionTransparent"
{
 SubShader { Tags { "Queue"="Transparent" } Pass {
  Cull Off ZWrite Off ZTest LEqual Blend SrcAlpha OneMinusSrcAlpha
  HLSLPROGRAM
  #pragma vertex vert
  #pragma fragment frag
  #include "UnityCG.cginc"
  float4 vert(float4 vertex:POSITION):SV_POSITION { return UnityObjectToClipPos(vertex); }
  float4 frag():SV_Target { return float4(0,1,0,0.5); }
  ENDHLSL
 } }
}