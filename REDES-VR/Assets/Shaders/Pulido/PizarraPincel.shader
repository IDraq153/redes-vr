// REDES-VR - Pulido P2 "Pizarra usable".
// Pincel para dibujar en la RenderTexture de la pizarra (lo usa PizarraAula con un CommandBuffer).
// Dibuja un segmento redondeado (capsula 2D) de _Seg.xy a _Seg.zw (uv de la RT) con radio _Params.x px
// y borde suavizado de 1 px. Solo se rasteriza el rectangulo del trazo (no la RT entera).
// RGB: SrcAlpha/OneMinusSrcAlpha (la RT se limpia a blanco transparente, asi los bordes funden a blanco).
// Alfa: plumon = One/OneMinusSrcAlpha (suma tinta); borrador = Zero/OneMinusSrcAlpha (quita tinta).
Shader "REDES-VR/PizarraPincel"
{
    Properties
    {
        _Color ("Color", Color) = (0, 0, 0, 1)
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlendA ("Src alfa", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlendA ("Dst alfa", Float) = 10
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Pincel"
            ZWrite Off ZTest Always Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, [_SrcBlendA] [_DstBlendA]
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _Color;
            float4 _Seg;      // p0.xy, p1.xy (uv de la RT)
            float4 _Params;   // x = radio (px), y = ancho RT, z = alto RT

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings vert (Attributes i)
            {
                Varyings o;
                float3 w = TransformObjectToWorld(i.positionOS.xyz);   // el quad ya esta en uv (0..1)
                o.uv = w.xy;
                o.positionCS = TransformWorldToHClip(w);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                float2 s = _Params.yz;
                float2 p = i.uv * s, a = _Seg.xy * s, b = _Seg.zw * s;
                float2 ab = b - a;
                float t = saturate(dot(p - a, ab) / max(dot(ab, ab), 1e-5));
                float d = length(p - (a + ab * t));
                float cov = saturate(_Params.x - d + 0.5);
                return half4(_Color.rgb, _Color.a * cov);
            }
            ENDHLSL
        }
    }
}
