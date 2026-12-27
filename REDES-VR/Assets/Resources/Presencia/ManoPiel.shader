// ManoPiel  -  REDES-VR. Manos del Modo PC con luz propia fija respecto de la camara: se ven igual (tono de
// piel y volumen) en cualquier sala, sin probes, sol ni reflejos, y por debajo del umbral del bloom.
Shader "REDES-VR/ManoPC"
{
    Properties { _BaseMap ("Paleta", 2D) = "white" {} }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Mano"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
            CBUFFER_END
            struct Entrada { float4 pos : POSITION; float3 n : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Salida { float4 pos : SV_POSITION; float3 n : TEXCOORD0; float2 uv : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };
            Salida Vert(Entrada e)
            {
                Salida s = (Salida)0;
                UNITY_SETUP_INSTANCE_ID(e);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(s);
                s.pos = TransformObjectToHClip(e.pos.xyz);
                s.n = TransformObjectToWorldNormal(e.n);
                s.uv = e.uv;
                return s;
            }
            half4 Frag(Salida s) : SV_Target
            {
                float3 n = normalize(mul((float3x3)UNITY_MATRIX_V, s.n));    // espacio de camara: +z hacia el ojo
                float luz = saturate(dot(n, normalize(float3(-0.35, 0.75, 0.55))) * 0.5 + 0.5);
                float borde = pow(1.0 - saturate(n.z), 3.0);
                half3 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, s.uv).rgb;
                c *= 0.22 + 0.80 * luz * luz + 0.08 * borde;
                return half4(c, 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
            CBUFFER_END
            float4 Vert(float4 pos : POSITION) : SV_POSITION { return TransformObjectToHClip(pos.xyz); }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
