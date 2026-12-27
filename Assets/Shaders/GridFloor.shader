Shader "Campus/GridFloor"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.96, 0.94, 0.89, 1)
        _AltColor ("Alternate Tile Color", Color) = (0.93, 0.90, 0.84, 1)
        _LineColor ("Grout Line Color", Color) = (0.80, 0.76, 0.70, 1)
        _CellSize ("Tile Size (m)", Float) = 1.2
        _LineWidth ("Grout Width (m)", Float) = 0.035
        _Glossiness ("Smoothness", Range(0,1)) = 0.18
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
        fixed4 _AltColor;
        fixed4 _LineColor;
        float _CellSize;
        float _LineWidth;
        half _Glossiness;

        struct Input
        {
            float3 worldPos;
            float3 worldNormal;
        };

        void surf (Input IN, inout SurfaceOutputStandard o)
        {
            // 世界坐标 XZ 平铺，保证各层地板格子对齐、尺寸一致
            float2 p = IN.worldPos.xz / _CellSize;
            float2 cell = floor(p);
            float2 f = frac(p);

            // 棋盘格微弱明暗交替，增强瓷砖格子感
            float checker = fmod(cell.x + cell.y, 2.0);
            fixed3 tile = lerp(_BaseColor.rgb, _AltColor.rgb, checker);

            // 距格线边缘的距离（世界米），生成瓷砖缝
            float2 edge = min(f, 1.0 - f) * _CellSize;
            float d = min(edge.x, edge.y);
            float groutMask = 1.0 - smoothstep(_LineWidth * 0.5, _LineWidth, d);
            fixed3 col = lerp(tile, _LineColor.rgb, groutMask);

            // 垂直面（楼板侧边）用纯米白，避免侧边出现拉伸格子
            float up = abs(normalize(IN.worldNormal).y);
            col = lerp(_BaseColor.rgb, col, smoothstep(0.5, 0.9, up));

            o.Albedo = col;
            o.Metallic = 0.0;
            o.Smoothness = _Glossiness;
            o.Alpha = 1.0;
        }
        ENDCG
    }
    FallBack "Standard"
}
