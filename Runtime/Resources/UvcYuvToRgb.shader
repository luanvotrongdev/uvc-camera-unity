// Used by UvcCameraTexture through Graphics.Blit. Camera frames are top-down, so v is
// flipped. Output is gamma-encoded RGB in a Gamma project and linear RGB in a Linear one
// (the target RenderTexture is sRGB there and encodes it back).
Shader "Hidden/UvcCamera/YuvToRgb"
{
    Properties
    {
        _MainTex ("Y plane (R8) or BGRA frame", 2D) = "black" {}
        _UVTex ("UV plane (RG16)", 2D) = "gray" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    sampler2D _UVTex;
    float4 _Coeffs;  // R = Y + x*V; G = Y - y*U - z*V; B = Y + w*U
    float4 _Range;   // x: Y offset, y: Y scale, z: UV scale

    struct v2f
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
    };

    v2f vert(appdata_img v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = float2(v.texcoord.x, 1.0 - v.texcoord.y);
        return o;
    }

    float4 Output(float3 rgb)
    {
        rgb = saturate(rgb);
    #if !defined(UNITY_COLORSPACE_GAMMA)
        rgb = GammaToLinearSpace(rgb);
    #endif
        return float4(rgb, 1.0);
    }

    float4 FragNv12(v2f i) : SV_Target
    {
        float y = (tex2D(_MainTex, i.uv).r - _Range.x) * _Range.y;
        float2 c = (tex2D(_UVTex, i.uv).rg - 128.0 / 255.0) * _Range.z;  // (U, V)
        float3 rgb = float3(y + _Coeffs.x * c.y,
                            y - _Coeffs.y * c.x - _Coeffs.z * c.y,
                            y + _Coeffs.w * c.x);
        return Output(rgb);
    }

    float4 FragBgra(v2f i) : SV_Target
    {
        return Output(tex2D(_MainTex, i.uv).rgb);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass  // 0: NV12
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragNv12
            ENDCG
        }

        Pass  // 1: BGRA32 (already RGB; only the flip and colour space)
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment FragBgra
            ENDCG
        }
    }
    Fallback Off
}
