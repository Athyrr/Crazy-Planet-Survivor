// Cheap analytic atmosphere for the solar system copies: one ray/sphere solve per pixel, no march, no noise.
// Drawn on a sphere mesh (radius 0.5) scaled to the atmosphere radius; the planet radius is _PlanetRatio x that.
// The Sun sits at the solar system root: _SolarSunPositionWS (global, written by SolarSystemView; 0 in edit mode).
Shader "CrazyPlanet/SolarSystem/AtmosphereShell"
{
    Properties
    {
        _Color          ("Color",            Color)        = (0.35, 0.6, 1, 1)
        _PlanetRatio    ("Planet / Shell Radius", Range(0.5, 0.99)) = 0.833
        _Density        ("Density",          Range(0, 2))  = 0.1
        _Falloff        ("Height Falloff (fraction of shell)", Range(0.05, 1)) = 0.35
        _Intensity      ("Intensity",        Range(0, 4))  = 1.2
        _Ambient        ("Night Side",       Range(0, 1))  = 0.3
        _NightColor     ("Night Color (per body, property block)", Color) = (0.35, 0.6, 1, 1)
        _DiskHaze       ("Haze Over Disk",   Range(0, 1))  = 0.15
        _EdgeSoftness   ("Outer Edge Softness", Range(0.01, 4)) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "AtmosphereShell"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _PlanetRatio;
                float _Density;
                float _Falloff;
                float _Intensity;
                float _Ambient;
                half4 _NightColor;
                float _DiskHaze;
                float _EdgeSoftness;
            CBUFFER_END

            float3 _SolarSunPositionWS;

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            // Returns (near, far) distances along rd; x > y when the ray misses.
            float2 RaySphere(float3 ro, float3 rd, float radius)
            {
                float b = dot(ro, rd);
                float c = dot(ro, ro) - radius * radius;
                float h = b * b - c;
                if (h < 0.0) return float2(1.0, -1.0);
                h = sqrt(h);
                return float2(-b - h, -b + h);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 center = TransformObjectToWorld(float3(0, 0, 0));
                float shellRadius = length(TransformObjectToWorld(float3(0.5, 0, 0)) - center);
                float planetRadius = shellRadius * _PlanetRatio;
                float thickness = shellRadius - planetRadius;

                float3 ro = _WorldSpaceCameraPos - center;
                float3 rd = normalize(input.positionWS - _WorldSpaceCameraPos);

                float2 shell = RaySphere(ro, rd, shellRadius);
                if (shell.x > shell.y || shell.y <= 0.0) discard;

                // Impact parameter: distance from the center to the ray. The density is read at that height over the
                // full chord, so the rim stays continuous across the planet's limb (no hard ring); over the disk the
                // haze is cut down to _DiskHaze, the planet itself being opaque behind it.
                float tLow = -dot(ro, rd);
                float3 lowPoint = ro + rd * tLow;
                float impact = length(lowPoint);
                float chord = (shell.y - shell.x) / thickness;
                float height = max(impact - planetRadius, 0.0);
                float disk = lerp(_DiskHaze, 1.0, smoothstep(planetRadius * 0.8, planetRadius, impact));
                // Extra fade toward the shell radius so the glow dies out softly instead of stopping on the mesh edge.
                float edge = saturate(1.0 - height / thickness);
                edge = pow(edge, max(_EdgeSoftness, 0.01));
                float optical = _Density * chord * exp(-height / (thickness * _Falloff)) * disk * edge;
                float alpha = saturate(1.0 - exp(-optical));

                float3 toSun = normalize(_SolarSunPositionWS - center);
                float day = saturate(dot(normalize(lowPoint), toSun) * 0.5 + 0.5);
                float light = lerp(_Ambient, 1.0, day) * _Intensity;

                // The hue shifts from the night color to the day color; same color on both = one color dimmed at night.
                half3 hue = lerp(_NightColor.rgb, _Color.rgb, day);
                half3 color = hue * light;
                // Color alpha scales the whole shell (glow and background dimming alike).
                alpha *= _Color.a;
                return half4(color * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
