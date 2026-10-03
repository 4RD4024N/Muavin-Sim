// The haze under a street lamp after dark (StreetLights): an open cone, apex at the lamp head
// and the base on the ground (object space: apex at the origin, base radius 1 at y = -1),
// added onto the scene. Bright near the head, gone by the ground; soft at the silhouette, faded
// out close to the camera and into the fog. Drawn instanced; _Intensity is the lamps' level.
Shader "MuavinSim/LightCone"
{
    Properties
    {
        [HDR] _Color("Color", Color) = (1, 0.82, 0.55, 1)
        _Intensity("Intensity", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" }

        Pass
        {
            Name "Cone"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ConeVertex
            #pragma fragment ConeFragment
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Intensity;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 axis : TEXCOORD1;   // the apex, world space
                half down : TEXCOORD2;     // 0 at the head .. 1 at the ground
                half fogFactor : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings ConeVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.axis = TransformObjectToWorld(float3(0.0, 0.0, 0.0));
                output.down = saturate(-input.positionOS.y);
                output.fogFactor = ComputeFogFactor(position.positionCS.z);
                return output;
            }

            half4 ConeFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 toEye = _WorldSpaceCameraPos - input.positionWS;
                float distance = length(toEye);
                half3 view = toEye / max(distance, 1e-4);
                // Facing: the cone's sides seen edge-on fade out.
                float2 radial = input.positionWS.xz - input.axis.xz;
                half3 outward = normalize(half3(radial.x, 0.0, radial.y) + half3(0.0, 1e-4, 0.0));
                half facing = pow(saturate(abs(dot(outward, view))), 1.5);
                half falloff = pow(1.0 - input.down, 2.2) * smoothstep(0.0, 0.12, input.down);
                half nearFade = saturate((distance - 2.0) / 8.0);
                half3 color = _Color.rgb * (_Intensity * facing * falloff * nearFade);
                color = MixFogColor(color, half3(0.0, 0.0, 0.0), InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor));
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
}
