// Niveau D (ADR 0016) : l'image de la caméra arrière (WebCamTexture) en fond, sur tout l'écran,
// avant tout le reste (file Background), sans profondeur : les robots passent toujours devant.
// Le maillage est un quad enfant de la caméra, à la taille du champ de vision (WebCamBackground) :
// la matrice de projection de Unity garde le bon sens de l'image sur toutes les API. Ses
// coordonnées (0 à 1) sont le point de l'écran ; celles de la texture viennent de
// CameraBackgroundLayout : u = dot(_UvU.xyz, (x, y, 1)).
// Macros lues dans les sources d'URP 17.3.0 (branche 6000.3/staging de Unity-Technologies/Graphics :
// SurfaceInput.hlsl, UnlitInput.hlsl). ÉCRIT SANS ÉDITEUR, NON COMPILÉ : compilé seulement par la CI Unity.
Shader "Unbot/CameraBackground"
{
    Properties
    {
        _MainTex ("Camera", 2D) = "black" {}
        _UvU ("U = A x + B y + C", Vector) = (1, 0, 0, 0)
        _UvV ("V = D x + E y + F", Vector) = (0, 1, 0, 0)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Background"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "CameraBackground"
            Tags
            {
                "LightMode" = "UniversalForward"
            }

            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex BackgroundVertex
            #pragma fragment BackgroundFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            float4 _UvU;
            float4 _UvV;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 screen : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings BackgroundVertex(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                float3 screen = float3(input.screen, 1.0);
                output.uv = float2(dot(_UvU.xyz, screen), dot(_UvV.xyz, screen));
                return output;
            }

            half4 BackgroundFragment(Varyings input) : SV_Target
            {
                return half4(SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).rgb, 1.0);
            }
            ENDHLSL
        }
    }
}
