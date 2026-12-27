Shader "Campus/WallPattern"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.72, 0.81, 0.86, 1)
        _StripeColor ("Vertical Stripe Color", Color) = (0.83, 0.89, 0.92, 1)
        _MotifColor ("Diamond Motif Color", Color) = (0.56, 0.68, 0.76, 1)
        _StripePeriod ("Stripe Period (m)", Float) = 0.6
        _MotifPeriod ("Motif Period (m)", Float) = 1.2
        _Glossiness ("Smoothness", Range(0,1)) = 0.14
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 200
        Cull Off

        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows
        #pragma target 3.0

        fixed4 _BaseColor;
        fixed4 _StripeColor;
        fixed4 _MotifColor;
        float _StripePeriod;
        float _MotifPeriod;
        half _Glossiness;

        struct Input
        {
            float3 worldPos;
            float3 worldNormal;
        };

        void surf (Input IN, inout SurfaceOutputStandard o)
        {
            float3 n = normalize(IN.worldNormal);
            float up = abs(n.y);
            // 竖条纹沿墙面水平方向展开：法线偏X用Z，否则用X，保证各朝向墙面竖纹竖直
            float u = abs(n.x) > abs(n.z) ? IN.worldPos.z : IN.worldPos.x;
            float v = IN.worldPos.y;

            // 细竖条纹（仅垂直线，无水平线，避免方格感）
            float su = frac(u / _StripePeriod);
            float stripeMask = 1.0 - smoothstep(0.06, 0.13, abs(su - 0.5));
            fixed3 col = lerp(_BaseColor.rgb, _StripeColor.rgb, stripeMask);

            // 交错菱形小花纹：相邻行错位半个周期，孤立菱形不成网格
            float row = floor(v / _MotifPeriod);
            float uu = u + fmod(row, 2.0) * _MotifPeriod * 0.5;
            float2 q = float2(frac(uu / _MotifPeriod) - 0.5, frac(v / _MotifPeriod) - 0.5);
            float diamond = abs(q.x) + abs(q.y);
            float motifMask = 1.0 - smoothstep(0.09, 0.13, diamond);
            col = lerp(col, _MotifColor.rgb, motifMask * 0.85);

            // 水平面（顶/底面）用纯基色，避免顶面出现拉伸图案
            col = lerp(col, _BaseColor.rgb, smoothstep(0.5, 0.9, up));

            o.Albedo = col;
            o.Metallic = 0.0;
            o.Smoothness = _Glossiness;
            o.Alpha = 1.0;
        }
        ENDCG
    }
    FallBack "Standard"
}
