// REDES-VR - Pulido "Proyector con YouTube" (bloque 2).
// Imagen proyectada sobre Pantalla_Proyeccion: unlit (no depende de las luces del aula), con
// negros "lavados" (un proyector no da negro puro), brillo extra y vineta suave (centro mas luminoso).
// La textura del navegador UWB viene invertida en Y (_FlipY = 1). Compatible con Single Pass Instanced.
Shader "REDES-VR/Proyeccion"
{
    Properties
    {
        [MainTexture] _BaseMap ("Imagen", 2D) = "black" {}
        _Brillo ("Brillo", Range(0.5, 3)) = 1.3
        _Negro ("Negro lavado", Range(0, 0.3)) = 0.05
        _Vineta ("Vineta", Range(0, 1)) = 0.3
        [Toggle] _FlipY ("Invertir Y", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Proyeccion"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _Brillo, _Negro, _Vineta, _FlipY;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            Varyings vert (Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(i.positionOS.xyz);
                o.uv = i.uv;
                return o;
            }

            half4 frag (Varyings v) : SV_Target
            {
                float2 uv = v.uv;
                if (_FlipY > 0.5) uv.y = 1.0 - uv.y;
                half3 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).rgb;
                c = c * (1.0 - _Negro) + _Negro;                      // negro lavado
                float2 d = (v.uv - 0.5) * float2(1.0, 0.625);          // pantalla 16:10
                float vig = 1.0 - _Vineta * smoothstep(0.15, 0.62, length(d));
                return half4(c * _Brillo * vig, 1.0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
