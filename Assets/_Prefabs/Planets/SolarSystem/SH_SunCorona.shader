// Sun corona computed in the shader: a radial glow on a camera-facing quad, no texture (no banding).
// The quad spans 2 x CoronaRadiusFactor x the Sun radius, so the Sun's edge sits at UV radius 1 / factor;
// the glow starts there and fades to exactly zero at the quad's edge. Additive.
Shader "CrazyPlanet/SolarSystem/SunCorona"
{
    Properties
    {
        [HDR] _BaseColor ("Color (written by Rebuild)", Color) = (1, 0.55, 0.12, 1)
        _SunEdge         ("Sun Edge (UV radius)", Range(0.05, 0.99)) = 0.625
        _Intensity       ("Intensity", Range(0, 4)) = 1
        _Softness        ("Softness (power of the fade)", Range(0.5, 8)) = 2.5
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "SunCorona"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                float _SunEdge;
                float _Intensity;
                float _Softness;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv * 2.0 - 1.0;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float r = length(input.uv);
                // 0 on the Sun's edge, 1 on the quad's edge; inside the disk the glow stays at full (the Sun covers it).
                float t = saturate((r - _SunEdge) / max(1.0 - _SunEdge, 1e-4));
                float glow = pow(1.0 - t, _Softness) * _Intensity;
                return half4(_BaseColor.rgb * glow, 0.0);
            }
            ENDHLSL
        }
    }
}
