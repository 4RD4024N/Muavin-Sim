// The route's ground surfaces - asphalt, shoulders, lines, grass, concrete, ballast, plaster -
// from tileable PBR textures (Assets/Textures/Ground) projected in world space: the route
// model has no UVs. Flat ground takes them from above; with _TRIPLANAR (barriers, walls,
// embankments) from all three axes. A low-frequency noise breaks up the repeat (brightness and
// a tint), a second texture set (_LAYER2) shows through in noise patches (worn paint, gravel
// on the shoulder), and the weather (_MuavinWetness) darkens, glosses and puddles what faces up.
Shader "MuavinSim/Ground"
{
    Properties
    {
        _BaseColor("Tint", Color) = (1, 1, 1, 1)
        _BaseMap("Albedo", 2D) = "white" {}
        [Normal] _BumpMap("Normal", 2D) = "bump" {}
        _RoughnessMap("Roughness", 2D) = "white" {}
        _TileSize("Tile Size (m)", Float) = 2
        _NormalStrength("Normal Strength", Range(0, 2)) = 1
        _SmoothnessBias("Smoothness Bias", Range(-1, 1)) = 0
        _MacroStrength("Brightness Variation", Range(0, 0.5)) = 0.12
        _VariationColor("Variation Tint", Color) = (1, 1, 1, 1)
        _VariationStrength("Variation Amount", Range(0, 1)) = 0
        _WetResponse("Wetness Response", Range(0, 1)) = 1
        _PuddleAmount("Puddles", Range(0, 1)) = 0

        [Toggle(_LAYER2)] _Layer2("Second Layer", Float) = 0
        _Layer2Color("Layer 2 Tint", Color) = (1, 1, 1, 1)
        _Layer2Map("Layer 2 Albedo", 2D) = "white" {}
        [Normal] _Layer2Bump("Layer 2 Normal", 2D) = "bump" {}
        _Layer2Roughness("Layer 2 Roughness", 2D) = "white" {}
        _Layer2Tile("Layer 2 Tile Size (m)", Float) = 2
        _Layer2Coverage("Layer 2 Coverage", Range(0, 1)) = 0.3
        _Layer2Softness("Layer 2 Edge Softness", Range(0.01, 0.5)) = 0.08
        _Layer2NoiseTiles("Layer 2 Patch Size (tiles, power of 2)", Float) = 4

        [Toggle(_TRIPLANAR)] _Triplanar("Triplanar", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "MuavinCommon.hlsl"

        // Every texture coordinate is in tiles from an origin moved in steps of this many
        // tiles: the noise periods below divide it.
        #define SNAP_TILES 512.0
        #define MACRO_TILES 16.0

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            float _TileSize;
            half _NormalStrength;
            half _SmoothnessBias;
            half _MacroStrength;
            half4 _VariationColor;
            half _VariationStrength;
            half _WetResponse;
            half _PuddleAmount;
            half4 _Layer2Color;
            float _Layer2Tile;
            half _Layer2Coverage;
            half _Layer2Softness;
            float _Layer2NoiseTiles;
            half _Cull;
        CBUFFER_END

        TEXTURE2D(_BaseMap);        SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap);        SAMPLER(sampler_BumpMap);
        TEXTURE2D(_RoughnessMap);   SAMPLER(sampler_RoughnessMap);
        TEXTURE2D(_Layer2Map);      SAMPLER(sampler_Layer2Map);
        TEXTURE2D(_Layer2Bump);     SAMPLER(sampler_Layer2Bump);
        TEXTURE2D(_Layer2Roughness); SAMPLER(sampler_Layer2Roughness);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            float3 uvw : TEXCOORD2;      // world position in tiles, from the snapped origin
            half fogFactor : TEXCOORD3;
            float3 uvw2 : TEXCOORD4;     // the same for the second layer's tile size
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings GroundVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
            output.positionCS = position.positionCS;
            output.positionWS = position.positionWS;
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            output.uvw = MuavinGroundUV(position.positionWS, _TileSize, SNAP_TILES);
            output.uvw2 = MuavinGroundUV(position.positionWS, _Layer2Tile, SNAP_TILES);
            output.fogFactor = ComputeFogFactor(position.positionCS.z);
            return output;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex GroundVertex
            #pragma fragment GroundFragment

            #pragma shader_feature_local _LAYER2
            #pragma shader_feature_local _TRIPLANAR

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

            struct GroundSample
            {
                half3 albedo;
                half3 normalWS;
                half roughness;
            };

            // One texture set at 'uvw' (tiles): from above, or from all three axes blended by
            // the surface's facing (whiteout normal blend).
            GroundSample SampleSet(TEXTURE2D_PARAM(albedoMap, albedoSampler), TEXTURE2D_PARAM(bumpMap, bumpSampler),
                TEXTURE2D_PARAM(roughMap, roughSampler), float3 uvw, half3 n, half normalStrength)
            {
                GroundSample s;
            #if defined(_TRIPLANAR)
                half3 w = pow(abs(n), 4.0);
                w /= max(w.x + w.y + w.z, 1e-4);
                float2 uvX = uvw.zy, uvY = uvw.xz, uvZ = uvw.xy;
                s.albedo = SAMPLE_TEXTURE2D(albedoMap, albedoSampler, uvX).rgb * w.x
                         + SAMPLE_TEXTURE2D(albedoMap, albedoSampler, uvY).rgb * w.y
                         + SAMPLE_TEXTURE2D(albedoMap, albedoSampler, uvZ).rgb * w.z;
                s.roughness = SAMPLE_TEXTURE2D(roughMap, roughSampler, uvX).r * w.x
                            + SAMPLE_TEXTURE2D(roughMap, roughSampler, uvY).r * w.y
                            + SAMPLE_TEXTURE2D(roughMap, roughSampler, uvZ).r * w.z;
                half3 tX = UnpackNormalScale(SAMPLE_TEXTURE2D(bumpMap, bumpSampler, uvX), normalStrength);
                half3 tY = UnpackNormalScale(SAMPLE_TEXTURE2D(bumpMap, bumpSampler, uvY), normalStrength);
                half3 tZ = UnpackNormalScale(SAMPLE_TEXTURE2D(bumpMap, bumpSampler, uvZ), normalStrength);
                tX = half3(tX.xy + n.zy, abs(tX.z) * n.x);
                tY = half3(tY.xy + n.xz, abs(tY.z) * n.y);
                tZ = half3(tZ.xy + n.xy, abs(tZ.z) * n.z);
                s.normalWS = normalize(tX.zyx * w.x + tY.xzy * w.y + tZ.xyz * w.z);
            #else
                float2 uv = uvw.xz;
                s.albedo = SAMPLE_TEXTURE2D(albedoMap, albedoSampler, uv).rgb;
                s.roughness = SAMPLE_TEXTURE2D(roughMap, roughSampler, uv).r;
                half3 t = UnpackNormalScale(SAMPLE_TEXTURE2D(bumpMap, bumpSampler, uv), normalStrength);
                s.normalWS = normalize(half3(t.x + n.x, n.y, t.y + n.z));
            #endif
                return s;
            }

            half4 GroundFragment(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half3 n = normalize(input.normalWS) * IS_FRONT_VFACE(face, 1.0, -1.0);
                float distance = length(input.positionWS - _WorldSpaceCameraPos);
                // Fine relief only near: far off it shimmers.
                half normalStrength = _NormalStrength * lerp(1.0, 0.35, saturate(distance / 120.0));

                GroundSample s = SampleSet(TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap), TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap),
                    TEXTURE2D_ARGS(_RoughnessMap, sampler_RoughnessMap), input.uvw, n, normalStrength);

                // A second, larger and turned copy of the albedo mixed in with distance: the
                // repeat stops lining up into a grid toward the horizon.
                #if !defined(_TRIPLANAR)
                half3 far = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uvw.zx * 0.25 + 0.5).rgb;
                s.albedo = lerp(s.albedo, far, 0.15 + 0.35 * saturate((distance - 10.0) / 80.0));
                #endif

                half3 albedo = s.albedo * _BaseColor.rgb;
                half3 normalWS = s.normalWS;
                half roughness = s.roughness;
                float2 ground = input.uvw.xz;

                #if defined(_LAYER2)
                GroundSample l = SampleSet(TEXTURE2D_ARGS(_Layer2Map, sampler_Layer2Map), TEXTURE2D_ARGS(_Layer2Bump, sampler_Layer2Bump),
                    TEXTURE2D_ARGS(_Layer2Roughness, sampler_Layer2Roughness), input.uvw2, n, normalStrength);
                float patchTiles = max(_Layer2NoiseTiles, 1.0);
                float patches = MuavinFbm(ground / patchTiles + 7.1, SNAP_TILES / patchTiles);
                half cut = 1.0 - _Layer2Coverage;
                half mask = smoothstep(cut - _Layer2Softness, cut + _Layer2Softness, patches);
                albedo = lerp(albedo, l.albedo * _Layer2Color.rgb, mask);
                normalWS = normalize(lerp(normalWS, l.normalWS, mask));
                roughness = lerp(roughness, l.roughness, mask);
                #endif

                // Brightness and tint drifting over tens of meters.
                float macro = MuavinFbm(ground / MACRO_TILES, SNAP_TILES / MACRO_TILES);
                albedo *= lerp(1.0 - _MacroStrength, 1.0 + _MacroStrength, macro);
                float tint = MuavinFbm(ground / (MACRO_TILES * 0.5) + 3.7, SNAP_TILES / (MACRO_TILES * 0.5));
                albedo = lerp(albedo, albedo * _VariationColor.rgb, saturate(tint * 1.6 - 0.4) * _VariationStrength);

                // Rain: what faces up turns darker and glossy, puddles in the hollows.
                half up = saturate(n.y * 2.0 - 0.6);
                half wet = saturate(_MuavinWetness) * _WetResponse * up;
                half puddle = smoothstep(0.6, 0.68, MuavinFbm(ground / 4.0 + 11.3, SNAP_TILES / 4.0))
                            * saturate(_MuavinWetness * 1.6 - 0.5) * _PuddleAmount * up;
                albedo *= lerp(1.0, 0.55, wet) * lerp(1.0, 0.8, puddle);
                half smoothness = saturate(1.0 - roughness + _SmoothnessBias);
                smoothness = lerp(smoothness, 0.86, wet);
                smoothness = lerp(smoothness, 0.97, puddle);
                normalWS = normalize(lerp(normalWS, n, saturate(wet * 0.5 + puddle)));
                // While it rains the standing water ripples with the drops.
                half rippling = puddle * saturate(_MuavinRain * 1.5);
                if (rippling > 0.01)
                {
                    float2 slope = MuavinRipples(ground * 5.0, SNAP_TILES * 5.0, _Time.y);
                    normalWS = normalize(normalWS + half3(slope.x, 0.0, slope.y) * (0.35 * rippling));
                }

                // Snow: lying white on what faces up, patchy while it settles, matte.
                if (_MuavinSnow > 0.01)
                {
                    float drift = MuavinFbm(ground / 6.0 + 21.7, SNAP_TILES / 6.0);
                    half snowy = smoothstep(0.25, 0.6, drift + _MuavinSnow * 0.9 - 0.45) * saturate(_MuavinSnow * 1.5) * up;
                    albedo = lerp(albedo, half3(0.86, 0.88, 0.92), snowy);
                    smoothness = lerp(smoothness, 0.25, snowy);
                    normalWS = normalize(lerp(normalWS, n, snowy * 0.7));
                }

                SurfaceData surface = (SurfaceData)0;
                surface.albedo = albedo;
                surface.metallic = 0.0;
                surface.specular = half3(0.0, 0.0, 0.0);
                surface.smoothness = smoothness;
                surface.normalTS = half3(0.0, 0.0, 1.0);
                surface.occlusion = 1.0;
                surface.alpha = 1.0;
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
            Cull [_Cull]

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
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex GroundVertex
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
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex GroundVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing

            half4 DepthNormalsFragment(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                half3 n = normalize(input.normalWS) * IS_FRONT_VFACE(face, 1.0, -1.0);
                return half4(NormalizeNormalPerPixel(n), 0.0);
            }
            ENDHLSL
        }
    }
}
