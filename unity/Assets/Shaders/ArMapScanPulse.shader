// The ring that sweeps across the miniature's ground when Reveal is pressed. Additive, so it can
// only brighten what is already there; it reads depth (buildings and the monster stand in front of
// it) but never writes it, so it cannot hide anything. The ring's soft edges are vertex alpha.
Shader "ArMap/ScanPulse"
{
    Properties
    {
        _Color ("Colour (alpha = strength)", Color) = (1, 0.35, 0.65, 0.9)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha One
            // Pulled towards the camera a little so it does not z-fight the flat ground layers.
            Offset -2, -2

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
                o.color = fixed4(_Color.rgb, _Color.a * v.color.a);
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
