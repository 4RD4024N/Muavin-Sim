// The route buildings' windows (Bld_Window, Bld_Shop): glass by day, and after dark some of
// them lit from inside. Which ones: every window carries its own random value in its vertex
// color (r; the scene builder writes it - PlayerSceneSetup.BuildingWindowMeshes), lit when
// under the share of windows WorldEnvironment wants lit at this hour (_MuavinWindowsLit, more
// in the evening, a few late at night), each building more or fewer by where it stands. g picks
// the light's tone (mostly warm, some neutral, a few TV-blue), b marks shop fronts
// (_MuavinShopsLit: lit through the evening, mostly dark after closing).
Shader "MuavinSim/Window"
{
    Properties
    {
        _BaseColor("Glass", Color) = (0.2, 0.25, 0.3, 1)
        _Smoothness("Smoothness", Range(0, 1)) = 0.85
        _Glow("Lit Brightness", Float) = 1.6
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "MuavinCommon.hlsl"

        float _MuavinWindowsLit;
        float _MuavinShopsLit;

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half _Smoothness;
            half _Glow;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            half4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            half3 glow : TEXCOORD2;
            half fogFactor : TEXCOORD3;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        half3 WindowGlow(half4 color)
        {
            float3 pivot = TransformObjectToWorld(float3(0.0, 0.0, 0.0));
            float building = frac(sin(dot(MuavinRouteKey(pivot.xz), float2(12.9898, 78.233))) * 43758.5453); // the same after an origin shift
            float share = color.b > 0.5 ? _MuavinShopsLit : _MuavinWindowsLit * lerp(0.2, 1.8, building);
            half lit = color.r < share ? 1.0 : 0.0;
            half tone = color.g;
            half3 light = tone < 0.6 ? half3(1.0, 0.7, 0.4) : tone < 0.86 ? half3(1.0, 0.9, 0.76) : half3(0.55, 0.7, 1.0);
            half brightness = 0.55 + 0.45 * frac(tone * 13.7);
            return light * (brightness * lit * _Glow);
        }

        Varyings WindowVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
            output.positionCS = position.positionCS;
            output.positionWS = position.positionWS;
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            output.glow = WindowGlow(input.color);
            output.fogFactor = ComputeFogFactor(position.positionCS.z);
            return output;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex WindowVertex
            #pragma fragment WindowFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #pragma multi_compile_instancing

            half4 WindowFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half lit = saturate(max(input.glow.r, max(input.glow.g, input.glow.b)) * 4.0);
                SurfaceData surface = (SurfaceData)0;
                // A lit window shows the room, not the sky's reflection.
                surface.albedo = _BaseColor.rgb * (1.0 - 0.6 * lit);
                surface.metallic = 0.0;
                surface.specular = half3(0.0, 0.0, 0.0);
                surface.smoothness = lerp(_Smoothness, 0.3, lit);
                surface.normalTS = half3(0.0, 0.0, 1.0);
                surface.occlusion = 1.0;
                surface.alpha = 1.0;
                surface.emission = input.glow;
                return MuavinShade(input.positionWS, normalize(input.normalWS), input.positionCS, input.fogFactor, surface);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVertex
            #pragma fragment ShadowFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            float4 ShadowVertex(Attributes input) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                return ApplyShadowClamping(positionCS);
            }

            half4 ShadowFragment() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex WindowVertex
            #pragma fragment DepthFragment
            #pragma multi_compile_instancing

            half DepthFragment(Varyings input) : SV_Target { return input.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex WindowVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing

            half4 DepthNormalsFragment(Varyings input) : SV_Target
            {
                return half4(NormalizeNormalPerPixel(normalize(input.normalWS)), 0.0);
            }
            ENDHLSL
        }
    }
}
