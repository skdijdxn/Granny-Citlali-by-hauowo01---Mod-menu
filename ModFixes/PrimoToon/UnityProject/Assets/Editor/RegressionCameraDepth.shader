Shader "Hidden/PrimoToon/RegressionCameraDepth"
{
 SubShader { Pass { ZTest Always ZWrite Off Cull Off
 HLSLPROGRAM
 #pragma vertex vert_img
 #pragma fragment frag
 #include "UnityCG.cginc"
 UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
 float4 frag(v2f_img i):SV_Target { float d=LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv)); return float4(d,d,d,1); }
 ENDHLSL
 } }
}