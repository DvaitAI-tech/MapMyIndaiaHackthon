// Flat colour with a fixed "sun" computed per vertex. One pass, no textures, no scene lights,
// no LightMode tag, so it renders the same in the Built-in pipeline and in URP (as an unlit pass).
Shader "ArMap/Flat"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 1, 1, 1)
        _Shade ("Shade strength", Range(0, 1)) = 0.55
        _DepthBias ("Depth bias (negative = drawn on top of coplanar layers)", Float) = 0
        [Enum(Off, 0, On, 1)] _ZWrite ("Depth write", Float) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        // Written to the stencil wherever this surface ends up visible. 0 for the map; the game's
        // monster uses 1 so ArMap/XRay can tell "monster visible here" from "something covers it".
        _StencilRef ("Stencil value written", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Cull [_Cull]
            ZWrite [_ZWrite]
            Offset [_DepthBias], [_DepthBias]
            Stencil
            {
                Ref [_StencilRef]
                Comp Always
                Pass Replace
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            half _Shade;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                // Light in map space so the model looks the same from every placement direction.
                half3 sun = normalize(half3(0.35, 0.85, -0.40));
                half ndl = dot(normalize(v.normal), sun) * 0.5 + 0.5;
                half shade = lerp(1.0 - _Shade, 1.0, ndl);
                o.color = fixed4(_Color.rgb * shade, 1);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                return i.color;
            }
            ENDCG
        }
    }
    Fallback Off
}
