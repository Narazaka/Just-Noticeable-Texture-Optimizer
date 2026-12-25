Shader "Hidden/Jnto"
{
    Properties
    {
        _MainTex ("", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #pragma target 5.0
        #include "UnityCG.cginc"
        #define BLOCK 16

        Texture2D _A;
        Texture2D _B;
        Texture2D _MainTex;
        SamplerState sampler_linear_clamp;
        float4 _Size;
        float4 _Height; // 絵の下端の高さ, 1 画素の高さ, 腰の高さ, 足元の重み

        struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        v2f vert(appdata_img v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord; return o; }

        float3 LabCurve(float3 t) { return t > 0.008856 ? pow(max(t, 1e-9), 1.0 / 3.0) : 7.787 * t + 16.0 / 116.0; }
        float3 Lab(float3 c)
        {
            c = saturate(c);
            float3 xyz = float3(dot(c, float3(.4124, .3576, .1805)) / .9505, dot(c, float3(.2126, .7152, .0722)), dot(c, float3(.0193, .1192, .9505)) / 1.089);
            float3 f = LabCurve(xyz);
            return float3(116 * f.y - 16, 500 * (f.x - f.y), 200 * (f.y - f.z));
        }
        ENDCG

        // 0: ブロックごとの色差 (ΔE76 の RMS)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float frag(v2f i) : SV_Target
            {
                int2 origin = int2(i.pos.xy) * BLOCK;
                float sum = 0;
                [loop] for (int y = 0; y < BLOCK; y++)
                [loop] for (int x = 0; x < BLOCK; x++)
                {
                    int3 p = int3(origin + int2(x, y), 0);
                    float3 d = Lab(_A.Load(p).rgb) - Lab(_B.Load(p).rgb);
                    sum += dot(d, d);
                }
                return sqrt(sum / (BLOCK * BLOCK));
            }
            ENDCG
        }

        // 1: ブロックごとの最小値
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                int2 origin = int2(i.pos.xy) * BLOCK;
                float4 v = 1;
                [loop] for (int y = 0; y < BLOCK; y++)
                [loop] for (int x = 0; x < BLOCK; x++)
                    v = min(v, _A.Load(int3(min(origin + int2(x, y), int2(_Size.xy) - 1), 0)));
                return v;
            }
            ENDCG
        }

        // 2: ブロックごとの最大値
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                int2 origin = int2(i.pos.xy) * BLOCK;
                float4 v = 0;
                [loop] for (int y = 0; y < BLOCK; y++)
                [loop] for (int x = 0; x < BLOCK; x++)
                    v = max(v, _A.Load(int3(min(origin + int2(x, y), int2(_Size.xy) - 1), 0)));
                return v;
            }
            ENDCG
        }

        // 3: 最上位ミップからの縮小 (2:1 なら 2x2 の平均)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target { return _MainTex.SampleLevel(sampler_linear_clamp, i.uv, 0); }
            ENDCG
        }

        // 4: 左上の領域の 4x4 ごとの平均
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                int2 origin = int2(i.pos.xy) * 4;
                float4 sum = 0;
                for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    sum += _MainTex.Load(int3(origin + int2(x, y), 0));
                return sum / 16;
            }
            ENDCG
        }

        // 5: 同じ位置の画素の写し
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target { return _MainTex.Load(int3(i.pos.xy, 0)); }
            ENDCG
        }

        // 6: ブロックごとの模様や輪郭の崩れ (色差の RMS × √(1 - 明るさの構造の一致度))。腰から足元へ軽くする
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float frag(v2f i) : SV_Target
            {
                int2 origin = int2(i.pos.xy) * BLOCK;
                float sum = 0, meanA = 0, meanB = 0, aa = 0, bb = 0, ab = 0;
                [loop] for (int y = 0; y < BLOCK; y++)
                [loop] for (int x = 0; x < BLOCK; x++)
                {
                    int3 p = int3(origin + int2(x, y), 0);
                    float3 a = Lab(_A.Load(p).rgb), b = Lab(_B.Load(p).rgb);
                    sum += dot(a - b, a - b);
                    meanA += a.x; meanB += b.x;
                    aa += a.x * a.x; bb += b.x * b.x; ab += a.x * b.x;
                }
                const float n = BLOCK * BLOCK;
                meanA /= n; meanB /= n;
                aa = max(aa / n - meanA * meanA, 0); bb = max(bb / n - meanB * meanB, 0); ab = ab / n - meanA * meanB;
                float broken = saturate(1 - (2 * ab + 9) / (aa + bb + 9));
                float height = _Height.x + i.pos.y * BLOCK * _Height.y;
                float weight = _Height.z > 0 ? lerp(_Height.w, 1, saturate(height / _Height.z)) : 1;
                return sqrt(sum / n * broken) * weight;
            }
            ENDCG
        }
    }
}
