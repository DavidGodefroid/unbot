using Game.AR;
using UnityEngine;

namespace Game.App
{
    /// <summary>
    /// Racine de la scène Main : crée les objets AR au démarrage.
    /// Le point de composition complet (VContainer, états de l'application) viendra s'y greffer.
    /// </summary>
    public sealed class AppBootstrap : MonoBehaviour
    {
        public ArRig Rig { get; private set; }

        void Awake()
        {
            Rig = ArRig.Create();
        }
    }
}
