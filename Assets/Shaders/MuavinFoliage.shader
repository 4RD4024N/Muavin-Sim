// Leaves and grass that move in the wind (WorldEnvironment's _MuavinWind / _MuavinWindDir).
// How much a vertex moves: with _VERTEX_COLOR its color's alpha (GrassClumps.glb: 0 at the
// root, 1 at the tip) and its color as albedo; without, its height over the object's origin
// against _WindHeight (the trees' crowns). Every copy sways out of step, by where it stands.
// With _WIND_RED its color's red is the weight instead, and the color isn't albedo (the
// 2026-10-13 trees: 0 at the trunk's foot, 1 at the twigs and leaves - the bark sways with them).
// _BaseMap textures it; with _ALPHATEST_ON its alpha cuts the leaf cards' outlines, in the
// shadows too.
// Thin blades light from both sides, with a little sunlight shining through from behind
// (_Translucency). With _FadeEnd set, copies shrink into the ground toward that distance
// instead of popping out (the scattered grass).
Shader "MuavinSim/Foliage"
{
    Properties
    {
        _BaseColor("Color", Color) = (1, 1, 1, 1)
        _BaseMap("Texture (rgb, a cut)", 2D) = "white" {}
        _Cutoff("Alpha Cut", Range(0, 1)) = 0.5
        [Toggle(_ALPHATEST_ON)] _AlphaClip("Alpha Clip", Float) = 0
        [Toggle(_WIND_RED)] _WindRed("Wind From Vertex Red", Float) = 0
        [Toggle(_VERTEX_COLOR)] _VertexColor("Vertex Color (rgb albedo, a wind)", Float) = 0
        _Smoothness("Smoothness", Range(0, 1)) = 0.15
        _WindStrength("Wind Sway (m)", Float) = 0.2
        _WindHeight("Wind Height (m, without vertex color)", Float) = 8
        _Translucency("Translucency", Range(0, 2)) = 0.4
        _NormalUp("Normals Toward Up", Range(0, 1)) = 0
        _FadeStart("Shrink From (m)", Float) = 0
        _FadeEnd("Gone At (m, 0 = never)", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "MuavinCommon.hlsl"

        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            float4 _BaseMap_ST;
            half _Cutoff;
            half _Smoothness;
            float _WindStrength;
            float _WindHeight;
            half _Translucency;
            half _NormalUp;
            float _FadeStart;
            float _FadeEnd;
            half _Cull;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            half4 color : COLOR;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            half3 color : TEXCOORD2;
            half fogFactor : TEXCOORD3;
            float2 uv : TEXCOORD4;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        // The vertex in world space after the wind and the distance shrink.
        float3 FoliagePosition(Attributes input)
        {
            float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
            float3 pivot = TransformObjectToWorld(float3(0.0, 0.0, 0.0));

        #if defined(_VERTEX_COLOR)
            float weight = input.color.a;
        #elif defined(_WIND_RED)
            float weight = input.color.r;
        #else
            float weight = saturate(input.positionOS.y / max(_WindHeight, 0.01));
            weight *= weight;
        #endif

            float t = _Time.y;
            float2 routeKey = MuavinRouteKey(pivot.xz); // unchanged by an origin shift
            float phase = dot(routeKey, float2(0.071, 0.113));
            float gust = 0.55 + 0.45 * sin(t * 0.8 + phase) * sin(t * 0.37 + phase * 1.3);
            float sway = sin(t * 1.9 + phase * 3.0) * 0.35;
            float flutter = sin(t * 6.3 + dot(float3(routeKey.x, pivot.y, routeKey.y) + (positionWS - pivot), float3(1.3, 0.7, 1.1))) * 0.12;
            float2 direction = _MuavinWindDir.xz;
            direction = dot(direction, direction) > 1e-6 ? normalize(direction) : float2(1.0, 0.0);
            float amount = _WindStrength * _MuavinWind * weight;
            positionWS.xz += direction * amount * (gust + sway) + float2(direction.y, -direction.x) * amount * flutter;
            positionWS.y -= amount * gust * 0.25 * weight;

            if (_FadeEnd > 0.0)
            {
                float distance = length(pivot - _WorldSpaceCameraPos);
                float keep = saturate((_FadeEnd - distance) / max(_FadeEnd - _FadeStart, 0.01));
                positionWS = pivot + (positionWS - pivot) * keep;
            }
            return positionWS;
        }

        Varyings FoliageVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.positionWS = FoliagePosition(input);
            output.positionCS = TransformWorldToHClip(output.positionWS);
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        #if defined(_VERTEX_COLOR)
            output.color = input.color.rgb;
        #else
            output.color = half3(1.0, 1.0, 1.0);
        #endif
            output.fogFactor = ComputeFogFactor(output.positionCS.z);
            output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
            return output;
        }

        // The texture at this point; a leaf card's cut-away part discarded.
        half4 FoliageTexture(float2 uv)
        {
            half4 texel = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
        #if defined(_ALPHATEST_ON)
            clip(texel.a - _Cutoff);
        #endif
            return texel;
        }

        half3 FoliageNormal(Varyings input, bool front)
        {
            half3 n = normalize(input.normalWS) * (front ? 1.0 : -1.0);
            return normalize(lerp(n, half3(0.0, 1.0, 0.0), _NormalUp));
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex FoliageVertex
            #pragma fragment FoliageFragment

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
            #pragma shader_feature_local _VERTEX_COLOR
            #pragma shader_feature_local _WIND_RED
            #pragma shader_feature_local _ALPHATEST_ON

            half4 FoliageFragment(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half3 normalWS = FoliageNormal(input, IS_FRONT_VFACE(face, true, false));
                half3 albedo = _BaseColor.rgb * input.color * FoliageTexture(input.uv).rgb;

                // Sun through the leaves, toward the viewer.
                Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half through = pow(saturate(dot(view, -sun.direction)), 4.0) * sun.shadowAttenuation;

                SurfaceData surface = (SurfaceData)0;
                surface.albedo = albedo;
                surface.metallic = 0.0;
                surface.specular = half3(0.0, 0.0, 0.0);
                surface.smoothness = _Smoothness;
                surface.normalTS = half3(0.0, 0.0, 1.0);
                surface.occlusion = 1.0;
                surface.alpha = 1.0;
                surface.emission = albedo * sun.color * through * _Translucency;
                return MuavinShade(input.positionWS, normalWS, input.positionCS, input.fogFactor, surface);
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
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVertex
            #pragma fragment ShadowFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_instancing
            #pragma shader_feature_local _VERTEX_COLOR
            #pragma shader_feature_local _WIND_RED
            #pragma shader_feature_local _ALPHATEST_ON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct ShadowVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            ShadowVaryings ShadowVertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 positionWS = FoliagePosition(input);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif
                ShadowVaryings output;
                output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS)));
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 ShadowFragment(ShadowVaryings input) : SV_Target
            {
                FoliageTexture(input.uv);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex FoliageVertex
            #pragma fragment DepthFragment
            #pragma multi_compile_instancing
            #pragma shader_feature_local _VERTEX_COLOR
            #pragma shader_feature_local _WIND_RED
            #pragma shader_feature_local _ALPHATEST_ON

            half DepthFragment(Varyings input) : SV_Target
            {
                FoliageTexture(input.uv);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex FoliageVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma shader_feature_local _VERTEX_COLOR
            #pragma shader_feature_local _WIND_RED
            #pragma shader_feature_local _ALPHATEST_ON

            half4 DepthNormalsFragment(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                FoliageTexture(input.uv);
                return half4(NormalizeNormalPerPixel(FoliageNormal(input, IS_FRONT_VFACE(face, true, false))), 0.0);
            }
            ENDHLSL
        }
    }
}
