namespace Game.AR.Occupancy
{
    /// <content>Publication vers l'instantané de lecture.</content>
    public sealed partial class OccupancyGrid
    {
        OccupancySnapshot _snapshot;

        /// <summary>Copie stable lue par le jeu. Elle ne change que pendant <see cref="Publish"/>.</summary>
        public OccupancySnapshot Snapshot => _snapshot ?? (_snapshot = new OccupancySnapshot(_settings, _layout));

        /// <summary>
        /// Recopie dans <see cref="Snapshot"/> les blocs changés depuis la dernière publication.
        /// À appeler une fois par image, quand aucune intégration ni aucune requête n'est en
        /// cours : en pratique sur le thread du jeu, entre la fin d'une intégration et le
        /// lancement de la suivante. C'est le seul point de synchronisation entre l'écriture et
        /// les lectures. Renvoie faux si rien n'a changé.
        /// </summary>
        public bool Publish()
        {
            if (_changed.Count == 0)
            {
                return false;
            }

            OccupancySnapshot snapshot = Snapshot;
            foreach (long key in _changed)
            {
                snapshot.SetBlock(key, _blocks.TryGetValue(key, out Block block) ? block.Counts : null);
            }

            _changed.Clear();
            _changedKey = -1;
            snapshot.EndPublish();
            return true;
        }
    }
}
