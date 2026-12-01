using Game.AR.Tiers;
using Game.Core.Contracts;
using UnityEngine.XR;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;

namespace Game.AR
{
    /// <summary>
    /// Détecte le niveau d'appareil A, B ou C à partir de ce que rapportent les sous-systèmes
    /// AR, sans liste de modèles. La règle elle-même est dans <see cref="DeviceTierRules"/>.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Lu dans les sources 6.3.5 : ARKit ne rapporte la
    /// profondeur d'environnement que sur les appareils à LiDAR et son chargeur crée toujours un
    /// sous-système de maillage ; ARCore n'en a pas et ne connaît la prise en charge de la
    /// profondeur qu'une fois la session démarrée. À constater sur appareil.</para>
    /// </summary>
    public static class DeviceTierDetector
    {
        /// <summary>Faux tant que la session AR n'a pas démarré ou que la prise en charge de la
        /// profondeur est inconnue : rappeler plus tard. Sur ARCore la réponse peut passer de C
        /// à B peu après le démarrage ; l'appelant peut réévaluer tant que le combat n'a pas commencé.</summary>
        public static bool TryDetect(AROcclusionManager occlusion, out DeviceTier tier)
        {
            bool sessionStarted = ARSession.state >= ARSessionState.SessionInitializing;
            XROcclusionSubsystemDescriptor descriptor = occlusion != null ? occlusion.descriptor : null;
            CapabilitySupport depth = CapabilitySupport.Unsupported;
            if (descriptor != null)
            {
                Supported reported = descriptor.environmentDepthImageSupported;
                depth = reported == Supported.Supported ? CapabilitySupport.Supported
                    : reported == Supported.Unknown ? CapabilitySupport.Unknown : CapabilitySupport.Unsupported;
            }

            XRLoader loader = LoaderUtility.GetActiveLoader();
            bool meshingProvider = loader != null && loader.GetLoadedSubsystem<XRMeshSubsystem>() != null;
            return DeviceTierRules.TryClassify(sessionStarted, depth, meshingProvider, out tier);
        }
    }
}
