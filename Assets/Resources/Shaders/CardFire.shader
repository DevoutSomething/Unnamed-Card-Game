// A ring of procedural fire around a card, for UI Images (see PackCardFx).
//
// The Image is a quad larger than the card (card + 2.9 x _Margin); every pixel
// works out how far it is outside the card's (rounded) edge and where it sits
// around the card's perimeter. Two layers of noise in that (around, outward)
// space scroll outward over time; an erosion step turns "solid fire at the
// edge" into separate tongues further out (SHAPE), and the fire's thickness
// sets its colour (TEMPERATURE): gold cores, orange bodies, red tips, a thin
// white-hot seam. Flames rise — taller on top, and the side flames curl
// upward. Blended additively so the fire adds light like real flame.
//
// The perimeter coordinate wraps with noise that tiles exactly once around the
// card, so the ring has no seam. Driven per-frame from C#: _FireTime, _Reach
// (how far the flames reach out — the flare in/out), _Intensity.
//
// Tuned against a numpy port of this exact maths rendered to images; keep the
// two in step if you change one.
Shader "UI/CardFire"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)

        _QuadSize ("Quad size (px)", Vector) = (472, 568, 0, 0)
        _CardSize ("Card size (px)", Vector) = (240, 336, 0, 0)
        _Radius ("Card corner radius (px)", Float) = 8
        _Margin ("Flame reach at Reach 1 (px)", Float) = 80
        _TongueSize ("Flame tongue width (px)", Float) = 30
        _Stretch ("Tongue length (x width)", Float) = 3.0
        _Warp ("Sideways lick", Float) = 0.6
        _Rise ("Rise: taller on top, lower underneath", Float) = 0.45
        _Lean ("Lean: side flames curl upward", Float) = 0.9
        _Reach ("Reach (0..1.3)", Float) = 1
        _Intensity ("Intensity", Float) = 1
        _FireTime ("Time", Float) = 0
        _Seed ("Seed", Float) = 0

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
            "IgnoreProjector"="True"
            "RenderType"="Transparent"
            "PreviewType"="Plane"
            "CanUseSpriteAtlas"="True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha One          // additive: fire adds light
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"
        CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT

            struct appdata_t
            {
                float4 vertex   : POSITION;
                float4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex        : SV_POSITION;
                fixed4 color         : COLOR;
                float2 uv            : TEXCOORD0;
                float4 worldPosition : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            fixed4 _Color;
            float4 _ClipRect;
            float4 _QuadSize;
            float4 _CardSize;
            float _Radius;
            float _Margin;
            float _TongueSize;
            float _Stretch;
            float _Warp;
            float _Rise;
            float _Lean;
            float _Reach;
            float _Intensity;
            float _FireTime;
            float _Seed;

            v2f vert(appdata_t v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.worldPosition = v.vertex;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                o.color = v.color * _Color;
                return o;
            }

            float hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            // Value noise whose lattice wraps every `period` cells in x, so a
            // coordinate that runs once around the card tiles seamlessly.
            float wrapNoise(float2 p, float period)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                // +0.5: i.x is a whole number, so this wraps it exactly even when
                // i.x / period comes out as 2.9999999 instead of 3 (no seam).
                float x0 = i.x - period * floor((i.x + 0.5) / period);
                float x1 = (i.x + 1.0) - period * floor((i.x + 1.5) / period);
                float a = hash21(float2(x0, i.y));
                float b = hash21(float2(x1, i.y));
                float c = hash21(float2(x0, i.y + 1.0));
                float d = hash21(float2(x1, i.y + 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            // 4 octaves; each doubles x and the period together, so every octave still wraps.
            float fbm(float2 p, float period)
            {
                float v = 0.0;
                float amp = 0.5;
                for (int k = 0; k < 4; k++)
                {
                    v += amp * wrapNoise(p, period);
                    p = float2(p.x * 2.0, p.y * 2.0 + 13.7);
                    period *= 2.0;
                    amp *= 0.5;
                }
                return v / 0.9375;
            }

            float sdRoundBox(float2 p, float2 b, float r)
            {
                float2 q = abs(p) - b + r;
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            }

            // Position around the card's perimeter, 0..1, clockwise from the
            // top-left end of the top edge. c = half extents of the rectangle
            // through the corner centres; rr = the arc radius used to space the
            // corners (bigger than the card's own, so corner flames fan out
            // instead of bunching up).
            float perimeter01(float2 p, float2 c, float rr)
            {
                float la = 1.5707963 * rr;
                float total = 4.0 * c.x + 4.0 * c.y + 4.0 * la;
                float2 v = p - clamp(p, -c, c);
                bool inX = abs(p.x) <= c.x;
                bool inY = abs(p.y) <= c.y;
                float s;
                if (inX && p.y > 0.0)                     s = p.x + c.x;                                                  // top
                else if (!inX && !inY && p.x > 0.0 && p.y > 0.0) s = 2.0 * c.x + atan2(v.x, v.y) * rr;                   // top-right
                else if (inY && p.x > 0.0)                s = 2.0 * c.x + la + (c.y - p.y);                               // right
                else if (!inX && !inY && p.x > 0.0)       s = 2.0 * c.x + la + 2.0 * c.y + atan2(-v.y, v.x) * rr;          // bottom-right
                else if (inX)                             s = 2.0 * c.x + 2.0 * la + 2.0 * c.y + (c.x - p.x);              // bottom
                else if (!inY && p.y < 0.0)               s = 4.0 * c.x + 2.0 * la + 2.0 * c.y + atan2(-v.x, -v.y) * rr;   // bottom-left
                else if (inY)                             s = 4.0 * c.x + 3.0 * la + 2.0 * c.y + (p.y + c.y);              // left
                else                                      s = 4.0 * c.x + 3.0 * la + 4.0 * c.y + atan2(v.y, -v.x) * rr;    // top-left
                return s / total;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 p = (i.uv - 0.5) * _QuadSize.xy;     // px from the card's centre
                float2 b = _CardSize.xy * 0.5;
                float r = _Radius;
                float d = sdRoundBox(p, b, r);              // px outside the card's edge (<0 inside)

                // Fire rises: flames reach further on top, less underneath.
                float up = clamp(p.y / (b.y + _Margin), -1.0, 1.0);
                float reach = max(_Margin * _Reach * (1.0 + _Rise * up), 1.0);
                float n = saturate(d / reach);              // 0 at the edge .. 1 at the flames' reach

                // Noise space: x runs once around the card (an even, whole number
                // of cells, so it tiles with no seam), y runs outward and scrolls
                // with time — the fire streams off the card.
                float2 c = b - r;
                float rr = r + _Margin * 0.5;
                float total = 4.0 * (c.x + c.y) + 6.2831853 * rr;
                float T = _TongueSize;
                float period = max(4.0, 2.0 * floor(total / (2.0 * T) + 0.5));
                float around = perimeter01(p, c, rr);
                float outward = max(d, 0.0);
                float t = _FireTime;

                // Lean: side flames curl upward as they reach out. (On the right
                // edge 'around' runs downward, on the left upward, so shifting it
                // by the outward direction's x bends both sides up.)
                float2 v = p - clamp(p, -c, c);
                float dirx = v.x / max(length(v), 0.001);
                around += outward * _Lean * dirx / total;

                // Big slow swells, which also warp the tongues sideways (licking)...
                float body = fbm(float2(around * period * 0.5, outward / (T * 4.5) - t * 0.55 + _Seed * 1.7), period * 0.5);
                // ...and the fast tongues riding on them.
                float tongues = fbm(float2(around * period + (body - 0.5) * _Warp, outward / (T * _Stretch) - t * 1.9 + _Seed), period);
                float noise = smoothstep(0.30, 0.70, tongues * 0.7 + body * 0.3);   // full-range contrast: real gaps

                // SHAPE: a flame survives where its noise beats how far out it is —
                // solid at the edge, separate tongues further out, crisp silhouettes.
                float h = noise - n * 1.05 + 0.06 * (1.0 - n);
                float alpha = smoothstep(0.0, 0.10, h);
                float2 halfQuad = _QuadSize.xy * 0.5;
                float edge = min(halfQuad.x - abs(p.x), halfQuad.y - abs(p.y));
                alpha *= smoothstep(0.0, 14.0, edge);       // never a hard cut at the quad's edge

                // TEMPERATURE from thickness: gold cores, orange bodies, red edges and
                // tips, plus a thin white-hot seam right at the card's edge.
                float temp = saturate(h * 1.25 + exp(-outward / 4.0) * 0.7);
                float3 col = lerp(float3(0.55, 0.05, 0.01), float3(0.98, 0.25, 0.02), smoothstep(0.00, 0.20, temp));
                col = lerp(col, float3(1.00, 0.52, 0.05), smoothstep(0.20, 0.45, temp));
                col = lerp(col, float3(1.00, 0.82, 0.28), smoothstep(0.45, 0.75, temp));
                col = lerp(col, float3(1.00, 0.98, 0.88), smoothstep(0.85, 1.00, temp));
                col *= 1.0 + max(0.0, _Intensity - 1.0) * 0.6;   // the reveal burns hotter

                alpha = saturate(alpha * _Intensity);
                fixed4 o = fixed4(col, alpha) * i.color;

                #ifdef UNITY_UI_CLIP_RECT
                o.a *= UnityGet2DClipping(i.worldPosition.xy, _ClipRect);
                #endif
                return o;
            }
        ENDCG
        }
    }
}
