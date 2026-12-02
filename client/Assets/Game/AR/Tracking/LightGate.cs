namespace Game.AR.Tracking
{
    /// <summary>
    /// Décide si la luminosité suffit à la profondeur (spec, section 7 : pause de sécurité),
    /// à partir de la luminosité moyenne estimée par l'AR. Deux seuils : la lumière devient
    /// insuffisante sous le premier et ne redevient suffisante qu'au-dessus du second, pour ne
    /// pas osciller autour d'une seule valeur. Sans estimation, la lumière est tenue pour
    /// suffisante : un appareil qui n'en fournit pas ne doit pas rester en pause. Sans Unity.
    /// </summary>
    public sealed class LightGate
    {
        readonly PoseSettings _settings;

        /// <param name="settings">Réglages ; <c>null</c> pour les valeurs par défaut.</param>
        public LightGate(PoseSettings settings = null)
        {
            _settings = (settings ?? new PoseSettings()).ValidatedCopy();
        }

        /// <summary>Faux quand la dernière estimation est passée sous le seuil bas.</summary>
        public bool IsSufficient { get; private set; } = true;

        /// <summary>Reçoit l'estimation d'une image ; <c>null</c> ou non numérique si l'AR n'en
        /// fournit pas, ce qui rend la lumière suffisante.</summary>
        public void Update(float? averageBrightness)
        {
            if (!averageBrightness.HasValue || float.IsNaN(averageBrightness.Value))
            {
                IsSufficient = true;
            }
            else if (averageBrightness.Value < _settings.MinBrightness)
            {
                IsSufficient = false;
            }
            else if (averageBrightness.Value > _settings.ResumeBrightness)
            {
                IsSufficient = true;
            }
        }
    }
}
