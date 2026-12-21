// The game's hit sparks and death confetti: one small mesh per burst, coloured per vertex.
// Opaque and depth-tested like everything else on the miniature, so a building in front hides the
// bits behind it. No texture, no lighting, no blending. Cull Off: the bits are tiny closed shapes
// and tumble, so the winding is not worth caring about.
// Stencil 1 where a bit is visible, the same mark the monster's body leaves, so the Reveal
// silhouette (ArMap/XRay, stencil != 1) is not painted over confetti in front of a monster.
Shader "ArMap/Confetti"
{
    Properties
    {
        _Color ("Tint", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Cull Off
            ZWrite On
            Stencil
            {
                Ref 1
                Comp Always
                Pass Replace
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;

            struct appdata
            {
                float4 vertex : POSITION;
                fixed4 color : COLOR;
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
                o.color = fixed4(v.color.rgb * _Color.rgb, 1);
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
