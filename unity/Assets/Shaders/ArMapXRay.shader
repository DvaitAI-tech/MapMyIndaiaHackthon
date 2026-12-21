// See-through silhouette for the game's Reveal ability: one extra draw of the monster's meshes
// that only lands where the monster is HIDDEN.
//   ZTest Greater  -> only fragments behind something already in the depth buffer.
//   Stencil != 1   -> skipped where the monster itself is the visible surface (ArMap/Flat marks
//                     those pixels with 1 and every other ArMap/Flat surface resets them to 0), so
//                     a far arm or the back of the head never tints the visible creature;
//   Stencil = 1    -> and each hidden pixel is blended once, so overlapping parts do not add up.
// No depth write, no depth texture, no post-processing. Queue AlphaTest (2450): after all the
// opaque map geometry, before the transparent queue (labels stay on top of it).
// If the framebuffer has no stencil the test always passes: the silhouette still shows, only the
// two refinements above are lost.
Shader "ArMap/XRay"
{
    Properties
    {
        _Color ("Colour (alpha = strength)", Color) = (1, 0.18, 0.5, 0.85)
        _PulseSpeed ("Pulse speed (radians per second)", Float) = 9
        _PulseDepth ("Pulse depth", Range(0, 1)) = 0.4
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "AlphaTest" "IgnoreProjector" = "True" }
        Pass
        {
            Cull Back
            ZWrite Off
            ZTest Greater
            Blend SrcAlpha OneMinusSrcAlpha
            Stencil
            {
                Ref 1
                Comp NotEqual
                Pass Replace
            }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            half _PulseSpeed;
            half _PulseDepth;

            struct v2f
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR0;
            };

            v2f vert(float4 vertex : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex);
                // The pulse runs on the shader clock: nothing to update from script per frame.
                half wave = sin(_Time.y * _PulseSpeed) * 0.5 + 0.5;
                o.color = fixed4(_Color.rgb, _Color.a * (1.0 - _PulseDepth * wave));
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
