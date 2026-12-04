// Aqua Splash shimmer current for the indoor route ribbon (#135).
// The strip builder lays u across the strip (0 to 1) and v along it in route metres; bands flow toward +v.
// Dashed mode cuts the shimmer into fixed metre intervals on stairs and side steps (#137).
Shader "NaviPet/RouteShimmer"
{
    Properties
    {
        _WaterColor ("Water colour", Color) = (0.373, 0.761, 0.753, 1)
        _BandColor ("Light band colour", Color) = (0.78, 0.97, 0.95, 1)
        _EdgeColor ("Edge colour", Color) = (0.03, 0.03, 0.035, 1)
        _EdgeWidth ("Edge width (share of strip)", Range(0, 0.5)) = 0.1
        _FlowSpeed ("Flow speed (m/s)", Float) = 1.33
        _BandSpacing ("Band spacing (m)", Float) = 2.09
        _Alpha ("Alpha", Range(0, 1)) = 0.95
        [ToggleUI] _Dashed ("Dashed", Float) = 0
        _DashLength ("Dash length (m)", Float) = 0.3
        _DashGap ("Dash gap (m)", Float) = 0.2
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        // Strips are single-sided quads the walker can see from behind.
        Cull Off

        Pass
        {
            Name "RouteShimmer"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _WaterColor;
                half4 _BandColor;
                half4 _EdgeColor;
                half _EdgeWidth;
                float _FlowSpeed;
                float _BandSpacing;
                half _Alpha;
                half _Dashed;
                float _DashLength;
                float _DashGap;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float u = input.uv.x;
                float t = _Time.y;
                // Phase in radians: one band per _BandSpacing metres, moving toward +v at _FlowSpeed.
                float radiansPerMetre = TWO_PI / max(_BandSpacing, 0.01);
                float phase = (input.uv.y - t * _FlowSpeed) * radiansPerMetre;
                float soft = max(_EdgeWidth * 0.4, 1e-4);
                half edge = smoothstep(_EdgeWidth - soft, _EdgeWidth, u) * smoothstep(_EdgeWidth - soft, _EdgeWidth, 1.0 - u);
                half band = smoothstep(0.55, 1.0, sin(phase + sin(u * 6.0 + t) * 0.6));
                // Glints: three per band, drifting at half the band speed.
                half glint = smoothstep(0.92, 1.0, sin(3.0 * phase + t * _FlowSpeed * radiansPerMetre * 1.5 + u * 4.0));
                half3 col = lerp(_WaterColor.rgb, _BandColor.rgb, band * 0.75);
                col = lerp(col, half3(1, 1, 1), glint * 0.8);
                col = lerp(_EdgeColor.rgb, col, edge);
                float period = max(_DashLength + _DashGap, 0.01);
                float along = frac(input.uv.y / period) * period;
                half dash = smoothstep(0.0, 0.03, along) * (1.0 - smoothstep(_DashLength - 0.03, _DashLength, along));
                return half4(col, _Alpha * lerp(1.0, dash, _Dashed));
            }
            ENDHLSL
        }
    }
}
