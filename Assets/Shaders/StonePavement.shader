Shader "Campus/StonePavement"
{
    Properties
    {
        _MainTex ("Stone Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _TileSize ("Meters Per Tile", Float) = 6.0
        _Glossiness ("Smoothness", Range(0,1)) = 0.12
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 200
        Cull Off

        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows
        #pragma target 3.0

        sampler2D _MainTex;
        fixed4 _Color;
        float _TileSize;
        half _Glossiness;

        struct Input
        {
            float3 worldPos;
            float3 worldNormal;
        };

        void surf (Input IN, inout SurfaceOutputStandard o)
        {
            // 用世界坐标 XZ 平铺，保证任意尺寸路面的石板大小一致
            float2 uv = IN.worldPos.xz / _TileSize;
            fixed4 tex = tex2D(_MainTex, uv);
            o.Albedo = tex.rgb * _Color.rgb;
            o.Metallic = 0.0;
            o.Smoothness = _Glossiness;
            o.Alpha = 1.0;
        }
        ENDCG
    }
    FallBack "Standard"
}
