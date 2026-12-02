using System;
using System.Threading;

namespace Game.Net
{
    /// <summary>
    /// <see cref="ICellIndexer"/> de repli, toujours compilé : il ne calcule rien et rend une
    /// cellule vide. Le client omet alors <c>cell</c> et le serveur applique la menace 2, comme
    /// quand la localisation est refusée (docs/rpc.md). L'absence de H3 est signalée UNE fois, au
    /// premier appel, par le journal reçu ; les coordonnées ne sont ni gardées ni journalisées.
    /// </summary>
    public sealed class NoCellIndexer : ICellIndexer
    {
        public const string MissingLibraryNotice =
            "H3 absent (symbole UNBOT_H3 non défini) : aucune cellule n'est calculée, le serveur applique la menace par défaut.";

        private readonly Action<string> _log;
        private int _noticed;

        /// <param name="log">Journal de l'appli (<c>Debug.LogWarning</c> dans Unity), ou <c>null</c>.</param>
        public NoCellIndexer(Action<string> log)
        {
            _log = log;
        }

        public string CellOf(double latitudeDegrees, double longitudeDegrees)
        {
            if (_log != null && Interlocked.Exchange(ref _noticed, 1) == 0)
            {
                _log(MissingLibraryNotice);
            }

            return string.Empty;
        }
    }

    /// <summary>Choix de l'<see cref="ICellIndexer"/> selon ce qui est compilé.</summary>
    public static class CellIndexers
    {
        /// <summary><c>H3CellIndexer</c> si le symbole <c>UNBOT_H3</c> est défini (DLL déposées, voir
        /// client/README.md), sinon <see cref="NoCellIndexer"/>.</summary>
        public static ICellIndexer Create(Action<string> log)
        {
#if UNBOT_H3
            return new H3CellIndexer();
#else
            return new NoCellIndexer(log);
#endif
        }
    }
}
