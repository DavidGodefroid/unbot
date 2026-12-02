// Niveau C, sans profondeur (annexe E) : les volumes faits des plans détectés (murs, tables)
// sont dessinés dans la profondeur seule, sans couleur, avant les robots (file Geometry-1). Un
// robot derrière eux échoue au test de profondeur : l'image de la caméra reste visible à sa place.
// Syntaxe et chemins lus dans les sources d'URP 17.3.0 (branche 6000.3/staging de
// Unity-Technologies/Graphics : Lit.shader, DepthOnlyPass.hlsl). ÉCRIT SANS ÉDITEUR, NON COMPILÉ :
// compilé seulement par la CI Unity.
Shader "Unbot/PlaneOcclusion"
{
    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry-1"
            "IgnoreProjector" = "True"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        struct Attributes
        {
            float4 positionOS : POSITION;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings OcclusionVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            return output;
        }
        ENDHLSL

        // Passe dessinée avec les objets opaques : profondeur écrite, aucune couleur.
        Pass
        {
            Name "PlaneOcclusion"
            Tags
            {
                "LightMode" = "UniversalForward"
            }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Off

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex OcclusionVertex
            #pragma fragment OcclusionFragment
            #pragma multi_compile_instancing

            half4 OcclusionFragment(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        // Prépasse de profondeur d'URP (texture de profondeur, depth priming) : comme DepthOnlyPass.hlsl.
        Pass
        {
            Name "DepthOnly"
            Tags
            {
                "LightMode" = "DepthOnly"
            }

            ZWrite On
            ColorMask R
            Cull Off

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex OcclusionVertex
            #pragma fragment DepthFragment
            #pragma multi_compile_instancing

            half DepthFragment(Varyings input) : SV_Target
            {
                return input.positionCS.z;
            }
            ENDHLSL
        }
    }
}
