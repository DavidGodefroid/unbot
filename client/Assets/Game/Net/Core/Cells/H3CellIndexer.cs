// Compilé seulement avec le symbole UNBOT_H3, à définir quand pocketken.H3.dll et
// NetTopologySuite.dll sont dans client/Assets/Plugins/ (voir client/README.md, « Game.Net »).
#if UNBOT_H3
using System;
using System.Globalization;
using H3;
using H3.Model;

namespace Game.Net
{
    /// <summary>
    /// <see cref="ICellIndexer"/> par la bibliothèque <c>pocketken.H3</c> 4.5.0.1 (docs/versions.md).
    /// Vérifié hors Unity contre des vecteurs de h3-go v4.6.0, la bibliothèque du serveur.
    /// </summary>
    public sealed class H3CellIndexer : ICellIndexer
    {
        private const double DegreesToRadians = Math.PI / 180d;

        public string CellOf(double latitudeDegrees, double longitudeDegrees)
        {
            if (!CellIndex.IsOnGlobe(latitudeDegrees, longitudeDegrees))
            {
                return string.Empty;
            }

            // LatLng(latitude, longitude) est en radians.
            H3Index index = H3Index.FromLatLng(new LatLng(latitudeDegrees * DegreesToRadians, longitudeDegrees * DegreesToRadians), CellIndex.Resolution);
            string cell = ((ulong)index).ToString("x", CultureInfo.InvariantCulture);
            return CellIndex.IsWellFormed(cell) ? cell : string.Empty;
        }
    }
}
#endif
