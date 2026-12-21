Shader "Hidden/PrimoToon/RegressionColor"
{
 Properties { _ProbeTex("Probe",2D)="white"{} }
 SubShader
 {
 Pass
 {
 ZTest Always
 ZWrite Off
 Cull Off
 HLSLPROGRAM
 #define PRIMO_PROBE_MODE 0
 #include_with_pragmas "RegressionColorBody.hlsl"
 ENDHLSL
 }
 Pass
 {
 ZTest Always
 ZWrite Off
 Cull Off
 HLSLPROGRAM
 #define PRIMO_PROBE_MODE 1
 #include_with_pragmas "RegressionColorBody.hlsl"
 ENDHLSL
 }
 Pass
 {
 ZTest Always
 ZWrite Off
 Cull Off
 HLSLPROGRAM
 #define PRIMO_PROBE_MODE 2
 #include_with_pragmas "RegressionColorBody.hlsl"
 ENDHLSL
 }
 Pass
 {
 ZTest Always
 ZWrite Off
 Cull Off
 HLSLPROGRAM
 #define PRIMO_PROBE_MODE 3
 #include_with_pragmas "RegressionColorBody.hlsl"
 ENDHLSL
 }
 Pass
 {
 ZTest Always
 ZWrite Off
 Cull Off
 HLSLPROGRAM
 #define PRIMO_PROBE_MODE 4
 #include_with_pragmas "RegressionColorBody.hlsl"
 ENDHLSL
 }
 Pass
 {
 ZTest Always
 ZWrite Off
 Cull Off
 HLSLPROGRAM
 #define PRIMO_PROBE_MODE 5
 #include_with_pragmas "RegressionColorBody.hlsl"
 ENDHLSL
 }
 }
}
