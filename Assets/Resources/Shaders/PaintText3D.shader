// Lettering painted on a surface (the company's name on the bus): like Text3D, but one-sided -
// seen only from in front, never from behind or through the body or its windows - drawn with
// the opaque world (before the glass) and pulled a hair toward the camera so it sits on the
// paint without flickering.
// Optionally clipped to rectangles in the lettering's own plane, set per renderer (BusLivery,
// MaterialPropertyBlock) with the matrix that takes world space into it (_ClipWorldToText - world
// space, so batching that merges meshes can't throw it off): _ClipMode 1 leaves out what falls inside any of the
// _ClipCount rectangles (the lettering on the body, where a door is), 2 keeps only what's inside
// the first one (the same lettering's copy riding on that door).
Shader "Muavin/PaintText3D"
{
    Properties
    {
        _MainTex ("Font Texture", 2D) = "white" {}
        _Color ("Text Color", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "Queue" = "AlphaTest+20" "IgnoreProjector" = "True" "RenderType" = "TransparentCutout" }
        Lighting Off
        Cull Back
        Offset -1, -1
        ZWrite Off
        ZTest LEqual
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 local : TEXCOORD1;
            };

            sampler2D _MainTex;
            float _ClipMode;
            float _ClipCount;
            float4 _ClipRects[4]; // xMin, yMin, xMax, yMax
            float4x4 _ClipWorldToText;
            float4 _MainTex_ST;
            fixed4 _Color;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.color = v.color * _Color;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.local = mul(_ClipWorldToText, float4(world, 1.0)).xy;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                if (_ClipMode > 0.5)
                {
                    bool inside = false;
                    for (int r = 0; r < 4; r++)
                    {
                        float4 rect = _ClipRects[r];
                        if (r < _ClipCount && all(i.local >= rect.xy) && all(i.local <= rect.zw))
                            inside = true;
                    }
                    clip(_ClipMode > 1.5 ? (inside ? 1 : -1) : (inside ? -1 : 1));
                }
                fixed4 col = i.color;
                col.a *= tex2D(_MainTex, i.uv).a;
                return col;
            }
            ENDCG
        }
    }
}
