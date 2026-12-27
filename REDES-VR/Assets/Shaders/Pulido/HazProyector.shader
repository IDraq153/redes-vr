// REDES-VR - Pulido "Proyector con YouTube" (bloque 2).
// Haz de luz del proyector: aditivo, sin ZWrite, doble cara. uv.x = a lo ancho de cada cara (bordes suaves),
// uv.y = 0 en el lente y 1 en la pantalla (se desvanece). Polvo flotando con ruido 3D animado.
// Se atenua cerca de la camara para no "cegar" al atravesarlo. Barato: una sola pasada, sin texturas.
Shader "REDES-VR/HazProyector"
{
    Properties
    {
        _Color ("Color", Color) = (0.75, 0.85, 1, 1)
        _Intensidad ("Intensidad", Range(0, 0.5)) = 0.06
        _Polvo ("Polvo", Range(0, 3)) = 0.8
        _EscalaPolvo ("Escala del polvo", Float) = 22
        _FadeCamara ("Desvanecer cerca de la camara (m)", Float) = 0.8
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Haz"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Intensidad, _Polvo, _EscalaPolvo, _FadeCamara;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 positionWS : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };

            float Hash (float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }
            float Ruido (float3 x)
            {
                float3 i = floor(x); float3 f = frac(x);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(Hash(i), Hash(i + float3(1,0,0)), f.x),
                                 lerp(Hash(i + float3(0,1,0)), Hash(i + float3(1,1,0)), f.x), f.y),
                            lerp(lerp(Hash(i + float3(0,0,1)), Hash(i + float3(1,0,1)), f.x),
                                 lerp(Hash(i + float3(0,1,1)), Hash(i + float3(1,1,1)), f.x), f.y), f.z);
            }

            Varyings vert (Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = i.uv;
                return o;
            }

            half4 frag (Varyings v) : SV_Target
            {
                float borde = pow(saturate(sin(PI * saturate(v.uv.x))), 0.7);
                float largo = lerp(1.0, 0.3, saturate(v.uv.y));
                float3 p = v.positionWS * _EscalaPolvo + float3(0.0, _Time.y * 0.12, _Time.y * 0.05);
                float polvo = pow(saturate(Ruido(p)), 10.0) * _Polvo;
                float cerca = saturate(distance(v.positionWS, _WorldSpaceCameraPos) / max(_FadeCamara, 0.01));
                float k = _Intensidad * (largo + polvo * 4.0) * borde * cerca;
                return half4(_Color.rgb * k, 1.0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
